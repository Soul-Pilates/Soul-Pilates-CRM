# Agent Context: SoulPilates.Infrastructure

## Responsibilities
This is the lowest-level data-store interaction layer. It contains the structures necessary to instantiate the MongoDB driver connection.

## Critical Files
- `MongoDbContext.cs`: Wraps the raw `MongoClient`. It reads connection parameters dynamically upon instantiation from `appsettings.json`, and exposes a generic `GetCollection<T>` method used by all upstream Service layers.

## Future AI Agents Keep In Mind
- If future scalability requires multi-document ACIDs (e.g., Atomic Invoice Payment + Wallet Provisioning operations rolling back if one step fails), this is where `IClientSessionHandle` transaction wrappers must be implemented and then propagated outwards to the Services framework.
