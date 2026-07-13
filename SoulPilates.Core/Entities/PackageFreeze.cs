using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using SoulPilates.Core.Entities;
using System;

namespace SoulPilates.Core.Entities;

public class PackageFreeze : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string PackageInstanceId { get; set; } = null!;
    
    public DateTime FreezeStartDate { get; set; }
    public DateTime? FreezeEndDate { get; set; }
    public int DaysAddedToExpiry { get; set; }
    public string? Reason { get; set; }
}
