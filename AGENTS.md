# Repository Guidelines

## Project Structure & Module Organization

Soul Pilates CRM runs a .NET 10 modular monolith with MongoDB and an Astro frontend. `SoulPilates.API/` hosts ASP.NET Core and registers modules. Keep business logic in `Modules/SoulPilates.Modules.<Name>/`. Put HTTP controllers in `Presentation/`, services in `Application/`, and public interfaces and DTOs in `Contracts/`.

Each module owns its MongoDB collections. Use the owning module’s contracts for cross-module queries and updates. For example, Payroll requests attendance counts from Scheduling. See [the module guide](docs/modular-monolith.md) for ownership details.

`BuildingBlocks/` contains shared types and persistence infrastructure. `Tools/` contains the migration CLI. Astro routes, components, and translations live under `SoulPilates.Astro/src/`. Put static assets in `SoulPilates.Astro/public/`.

## Build, Test, and Development Commands

Run these commands from the repository root.

- `dotnet build SoulPilates.slnx -c Release` builds the backend, tools, and tests.
- `dotnet test SoulPilates.Tests -c Release` runs the xUnit suite.
- `docker compose -f docker-compose.local.yml up --build` starts MongoDB, the API on port 5080, and the web app on port 4321. Prepare `studio.local.env` using the [runbook](deploy/RUNBOOK.md). Keep credentials out of Git.

For frontend development, use Node.js 22.12 or newer. In `SoulPilates.Astro/`, run `npm ci` to install dependencies, `npm run dev` for live development, and `npm run build` to verify the production build.

## Coding Style & Naming

Use four spaces in C# and two in Astro templates. Follow nearby formatting. Use PascalCase for C# types and methods, prefix interfaces with `I`, and suffix asynchronous methods with `Async`. Keep Vietnamese and English translations in sync.

## Testing Guidelines

Place tests in `SoulPilates.Tests/` under `Services/`, `Integration/`, or `Architecture/`. Name classes `<Feature>Tests` and methods after expected behavior, such as `Monthly_override_survives_a_change_to_default_eligibility`. MongoDB tests use Testcontainers by default. Set `MONGO_TEST_URI` only for a dedicated test instance.

## Commits & Pull Requests

Keep commits focused. Follow the history’s `type(scope): summary` convention, such as `refactor(billing): isolate invoice lookups`. Target `develop` for feature work. Describe behavior changes, link relevant issues, report test results and known failures, and include screenshots for visible UI changes.
