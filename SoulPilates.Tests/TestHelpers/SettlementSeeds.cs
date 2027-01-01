using MongoDB.Bson;
using MongoDB.Driver;
using SoulPilates.Persistence.MongoDB;

namespace SoulPilates.Tests.Services;

internal static class SettlementSeeds
{
    public static async Task SeedInvoiceAsync(this MongoDbContext db, Invoice invoice,
        decimal? payment = null, DateTime? paymentDate = null)
    {
        await db.GetCollection<Invoice>("Invoices").InsertOneAsync(invoice);
        if (payment is null && invoice.Status != "PAID") return;

        await db.GetCollection<Payment>("Payments").InsertOneAsync(new Payment
        {
            InvoiceId = invoice.Id!,
            PaymentDate = paymentDate ?? invoice.IssueDate,
            AmountPaid = payment ?? invoice.TotalNet
        });
    }

    public static async Task SeedHeldClassAsync(this MongoDbContext db, CalendarSession session)
    {
        await db.GetCollection<CalendarSession>("CalendarSessions").InsertOneAsync(session);
        for (var i = 0; i < session.CurrentBookings; i++)
        {
            await db.GetCollection<Attendance>("Attendances").InsertOneAsync(new Attendance
            {
                CalendarSessionId = session.Id,
                ClientId = ObjectId.GenerateNewId().ToString(),
                BookedAt = session.StartTime,
                Status = "CHECKED_IN",
                PaymentMethod = "PAY_AT_STUDIO",
                AmountPaid = 200_000m,
                Quantity = 1
            });
        }
    }
}
