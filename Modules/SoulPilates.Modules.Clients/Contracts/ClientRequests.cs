namespace SoulPilates.Modules.Clients.Contracts;

/// <summary>Request body for <c>PUT api/client/{id}/email-subscription</c>.</summary>
public class EmailSubscriptionUpdateDto
{
    /// <summary>True to (re)subscribe the client to check-in emails, false to opt out.</summary>
    public bool subscribed { get; set; } = true;
}

/// <summary>Request body for <c>POST api/client/{id}/notes</c>.</summary>
public class AddClientNoteDto
{
    /// <summary>The note text (required, trimmed, max 4000 chars).</summary>
    public string? text { get; set; }
}

/// <summary>A staff note as returned to the client-profile notes feed.</summary>
public class ClientNoteDto
{
    public string? id { get; set; }
    public string? text { get; set; }
    public string? authorId { get; set; }
    public string? authorName { get; set; }
    public System.DateTime createdAt { get; set; }
    /// <summary>Whether the current caller may delete this note (author or admin).</summary>
    public bool canDelete { get; set; }
}
