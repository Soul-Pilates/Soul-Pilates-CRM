using System.Runtime.CompilerServices;

// Exposes the few <c>internal</c> helpers (currently:
// <c>InvoiceService.ProvisionPackagesFromInvoiceAsync</c>, added in P3-S13) to the
// test project so we can unit-test webhooks without spinning up the renderer
// + email infrastructure.
[assembly: InternalsVisibleTo("SoulPilates.Tests")]
