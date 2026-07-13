# Agent Context: SoulPilates.Services

## Responsibilities
This holds the monolithic business logic of the ecosystem. It orchestrates database queries and ties multiple domain entities together to execute complex functions (POS multi-line billing, payroll washouts).

## Key Systems & Sub-Modules
- `InvoiceService.cs`: Manages payments. Critically, it incorporates **automated webhook logic** that checks if an invoice is `PAID` or `PARTIAL`, automatically provisioning the corresponding `ClientPackage` into the wallet.
- `WalletService.cs` / `SchedulingService.cs`: Act as sister modules. Scheduling relies on Wallet to successfully deduct credits before allowing a Class Booking.
- `PayrollService.cs` & `AccountingService.cs`: Performs complex aggregation spanning cross-module entities (Attendances vs Packages) to extract financial performance mappings based on split tiered constraints.
- `PackageExpiryBackgroundService.cs`: A `.NET HostedService` Daemon running indefinitely looping tasks to automatically scrub database timestamps and expire unused packages.
- `VoucherService.cs` **vs** `PromotionService.cs` — both deduct from an invoice but model different real-world flows:
  - **Vouchers** (`VoucherBatch` entity, Phase-1) = receptionist-picked B2B partner batches; the receptionist selects one from a dropdown at POS. Atomic `$inc` on `RedeemedCount`.
  - **Promotions** (`Promotion` entity, P3-S12) = customer-entered codes (e.g. `WELCOME10`); validated via the anonymous `POST /api/promotions/preview` endpoint that intentionally returns a **single generic failure reason** for every invalid case (typo, expired, exhausted, wrong product type, inactive) to defeat code enumeration. Same atomic `$inc` redemption pattern as vouchers.
  - Both stack on the same invoice; the POS clamps the combined discount at the cart subtotal so an invoice can't go negative.

## Future AI Agents Keep In Mind
- `Services` reference `Infrastructure` ONLY through `MongoDbContext`. 
- Be extremely cautious when modifying `InvoiceService.cs` object interactions. Modifying webhook hooks here directly impacts frontend wallet logic stability.
