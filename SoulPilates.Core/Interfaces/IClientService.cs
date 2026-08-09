using SoulPilates.Core.Entities;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace SoulPilates.Core.Interfaces;

public interface IClientService
{
    Task<IEnumerable<Client>> GetAllClientsAsync();
    Task<Client?> GetClientByIdAsync(string id);
    Task<IEnumerable<Client>> SearchClientsAsync(string query);
    Task<int> GetCheckedInCountAsync(string clientId);
    Task<System.Collections.Generic.Dictionary<string, int>> GetCheckedInCountsAsync();
    Task<System.Collections.Generic.Dictionary<string, System.DateTime>> GetLastVisitByClientAsync();
    Task<System.Collections.Generic.Dictionary<string, (int group, int mat, int priv)>> GetActiveCreditsByClientAsync();
    Task<Client> CreateClientAsync(Client client);
    Task UpdateClientAsync(string id, Client client);
    /// <summary>
    /// Set a client's email-subscription state via a targeted single-field update
    /// (RetentionRemindersOptedOut = !subscribed). Does not touch any other field.
    /// </summary>
    Task SetEmailSubscribedAsync(string id, bool subscribed);
    Task<Client?> FindByPhoneOrEmailAsync(string phone, string? email);

    /// <summary>
    /// Append a dated staff note to a client's notes log via a targeted
    /// <c>$push</c> (never a full document replace, so no other field is touched).
    /// Returns the created note, or <c>null</c> if the client does not exist.
    /// </summary>
    Task<ClientNote?> AddNoteAsync(string clientId, string text, string? authorId, string? authorName);

    /// <summary>
    /// Delete one staff note. Permitted when the requester is the note's author
    /// OR an admin-tier user. Returns a result distinguishing not-found from a
    /// permission refusal so the controller can map it to 404 vs 403.
    /// </summary>
    Task<NoteDeleteResult> DeleteNoteAsync(string clientId, string noteId, string? requesterId, bool isAdmin);
}

/// <summary>Outcome of a staff-note delete attempt.</summary>
public enum NoteDeleteResult
{
    /// <summary>The client or the note id was not found.</summary>
    NotFound,
    /// <summary>The requester is neither the author nor an admin.</summary>
    Forbidden,
    /// <summary>The note was removed.</summary>
    Deleted,
}
