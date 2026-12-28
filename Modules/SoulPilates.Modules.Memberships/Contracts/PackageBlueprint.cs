using SoulPilates.SharedKernel;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace SoulPilates.Modules.Memberships.Contracts;

public class PackageBlueprint : BaseEntity
{
    [BsonRepresentation(BsonType.ObjectId)]
    public string ProductId { get; set; } = null!;

    public int TotalCredits { get; set; }
    public int ValidityDays { get; set; }
}
