namespace SoulPilates.Modules.Clients.Contracts;

/// <summary>
/// Summary counts returned by the migration activation-invite run.
/// </summary>
public class ActivationInviteResult
{
    /// <summary>New portal accounts created + invite emailed.</summary>
    public int Created { get; set; }

    /// <summary>Existing unverified accounts re-issued a token + invite re-sent.</summary>
    public int Resent { get; set; }

    /// <summary>Clients skipped (already have an account; no resend requested).</summary>
    public int Skipped { get; set; }

    /// <summary>Clients skipped because they have no email address.</summary>
    public int NoEmail { get; set; }
}
