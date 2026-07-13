# Agent Context: SoulPilates.Core

## Responsibilities
The `Core` module is the strict domain layer of the application. It contains the primary MongoDB business models (Entities) and contracts (Interfaces).

## Data Flow & Architecture
- **Entities**: Each file corresponds to a MongoDB collection. Important business logic constraints (like `DefaultCapacity = 10`) are seeded as property defaults here.
- **BSON Annotations**: `[BsonRepresentation(BsonType.ObjectId)]` is heavily used across Foreign ID fields to enforce strict mapping to MongoDB Document IDs.
- **Interfaces**: Defines the exact contract `ISomeService` that `SoulPilates.Services` uses to implement logic.

## Future AI Agents Keep In Mind
- Before modifying an interface here, trace all its usages in `SoulPilates.Services` and `SoulPilates.API/Controllers` to prevent compilation breaks.
- Entities should remain relatively pure. Complex domain aggregates (`FractionalValuePerClass`) are computed on-the-fly inside the service layer rather than instantiated aggressively in `Core`.
