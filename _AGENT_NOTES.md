# Agent Context: .NET Backend Architecture (Soul Pilates)

## Responsibilities
The .NET 10 backend is migrating to a [modular monolith](docs/modular-monolith.md).
Equipment lives in Modules/SoulPilates.Modules.Equipment. Use its Contracts from outside the module.
Only its repository owns the Equipment collection. SharedKernel contains BaseEntity.
The following boundaries apply to the remaining legacy code.

## Critical Boundaries
- **Core Layer**: Contains domain Entities and Interfaces. No business logic or external dependencies allowed here.
- **Infrastructure Layer**: Exclusively manages database connection logic (`MongoDbContext`).
- **Services Layer**: Binds Core Interfaces to concrete orchestrations. Most domain specific code (e.g., wallet washouts, payroll aggregations) lives here.
- **API Layer**: The presentation tier handling ASP.NET controllers, JWT Authorization headers, and dependency injection `Program.cs`.

## Future AI Agents Keep In Mind
- Never inject Infrastructure directly into the API controllers. Always pass through the Interfaces injected via `Program.cs`.
- When tracking references (e.g., Attendance to CalendarSession to ClassBlueprint), remember MongoDB is a document store. Joins are executed via multiple queries inside the Service layers rather than `.Include()` statements typical of EntityFramework.
