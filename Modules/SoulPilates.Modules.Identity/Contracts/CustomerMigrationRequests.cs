namespace SoulPilates.Modules.Identity.Contracts;

public class SendInvitesRequest
{
    /// <summary>Target a single client by id (testing). Null = all eligible clients.</summary>
    public string? ClientId { get; set; }

    /// <summary>Target a single client by email (testing). Null = all eligible clients.</summary>
    public string? Email { get; set; }

    /// <summary>Re-issue a token + re-send to accounts that exist but haven't activated yet.</summary>
    public bool Resend { get; set; }
}
