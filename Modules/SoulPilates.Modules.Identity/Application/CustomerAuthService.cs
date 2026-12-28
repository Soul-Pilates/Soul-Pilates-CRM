using SoulPilates.Modules.Identity.Contracts;
using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using MongoDB.Driver;

namespace SoulPilates.Modules.Identity.Application;

internal sealed class CustomerAuthService : ICustomerAuthService
{
    private readonly IMongoCollection<CustomerAccount> _accounts;
    private readonly IClientDirectory _clients;
    private readonly IAccountEmail _emailService;
    private readonly ISettingsService _settingsService;
    private readonly string _jwtSecret;

    public CustomerAuthService(IMongoDatabase db, IConfiguration config, IAccountEmail emailService,
        ISettingsService settingsService, IClientDirectory clients)
    {
        _accounts = db.GetCollection<CustomerAccount>("CustomerAccounts");
        _clients = clients;
        _emailService = emailService;
        _settingsService = settingsService;
        _jwtSecret = config["JwtSettings:Secret"] ?? throw new Exception("Jwt secret not found");
    }

    // ── Email Verification Enabled Resolution ─────────────────────────────────
    /// <summary>
    /// Resolves whether email verification is currently enabled.
    /// Reads exclusively from <see cref="GlobalSettings.EnableSignUpEmailVerification"/>
    /// (admin-toggled at runtime in the dashboard). No appsettings fallback.
    /// </summary>
    private async Task<bool> IsEmailVerifyEnabledAsync()
    {
        var settings = await _settingsService.GetAsync();
        return settings.EnableSignUpEmailVerification == true;
    }

