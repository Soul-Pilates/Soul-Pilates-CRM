using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace SoulPilates.SharedKernel;

/// <summary>
/// AES-256-CBC encryption helper for storing sensitive configuration values
/// (Stripe keys, webhook secrets, etc.) at rest in MongoDB.
///
/// Key derivation: PBKDF2 with SHA-256, 100 000 iterations, from the
/// application's JWT secret — the same secret that is already treated as a
/// deployment credential. This avoids introducing a second secret-management
/// channel while still ensuring data-at-rest protection.
///
/// Wire format: <c>Base64(IV ‖ ciphertext)</c>.
/// </summary>
public static class SettingsEncryptionHelper
{
    private const int KeySizeBytes = 32;   // AES-256
    private const int IvSizeBytes  = 16;   // AES block size
    private const int Iterations   = 100_000;
    private static readonly byte[] Salt = Encoding.UTF8.GetBytes("SoulPilates.Settings.Encryption.v1");

    /// <summary>Encrypt a plaintext string and return the Base64 wire format.</summary>
    public static string Encrypt(string plaintext, string masterKey)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";

        using var deriveBytes = new Rfc2898DeriveBytes(masterKey, Salt, Iterations, HashAlgorithmName.SHA256);
        var key = deriveBytes.GetBytes(KeySizeBytes);

        using var aes = Aes.Create();
        aes.Key     = key;
        aes.Mode    = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.GenerateIV();

        using var encryptor = aes.CreateEncryptor();
        var plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipherBytes = encryptor.TransformFinalBlock(plaintextBytes, 0, plaintextBytes.Length);

        // IV ‖ ciphertext
        var result = new byte[IvSizeBytes + cipherBytes.Length];
        Buffer.BlockCopy(aes.IV, 0, result, 0, IvSizeBytes);
        Buffer.BlockCopy(cipherBytes, 0, result, IvSizeBytes, cipherBytes.Length);

        return Convert.ToBase64String(result);
    }

    /// <summary>Decrypt a Base64 wire-format string back to plaintext.</summary>
    public static string Decrypt(string cipherBase64, string masterKey)
    {
        if (string.IsNullOrEmpty(cipherBase64)) return "";

        using var deriveBytes = new Rfc2898DeriveBytes(masterKey, Salt, Iterations, HashAlgorithmName.SHA256);
        var key = deriveBytes.GetBytes(KeySizeBytes);

        var raw = Convert.FromBase64String(cipherBase64);
        if (raw.Length < IvSizeBytes + 1)
            throw new CryptographicException("Cipher data too short to contain IV + ciphertext.");

        var iv = new byte[IvSizeBytes];
        Buffer.BlockCopy(raw, 0, iv, 0, IvSizeBytes);

        var cipherBytes = new byte[raw.Length - IvSizeBytes];
        Buffer.BlockCopy(raw, IvSizeBytes, cipherBytes, 0, cipherBytes.Length);

        using var aes = Aes.Create();
        aes.Key     = key;
        aes.IV      = iv;
        aes.Mode    = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;

        using var decryptor = aes.CreateDecryptor();
        var plainBytes = decryptor.TransformFinalBlock(cipherBytes, 0, cipherBytes.Length);

        return Encoding.UTF8.GetString(plainBytes);
    }

    /// <summary>
    /// Mask a value for safe display: shows first 4 and last 4 characters,
    /// replacing everything in between with bullet dots. Returns empty string
    /// if the input is null or empty, and the full value if it's ≤8 chars
    /// (edge case for very short test keys).
    /// </summary>
    public static string Mask(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        if (value.Length <= 8) return new string('•', value.Length);
        return $"{value[..4]}{"".PadRight(value.Length - 8, '•')}{value[^4..]}";
    }
}
