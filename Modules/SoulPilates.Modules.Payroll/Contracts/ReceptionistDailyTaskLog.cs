using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Payroll.Contracts;

public class ReceptionistDailyTaskLog : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string StaffId { get; set; } = null!;

    public string StaffNameSnapshot { get; set; } = string.Empty;
    public string DateKey { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Month { get; set; }
    public List<string> CompletedTaskIds { get; set; } = new();
}
