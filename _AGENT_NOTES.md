# Agent Context: .NET Backend Architecture (Soul Pilates)

## Responsibilities
This is the root of the .NET 10 solution mapping to the Soul Pilates business logic ecosystem. It follows a strict N-Tier (Clean Architecture) principle to decouple logic across API, Core, Services, and Infrastructure.

## Critical Boundaries
- **Core Layer**: Contains domain Entities and Interfaces. No business logic or external dependencies allowed here.
- **Infrastructure Layer**: Exclusively manages database connection logic (`MongoDbContext`).
- **Services Layer**: Binds Core Interfaces to concrete orchestrations. Most domain specific code (e.g., wallet washouts, payroll aggregations) lives here.
- **API Layer**: The presentation tier handling ASP.NET controllers, JWT Authorization headers, and dependency injection `Program.cs`.

## Future AI Agents Keep In Mind
- Never inject Infrastructure directly into the API controllers. Always pass through the Interfaces injected via `Program.cs`.
- When tracking references (e.g., Attendance to CalendarSession to ClassBlueprint), remember MongoDB is a document store. Joins are executed via multiple queries inside the Service layers rather than `.Include()` statements typical of EntityFramework.
