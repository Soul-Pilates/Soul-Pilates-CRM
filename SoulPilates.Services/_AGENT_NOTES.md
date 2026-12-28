# SoulPilates.Services

This project renders invoice receipts through QuestPDF. LegacyModuleAdapters registers the Billing contract IReceiptRenderer. UpdateCheckerService remains unregistered.

Business services now live in the projects under Modules. See [the architecture guide](../docs/modular-monolith.md) for ownership, dependencies and tests.

## Marketing and Billing

- `VoucherService.cs` **vs** `PromotionService.cs` — both deduct from an invoice but model different real-world flows:
  - **Vouchers** (`VoucherBatch` entity, Phase-1) = receptionist-picked B2B partner batches; the receptionist selects one from a dropdown at POS. Atomic `$inc` on `RedeemedCount`.
  - **Promotions** (`Promotion` entity, P3-S12) = customer-entered codes (e.g. `WELCOME10`); validated via the anonymous `POST /api/promotions/preview` endpoint that intentionally returns a **single generic failure reason** for every invalid case (typo, expired, exhausted, wrong product type, inactive) to defeat code enumeration. Same atomic `$inc` redemption pattern as vouchers.
  - Both stack on the same invoice; the POS clamps the combined discount at the cart subtotal so an invoice can't go negative.
