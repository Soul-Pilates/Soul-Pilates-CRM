using SoulPilates.Core.Entities;
using System;

namespace SoulPilates.Core.DTOs;

/// <summary>
/// Wraps a blueprint PUT request together with the admin's sync preferences.
/// Sent from the blueprint-form save dialog.
/// </summary>
public class BlueprintUpdateRequest
{
    /// <summary>The updated blueprint definition (same shape as before).</summary>
    public ClassBlueprint Blueprint { get; set; } = null!;

    /// <summary>Sync options chosen in the save dialog.</summary>
    public BlueprintSyncOptions Sync { get; set; } = new();
}

/// <summary>
/// Options that control how existing future <see cref="CalendarSession"/> documents
/// are updated when a blueprint's schedule or pricing changes.
/// </summary>
public class BlueprintSyncOptions
{
    /// <summary>
    /// When true, update all MATERIALISED future sessions from this blueprint
    /// that start on or after <see cref="FromUtc"/> with the new blueprint data
    /// (times, capacity, pricing, instructor).
    /// Default: true.
    /// </summary>
    public bool UpdateExisting { get; set; } = true;

    /// <summary>
    /// When true, also update sessions with <c>IsOverride = true</c> (admin-edited
    /// one-off sessions). Only applies when <see cref="UpdateExisting"/> is also true.
    /// Default: false.
    /// </summary>
    public bool IncludeOverrides { get; set; } = false;

    /// <summary>
    /// Only sessions with StartTime &gt;= this UTC datetime are eligible.
    /// Default: now (never touch the past).
    /// </summary>
    public DateTime? FromUtc { get; set; }
}

/// <summary>Summary returned by <c>SyncBlueprintSessionsAsync</c>.</summary>
public class BlueprintSyncResult
{
    public int SessionsUpdated { get; set; }
    public int SessionsSkipped { get; set; }
}