    // ── Register ──────────────────────────────────────────────────────────────
    public async Task<CustomerAccount> RegisterAsync(string fullName, string email, string password, string? phone, string? phoneCountryCode = null)
    {
        // SPM-94: normalize the email (trim + lower-case) before any lookup or
        // persistence so new accounts are stored consistently. This is what makes
        // the case-insensitive reset lookup reliable for accounts created from here
        // onward, and it tightens the duplicate check so "Foo@x.com" and
        // "foo@x.com" can't both register.
        email = (email ?? string.Empty).Trim().ToLowerInvariant();

        // Duplicate check. SPM-94: email is force-lowercased above, but EXISTING
        // accounts may store a mixed-case email, so an exact-match equality misses
        // them and a second account is created (after which case-insensitive login
        // resolves nondeterministically). Match case-insensitively using the same
        // anchored, escaped 'i' regex LoginAsync/RequestPasswordResetAsync use.
        var emailPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(email)}$", "i");
        var exists = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, emailPattern))
            .FirstOrDefaultAsync();
        if (exists != null) throw new Exception("An account with this email already exists.");

        // Duplicate phone check — an account is a single person's contact number, so
        // block a second account on the same phone. Compares by significant digits so
        // it catches both national ("901234567") and full ("+84901234567") storage
        // forms. Filler/placeholder numbers are skipped (see IsPlaceholderPhone).
        if (!string.IsNullOrWhiteSpace(phone) && !IsPlaceholderPhone(phone))
        {
            var target = SignificantPhoneDigits(phone);
            if (!string.IsNullOrEmpty(target))
            {
                var accountPhones = await _accounts
                    .Find(Builders<CustomerAccount>.Filter.And(
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, null),
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, "")))
                    .Project(a => a.PhoneNumber)
                    .ToListAsync();
                if (accountPhones.Any(p => SignificantPhoneDigits(p) == target))
                    throw new Exception("An account with this phone number already exists.");
            }
        }

        // Auto-link to existing Client record (phone first, then email).
        // P2-S13: phone may arrive in either pre-split form (e.g. "+84901234567",
        // typical for older clients), or in post-split form (e.g. national
        // "901234567" + phoneCountryCode "+84"). Match against both
        // representations.
        string? clientId = null;
        Client? linked = null;

        // Skip phone-matching for filler/placeholder numbers (e.g. 999999999,
        // 000000000, sequential): otherwise two unrelated people who both entered
        // a junk phone get linked to the SAME client and see each other's bookings.
        if (!string.IsNullOrWhiteSpace(phone) && !IsPlaceholderPhone(phone))
        {
            linked = await _clients.FindByPhoneAsync(phone, phoneCountryCode);
        }

        if (linked == null)
            // SPM-94: email is force-lowercased above, but an EXISTING Client may
            // store a mixed-case email. An exact-match equality misses it and a
            // DUPLICATE Client gets created. Match case-insensitively with the same
            // anchored, escaped 'i' regex used for the account lookup above.
            linked = await _clients.FindByEmailAsync(email);

        if (linked != null)
        {
            clientId = linked.Id;
        }
        else
        {
            // Auto-create CRM Client record. Persist the split form when we
            // have it; otherwise fall back to dumping the raw value into
            // PhoneNumber (the migration command can split it later).
            var newClient = new Client
            {
                FullName = fullName,
                Email = email,
                PhoneNumber = phone,
                PhoneCountryCode = phoneCountryCode,
                ContactPlatform = "EMAIL"
            };
            await _clients.InsertAsync(newClient);
            clientId = newClient.Id;
        }

        var emailVerifyEnabled = await IsEmailVerifyEnabledAsync();
        var verificationToken = Guid.NewGuid().ToString("N");
        var account = new CustomerAccount
        {
            FullName = fullName,
            Email = email,
            PasswordHash = PasswordHasher.Hash(password),
            // CustomerAccount keeps a single phone field (not split) — it's
            // primarily the contact channel, not a CRM record. The CRM
            // Client carries the split form.
            PhoneNumber = phone,
            ClientId = clientId,
            // If email verify is disabled, auto-verify; otherwise send email
            EmailVerified = !emailVerifyEnabled,
            EmailVerificationToken = emailVerifyEnabled ? verificationToken : null,
            EmailVerificationExpiry = emailVerifyEnabled ? DateTime.UtcNow.AddHours(24) : null
        };

        await _accounts.InsertOneAsync(account);

        // Send verification email if enabled
        if (emailVerifyEnabled)
        {
            await _emailService.SendVerificationEmailAsync(email, fullName, verificationToken);
        }

        return account;
    }

    // ── Login ─────────────────────────────────────────────────────────────────
    public async Task<(string token, CustomerAccount account)?> LoginAsync(string email, string password)
    {
        // SPM-94: match the email case-insensitively (anchored, trimmed) for the
        // same reason as the reset lookup — registration now stores a normalized
        // (lower-cased) email, while older rows kept the as-typed casing. This
        // anchored regex matches BOTH, so it only ever broadens the set of inputs
        // that resolve to an existing account; any login that previously succeeded
        // via exact match still matches here. Password verification is unchanged.
        var loginPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape((email ?? string.Empty).Trim())}$", "i");
        var account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, loginPattern))
            .FirstOrDefaultAsync();
        if (account == null || !PasswordHasher.Verify(password, account.PasswordHash)) return null;

        // If verification is required and not yet verified, block login
        if (await IsEmailVerifyEnabledAsync() && !account.EmailVerified) return null;

        var token = GenerateJwt(account);
        return (token, account);
    }

    // ── Verify Email ──────────────────────────────────────────────────────────
    public async Task<bool> VerifyEmailAsync(string token)
    {
        var account = await _accounts.Find(a =>
            a.EmailVerificationToken == token &&
            a.EmailVerificationExpiry > DateTime.UtcNow
        ).FirstOrDefaultAsync();

        if (account == null) return false;

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.EmailVerified, true)
            .Set(a => a.EmailVerificationToken, null)
            .Set(a => a.EmailVerificationExpiry, null);

        await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);
        return true;
    }

    // ── Account Lookups ───────────────────────────────────────────────────────
    public async Task<CustomerAccount?> GetAccountByIdAsync(string accountId) =>
        await _accounts.Find(a => a.Id == accountId).FirstOrDefaultAsync();

    public async Task<CustomerAccount?> GetAccountByClientIdAsync(string clientId) =>
        await _accounts.Find(a => a.ClientId == clientId).FirstOrDefaultAsync();

    // ── Update Profile ────────────────────────────────────────────────────────
    public async Task<bool> UpdateProfileAsync(string accountId, string fullName, string? phone, string? country)
    {
        var update = Builders<CustomerAccount>.Update
            .Set(a => a.FullName, fullName)
            .Set(a => a.PhoneNumber, phone)
            .Set(a => a.CountryOfOrigin, country)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        var result = await _accounts.UpdateOneAsync(a => a.Id == accountId, update);

        // Mirror name/phone update to linked Client if exists
        var account = await _accounts.Find(a => a.Id == accountId).FirstOrDefaultAsync();
        if (account?.ClientId != null)
        {
            await _clients.UpdateProfileAsync(account.ClientId, fullName, phone, country);
        }

        return result.ModifiedCount > 0;
    }

    // ── Complete Onboarding ───────────────────────────────────────────────────
    public async Task<bool> CompleteOnboardingAsync(string accountId, DateTime? dateOfBirth, string? medicalHistory, string? referralSource)
    {
        var update = Builders<CustomerAccount>.Update
            .Set(a => a.DateOfBirth, dateOfBirth)
            .Set(a => a.MedicalHistory, medicalHistory)
            .Set(a => a.ReferralSource, referralSource)
            .Set(a => a.OnboardingCompleted, true)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        var result = await _accounts.UpdateOneAsync(a => a.Id == accountId, update);

        // Mirror onboarding answers to the linked CRM Client so the admin
        // profile (which reads the Client, not the CustomerAccount) shows the
        // medical notes and self-reported referral source. DOB was already
        // mirrored; medical + referral were previously dropped here — the root
        // cause of them "not populating in the profile".
        var account = await _accounts.Find(a => a.Id == accountId).FirstOrDefaultAsync();
        if (account?.ClientId != null)
        {
            await _clients.ApplyOnboardingAsync(account.ClientId, dateOfBirth, medicalHistory, referralSource);
        }
        return result.ModifiedCount > 0;
    }

    // ── Password reset ────────────────────────────────────────────────────────

    /// <summary>
    /// Anti-enumeration password-reset request. Returns <c>true</c> in all
    /// non-error cases — including when the email doesn't map to an account —
    /// so an attacker who probes the endpoint can't distinguish registered
    /// from unregistered addresses. Only when an account IS found do we
    /// persist a token and fire the email.
    ///
    /// Token shape: <c>Guid.NewGuid("N")</c> (32 hex chars, no dashes).
    /// Expiry: 24h, matching the verify-email TTL and the in-email copy.
    /// Re-requesting overwrites any pending token, which is the desired
    /// behaviour — only the latest link in the user's inbox should work.
    /// </summary>
    public async Task<bool> RequestPasswordResetAsync(string email)
    {
        if (string.IsNullOrWhiteSpace(email)) return true; // silent no-op, no enumeration leak

        // SPM-94: the original lookup used exact-match equality on Email, but
        // RegisterAsync historically stored the email as-typed (case + whitespace
        // preserved). A casing/whitespace mismatch silently hit the anti-enumeration
        // early-return below and no email was ever sent. Match case-insensitively on
        // a trimmed value using the same anchored Mongo regex equality the codebase
        // already uses elsewhere (e.g. AccountingService reimbursement lookups), so
        // EXISTING accounts with mixed-case stored emails resolve correctly.
        var canonicalEmail = email.Trim();
        var emailPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(canonicalEmail)}$", "i");
        var account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, emailPattern))
            .FirstOrDefaultAsync();
        if (account == null)
        {
            return true; // anti-enumeration: same response shape as the success path
        }

        var token = Guid.NewGuid().ToString("N");
        var expiry = DateTime.UtcNow.AddHours(24);

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.PasswordResetToken, token)
            .Set(a => a.PasswordResetExpiry, expiry)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);

        // Fire-and-forget pattern (mirrors the verify-email path). EmailService
        // is a silent no-op when SMTP is disabled, so awaiting here is safe.
        await _emailService.SendPasswordResetEmailAsync(account.Email, account.FullName, token);
        return true;
    }

    /// <summary>
    /// True when a phone number is an obvious filler/placeholder and must NOT be
    /// used to match an existing client (e.g. 999999999, 000000000, sequential,
    /// or too short). Prevents cross-linking unrelated accounts.
    /// </summary>
    private static bool IsPlaceholderPhone(string? phone)
    {
        var digits = new string((phone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length < 7) return true;               // too short to be a real mobile
        if (digits.Distinct().Count() == 1) return true;  // all same digit (000..., 999...)
        if (digits is "1234567890" or "0123456789" or "123456789" or "12345678" or "1234567")
            return true;                                  // common sequential fillers
        return false;
    }

    /// <summary>Last 9 significant digits of a phone (drops country code / formatting)
    /// so numbers stored as "901234567" and "+84901234567" compare equal.</summary>
    private static string SignificantPhoneDigits(string? raw)
    {
        var digits = new string((raw ?? string.Empty).Where(char.IsDigit).ToArray());
        return digits.Length > 9 ? digits[^9..] : digits;
    }

    /// <summary>
    /// Returns which identifier (<c>"email"</c> or <c>"phone"</c>) already belongs to
    /// a registered <see cref="CustomerAccount"/>, or <c>null</c> if neither does.
    /// Used to steer a guest who already has an account toward logging in instead of
    /// booking as a guest (and creating a confusing duplicate). Email match is
    /// case-insensitive exact; phone match is by significant digits.
    /// </summary>
    public async Task<string?> MatchExistingAccountAsync(string? email, string? phone)
    {
        if (!string.IsNullOrWhiteSpace(email))
        {
            var pat = new MongoDB.Bson.BsonRegularExpression(
                $"^{System.Text.RegularExpressions.Regex.Escape(email.Trim())}$", "i");
            var byEmail = await _accounts
                .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, pat))
                .AnyAsync();
            if (byEmail) return "email";
        }

        if (!string.IsNullOrWhiteSpace(phone) && !IsPlaceholderPhone(phone))
        {
            var target = SignificantPhoneDigits(phone);
            if (!string.IsNullOrEmpty(target))
            {
                var accountPhones = await _accounts
                    .Find(Builders<CustomerAccount>.Filter.And(
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, null),
                        Builders<CustomerAccount>.Filter.Ne(a => a.PhoneNumber, "")))
                    .Project(a => a.PhoneNumber)
                    .ToListAsync();
                if (accountPhones.Any(p => SignificantPhoneDigits(p) == target)) return "phone";
            }
        }

        return null;
    }

    /// <summary>
    /// Consume a password-reset token and rotate the user's password.
    /// Returns <c>false</c> for any failure mode (missing / expired / re-used
    /// token, or password under the 8-char minimum) so the caller can surface
    /// a single generic error. On success the token + expiry are cleared,
    /// guaranteeing single use.
    /// </summary>
    public async Task<bool> ResetPasswordAsync(string token, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(token)) return false;
        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 8) return false;

        var account = await _accounts.Find(a =>
            a.PasswordResetToken == token &&
            a.PasswordResetExpiry > DateTime.UtcNow
        ).FirstOrDefaultAsync();

        if (account == null) return false;

        var update = Builders<CustomerAccount>.Update
            .Set(a => a.PasswordHash, PasswordHasher.Hash(newPassword))
            .Set(a => a.PasswordResetToken, (string?)null)
            .Set(a => a.PasswordResetExpiry, (DateTime?)null)
            // Setting a password via an emailed token also proves email ownership,
            // so activate/verify the account here. This is what makes migration
            // invites (which arrive unverified with no usable password) usable.
            .Set(a => a.EmailVerified, true)
            .Set(a => a.EmailVerificationToken, (string?)null)
            .Set(a => a.UpdatedAt, DateTime.UtcNow);

        var result = await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);
        return result.ModifiedCount > 0;
    }

    // ── Migration: bulk activation invites ────────────────────────────────────
    // Creates a portal account (unverified, no usable password) for each eligible
    // client and emails them a 30-day activation link. Re-runs are safe: existing
    // accounts are skipped unless `resend` is set (which refreshes the token and
    // re-sends to accounts that haven't activated yet). `onlyClientId`/`onlyEmail`
    // let you target a single record for testing before the full send.
    public async Task<ActivationInviteResult> SendActivationInvitesAsync(
        string? onlyClientId, string? onlyEmail, bool resend)
    {
        var clients = await _clients.ListForInvitesAsync();

        if (!string.IsNullOrWhiteSpace(onlyClientId))
            clients = clients.Where(c => c.Id == onlyClientId).ToList();
        if (!string.IsNullOrWhiteSpace(onlyEmail))
            clients = clients.Where(c => string.Equals(c.Email, onlyEmail, StringComparison.OrdinalIgnoreCase)).ToList();

        var result = new ActivationInviteResult();

        foreach (var c in clients)
        {
            if (string.IsNullOrWhiteSpace(c.Email)) { result.NoEmail++; continue; }
            var email = c.Email.Trim().ToLowerInvariant();
            var token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
            var expiry = DateTime.UtcNow.AddDays(30);

            var existing = await _accounts.Find(a => a.Email == email).FirstOrDefaultAsync();
            if (existing == null)
            {
                var acct = new CustomerAccount
                {
                    FullName = c.FullName,
                    Email = email,
                    ClientId = c.Id,
                    // Random unusable hash — no login until they set a password.
                    PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N")),
                    EmailVerified = false,
                    PasswordResetToken = token,
                    PasswordResetExpiry = expiry,
                };
                await _accounts.InsertOneAsync(acct);
                await _emailService.SendActivationEmailAsync(email, c.FullName, token);
                result.Created++;
            }
            else if (!existing.EmailVerified && resend)
            {
                await _accounts.UpdateOneAsync(a => a.Id == existing.Id,
                    Builders<CustomerAccount>.Update
                        .Set(a => a.PasswordResetToken, token)
                        .Set(a => a.PasswordResetExpiry, expiry));
                await _emailService.SendActivationEmailAsync(email, existing.FullName, token);
                result.Resent++;
            }
            else
            {
                result.Skipped++; // already activated, or unverified without resend
            }
        }

        return result;
    }

    // ── JWT ───────────────────────────────────────────────────────────────────
    // ── Google Sign-in / Sign-up ───────────────────────────────────────────────
    /// <inheritdoc />
    public async Task<(string token, CustomerAccount account, bool isNewUser)> SignInWithGoogleAsync(
        string googleId, string email, bool emailVerified, string? fullName)
    {
        if (string.IsNullOrWhiteSpace(googleId))
            throw new Exception("Missing Google account id.");
        if (string.IsNullOrWhiteSpace(email))
            throw new Exception("Google account has no email.");

        // Hard gate: Google must have verified the email. This is what prevents a
        // Google account with an unverified (spoofable) email from being linked to
        // — and thereby hijacking — an existing password account for that email.
        if (!emailVerified)
            throw new Exception("Your Google email is not verified, so it can't be used to sign in.");

        email = email.Trim().ToLowerInvariant();
        var emailPattern = new MongoDB.Bson.BsonRegularExpression(
            $"^{System.Text.RegularExpressions.Regex.Escape(email)}$", "i");

        // (1) Already-linked Google account → straight sign-in. Matching on the
        // stable googleId first means a later email change on the Google side
        // still resolves to the same local account.
        var account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Eq(a => a.GoogleId, googleId))
            .FirstOrDefaultAsync();

        if (account != null)
        {
            var t = GenerateJwt(account);
            return (t, account, false);
        }

        // (2) Existing account for this (verified) email → link Google to it.
        // Safe precisely because Google verified the email above: proof the
        // Google user controls the mailbox the password account is keyed on.
        account = await _accounts
            .Find(Builders<CustomerAccount>.Filter.Regex(a => a.Email, emailPattern))
            .FirstOrDefaultAsync();

        if (account != null)
        {
            var provider = string.IsNullOrWhiteSpace(account.AuthProvider)
                ? "password,google"
                : (account.AuthProvider.Contains("google") ? account.AuthProvider : account.AuthProvider + ",google");

            var update = Builders<CustomerAccount>.Update
                .Set(a => a.GoogleId, googleId)
                .Set(a => a.AuthProvider, provider)
                // Google-verified — clear any pending local verification too.
                .Set(a => a.EmailVerified, true)
                .Set(a => a.EmailVerificationToken, (string?)null)
                .Set(a => a.EmailVerificationExpiry, (DateTime?)null);
            await _accounts.UpdateOneAsync(a => a.Id == account.Id, update);

            account.GoogleId = googleId;
            account.AuthProvider = provider;
            account.EmailVerified = true;

            var t = GenerateJwt(account);
            return (t, account, false);
        }

        // (3) Brand-new account (sign-up). Auto-link to an existing CRM Client by
        // email (case-insensitive), mirroring RegisterAsync; otherwise create one.
        var linked = await _clients.FindByEmailAsync(email);

        string? clientId;
        if (linked != null)
        {
            clientId = linked.Id;
        }
        else
        {
            var newClient = new Client
            {
                FullName = string.IsNullOrWhiteSpace(fullName) ? email : fullName!,
                Email = email,
                ContactPlatform = "EMAIL"
            };
            await _clients.InsertAsync(newClient);
            clientId = newClient.Id;
        }

        var newAccount = new CustomerAccount
        {
            FullName = string.IsNullOrWhiteSpace(fullName) ? email : fullName!,
            Email = email,
            // Google-provisioned accounts have no user-chosen password. Store a
            // random, un-guessable BCrypt hash so the password-login path can
            // never succeed for them (and never NREs on a null hash) until the
            // user explicitly sets a password via the reset flow.
            PasswordHash = PasswordHasher.Hash(Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")),
            GoogleId = googleId,
            AuthProvider = "google",
            ClientId = clientId,
            EmailVerified = true,
            OnboardingCompleted = false
        };
        await _accounts.InsertOneAsync(newAccount);

        var token = GenerateJwt(newAccount);
        return (token, newAccount, true);
    }

    private string GenerateJwt(CustomerAccount account)
    {
        var tokenHandler = new JwtSecurityTokenHandler();
        var key = Encoding.ASCII.GetBytes(_jwtSecret);
        var descriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(new[]
            {
                new Claim(ClaimTypes.NameIdentifier, account.Id ?? ""),
                new Claim(ClaimTypes.Email, account.Email),
                new Claim(ClaimTypes.Name, account.FullName),
                new Claim(ClaimTypes.Role, "Customer"),
                new Claim("clientId", account.ClientId ?? "")
            }),
            Expires = DateTime.UtcNow.AddDays(30),
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
        };
        var token = tokenHandler.CreateToken(descriptor);
        return tokenHandler.WriteToken(token);
    }
}
