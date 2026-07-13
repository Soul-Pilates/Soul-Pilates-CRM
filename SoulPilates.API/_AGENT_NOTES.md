# Agent Context: SoulPilates.API

## Responsibilities
Acts as the entrypoint for HTTP REST calls from the Astro Frontend. Configures `appsettings.json`, JWT Bearer token generation, DI Scoping, and CORS policies.

## Critical Files
- `Program.cs`: The nervous system of the backend. Any new `IService` interface or `BackgroundService` must be explicitly registered here. It also expressly sets up `AddCors` rules to permit Astro HTTP requests.
- `Controllers/*.cs`: Contains lightweight route handlers wrapped in `[Authorize(Roles="...")]` policies to restrict Admin vs User paths.
- `appsettings.json`: Ensure `JwtSettings:Secret` and `ConnectionString` match your deployment environment or the application will throw runtime exceptions explicitly requested in `Program.cs`.

## Future AI Agents Keep In Mind
- Keep Controllers completely devoid of complex logic. If you find yourself writing `if/else` capacity checks in the controller, extract it back to `SoulPilates.Services`.
- Ensure proper routing tokens (`[FromQuery]`, `[FromBody]`) match the exact payload signature sent from jQuery AJAX on the frontend.
