using MongoDB.Driver;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class BookingInvoices(IMongoDatabase db) : IBookingInvoices
{
    private readonly IMongoCollection<Invoice> _invoices = db.GetCollection<Invoice>("Invoices");

    public Task<List<Invoice>> ListAsync(List<string> attendanceIds) =>
        _invoices.Find(Builders<Invoice>.Filter.ElemMatch(i => i.Lines,
            Builders<InvoiceLine>.Filter.In(l => l.AttendanceId, attendanceIds))).ToListAsync();

    public async Task<Invoice?> FindAsync(string attendanceId) =>
        await _invoices.Find(Builders<Invoice>.Filter.ElemMatch(i => i.Lines,
            l => l.AttendanceId == attendanceId)).FirstOrDefaultAsync();

    public async Task<Invoice?> FindRentalAsync(string? invoiceId, string? sessionId)
    {
        if (!string.IsNullOrWhiteSpace(invoiceId))
        {
            var linked = await _invoices.Find(i => i.Id == invoiceId).FirstOrDefaultAsync();
            if (linked != null) return linked;
        }
        if (string.IsNullOrWhiteSpace(sessionId)) return null;
        return await _invoices.Find(Builders<Invoice>.Filter.ElemMatch(i => i.Lines,
            l => l.CalendarSessionId == sessionId)).SortByDescending(i => i.IssueDate).FirstOrDefaultAsync();
    }

    public Task InsertAsync(Invoice invoice) => _invoices.InsertOneAsync(invoice);

    public Task ReplaceAsync(Invoice invoice) => _invoices.ReplaceOneAsync(i => i.Id == invoice.Id, invoice);

    public Task MarkPaidAsync(string invoiceId) =>
        _invoices.UpdateOneAsync(i => i.Id == invoiceId, Builders<Invoice>.Update.Set(i => i.Status, "PAID"));

    public Task MoveAsync(string attendanceId, string replacementId, string sessionId) =>
        _invoices.UpdateManyAsync(i => i.Lines.Any(l => l.AttendanceId == attendanceId),
            Builders<Invoice>.Update.Set("Lines.$.AttendanceId", MongoDB.Bson.ObjectId.Parse(replacementId))
                .Set("Lines.$.CalendarSessionId", MongoDB.Bson.ObjectId.Parse(sessionId)));

    public async Task<decimal> PaidAsync(string invoiceId) =>
        (await db.GetCollection<Payment>("Payments").Find(p => p.InvoiceId == invoiceId).ToListAsync())
            .Sum(p => p.AmountPaid);
}
