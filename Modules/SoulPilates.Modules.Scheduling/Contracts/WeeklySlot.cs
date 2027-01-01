using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Scheduling.Contracts;

/// <summary>
/// V2 Schedule — One recurring time slot within a <see cref="ClassBlueprint"/>.
/// N weekly slots are embedded inline on the blueprint, eliminating the
/// three-way entity dance that the legacy per-row recurring rule entity required.
///
/// <para><b>DayOfWeek + TimeOfDay</b> together define the weekly recurrence pattern
/// (e.g., "Monday at 09:00"). Multiple slots on the same day are allowed
/// (e.g., Mat Foundations at 09:00 <i>and</i> 17:30 on Monday).</para>
///
/// <para><b>CapacityOverride</b> and <b>InstructorOverride</b> let individual slots
/// deviate from the blueprint's default instructor and capacity without creating
/// a whole new blueprint — common for off-peak or specialised sessions.</para>
/// </summary>
public class WeeklySlot
{
    /// <summary>Day of week: Sunday=0 … Saturday=6.</summary>
    public DayOfWeek DayOfWeek { get; set; }

    /// <summary>Studio-local time of day, "HH:mm" (24h, e.g. "09:00", "17:30").</summary>
    public string TimeOfDay { get; set; } = "09:00";

    /// <summary>
    /// Per-slot capacity override. Null = use <see cref="ClassBlueprint.DefaultCapacity"/>.
    /// Useful for off-peak or smaller-room slots.
    /// </summary>
    public int? CapacityOverride { get; set; }

    /// <summary>
    /// Per-slot instructor override. Null = use <see cref="ClassBlueprint.DefaultInstructorId"/>.
    /// </summary>
    [BsonRepresentation(BsonType.ObjectId)]
    public string? InstructorOverride { get; set; }

    /// <summary>Denormalized name for the overridden instructor (admin read convenience).</summary>
    public string? InstructorOverrideName { get; set; }
}
