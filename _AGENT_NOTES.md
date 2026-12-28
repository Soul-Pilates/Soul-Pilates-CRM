# Agent Context: .NET Backend Architecture (Soul Pilates)

## Responsibilities
The .NET 10 backend is migrating to a [modular monolith](docs/modular-monolith.md).
Equipment, Media, Administration, Catalog, StudioRentals, Identity, Clients, Staff, Memberships, Scheduling, Billing, Payments, Accounting, Payroll and part of Marketing live under Modules.
Accounting owns washouts, payables and owner loans. Payroll owns bonuses, instructor earnings, referral payouts and receptionist KPI. Keep IMonthLock, IStaffPayables and ISalaryExpenses in Payroll.Contracts with implementations in Accounting. Administration retains MonthlyAllocationOverrides. Marketing owns partners and review uploads.
Scheduling owns customer booking operations. Memberships resolves ledger references through IPackageSessions. Billing owns invoices. Payments owns the payment ledger, checkout locks, PayOS reconciliation and Stripe webhooks. Keep the reverse calls through IInvoicePayments and IBookingPayments. Memberships grants packages via IPackageProvisioning. Identity owns sign-in, account linking and module policies.
Migration uses module contracts directly and no longer references Services.
Use Contracts from outside each module. Register legacy integrations in SoulPilates.Services/ModuleAdapters.
SharedKernel contains BaseEntity, PagedResult<T> and the shared settings encryption helper.
The following boundaries apply to the remaining legacy code.

## Critical Boundaries
- **Core Layer**: Contains domain Entities and Interfaces. No business logic or external dependencies allowed here.
- **Infrastructure Layer**: Exclusively manages database connection logic (`MongoDbContext`).
- **Services Layer**: Binds Core Interfaces to concrete orchestrations. Most domain specific code (e.g., wallet washouts, payroll aggregations) lives here.
- **API Layer**: The presentation tier handling ASP.NET controllers, JWT Authorization headers, and dependency injection `Program.cs`.

## Future AI Agents Keep In Mind
- Never inject Infrastructure directly into the API controllers. Always pass through the Interfaces injected via `Program.cs`.
- When tracking references (e.g., Attendance to CalendarSession to ClassBlueprint), remember MongoDB is a document store. Joins are executed via multiple queries inside the Service layers rather than `.Include()` statements typical of EntityFramework.
