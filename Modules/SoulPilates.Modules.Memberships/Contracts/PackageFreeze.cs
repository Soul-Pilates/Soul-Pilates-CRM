using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using System;

namespace SoulPilates.Modules.Memberships.Contracts;

public class PackageFreeze : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string PackageInstanceId { get; set; } = null!;

    public DateTime FreezeStartDate { get; set; }
    public DateTime? FreezeEndDate { get; set; }
    public int DaysAddedToExpiry { get; set; }
    public string? Reason { get; set; }
}
