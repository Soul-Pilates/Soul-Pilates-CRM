# Agent Context: .NET Backend Architecture (Soul Pilates)

## Responsibilities
The .NET 10 backend is migrating to a [modular monolith](docs/modular-monolith.md).
Equipment, Media, Administration, Catalog, StudioRentals, Identity, Clients, Staff, Memberships, Scheduling, Billing, Payments, Accounting, Payroll, Marketing, Notifications and Reporting live under Modules.
Accounting owns washouts, payables and owner loans. Payroll owns bonuses, instructor earnings, referral payouts and receptionist KPI. Keep IMonthLock, IStaffPayables and ISalaryExpenses in Payroll.Contracts with implementations in Accounting. Administration retains MonthlyAllocationOverrides. Marketing owns partners, review uploads, promotions, vouchers and visitor tracking. Billing links redemptions to invoices via IInvoiceRedemptions.
Notifications owns email, push and reminder workers. Use INotificationUsers, IReminderSchedule, IEmailClients and IRetentionPackages for recipient data and reminder state. Reporting reads business collections for analytics and exports.
Scheduling owns customer booking operations. Memberships resolves ledger references through IPackageSessions. Billing owns invoices. Payments owns the payment ledger, checkout locks, PayOS reconciliation and Stripe webhooks. Keep the reverse calls through IInvoicePayments and IBookingPayments. Memberships grants packages via IPackageProvisioning. Identity owns sign-in, account linking and module policies.
Migration is a separate CLI. Each command receives module import contracts from Program.BuildCommandTable. Tracking owns MigrationImportLog. Only wipe receives database-wide maintenance access. Check the resolved database with ping before a commit.
Use Contracts from outside each module. Register legacy integrations in SoulPilates.Services/ModuleAdapters.
SharedKernel contains BaseEntity, PagedResult<T> and the shared settings encryption helper.
The following boundaries apply to the remaining legacy code.

## Critical Boundaries
- **Core Layer**: Contains legacy configuration, exceptions and document contracts. Only SharedKernel may be referenced as a project.
- **Infrastructure Layer**: Exclusively manages database connection logic (`MongoDbContext`).
- **Services Layer**: Provides the PDF renderer and the IReceiptRenderer adapter for Billing.
- **API Layer**: The presentation tier handling ASP.NET controllers, JWT Authorization headers, and dependency injection `Program.cs`.

## Future AI Agents Keep In Mind
- Never inject Infrastructure directly into the API controllers. Always pass through the Interfaces injected via `Program.cs`.
- When tracking references (e.g., Attendance to CalendarSession to ClassBlueprint), remember MongoDB is a document store. Joins are executed via multiple queries inside the Service layers rather than `.Include()` statements typical of EntityFramework.
