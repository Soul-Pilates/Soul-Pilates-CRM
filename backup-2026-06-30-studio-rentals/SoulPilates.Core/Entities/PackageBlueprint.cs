using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using SoulPilates.Core.Entities;

namespace SoulPilates.Core.Entities;

public class PackageBlueprint : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string ProductId { get; set; } = null!;
    
    public int TotalCredits { get; set; }
    public int ValidityDays { get; set; }
}
