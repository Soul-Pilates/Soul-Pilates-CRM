namespace SoulPilates.Modules.Administration.Contracts;

public sealed record HorizonPatchRequest(int Days);

/// <summary>
/// Request body for <c>PUT /api/settings/email-templates/{id}</c> (SPM-76).
/// A blank field means "reset this field to the built-in default".
/// </summary>
public sealed class UpdateEmailTemplateRequest
{
    public string? Subject { get; set; }
    public string? BodyHtml { get; set; }
}

public sealed class SetEmailTemplateEnabledRequest
{
    public bool IsEnabled { get; set; }
}

/// <summary>
/// Request body for <c>POST /api/settings/stripe-keys</c>.
/// Null key fields mean "leave unchanged"; empty string means "clear".
/// </summary>
public class UpdateStripeKeysRequest
{
    public bool Enabled { get; set; }
    public string? PublishableKey { get; set; }
    public string? SecretKey { get; set; }
    public string? WebhookSecret { get; set; }
}
