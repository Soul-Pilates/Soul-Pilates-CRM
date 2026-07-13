using CsvHelper.Configuration.Attributes;

namespace SoulPilates.Migration.Csv;

/// <summary>
/// One row of the studio's <c>Classes</c> sheet, exported as CSV. Represents a
/// single client's attendance at a single class instance.
///
/// All fields are nullable strings; the importer normalises and validates per-cell.
/// </summary>
public sealed class AttendanceCsvRow
{
    /// <summary>Receipt this attendance was paid against (used in the idempotency key).</summary>
    [Name("Receipt ID")]
    public string? receipt_id { get; set; }

    /// <summary>Class identifier within the receipt (used in the idempotency key + booking reference).</summary>
    [Name("Class ID")]
    public string? class_id { get; set; }

    /// <summary>Date the class was held.</summary>
    [Name("Date")]
    public string? class_date { get; set; }

    /// <summary>Sheet's client_id; resolved against imported clients via the migration log.</summary>
    [Name("Client ID")]
    public string? client_sheet_id { get; set; }

    /// <summary>Optional sheet's package_id; resolved against imported packages via the migration log.</summary>
    [Name("Package ID")]
    public string? package_sheet_id { get; set; }

    /// <summary>"Group" or "Private" — stamped onto the attendance for display when no session exists.</summary>
    [Name("Class Format")]
    public string? format { get; set; }

    /// <summary>Instructor name (free-form). Carried into <c>BookingReference</c> notes; we don't auto-create staff records in P1.</summary>
    [Name("Instructor")]
    public string? instructor_name { get; set; }

    /// <summary>Y/N flag — Y forces <see cref="SoulPilates.Core.Entities.Attendance.IsFreeClass"/> to true.</summary>
    [Name("Free Class")]
    public string? is_free_class { get; set; }

    /// <summary>Y/N flag — N forces <see cref="SoulPilates.Core.Entities.Attendance.CountsTowardsCommission"/> to false (defaults to Y if blank).</summary>
    [Name("Count as class")]
    public string? count_as_class { get; set; }
}
