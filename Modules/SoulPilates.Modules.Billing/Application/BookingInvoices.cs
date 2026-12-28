using MongoDB.Driver;
using SoulPilates.Modules.Billing.Contracts;

namespace SoulPilates.Modules.Billing.Application;

internal sealed class BookingInvoices(IMongoDatabase db, IInvoicePayments payments) : IBookingInvoices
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
        (await payments.ListAsync(invoiceId))
            .Sum(p => p.AmountPaid);

    public Task<bool> HasPendingPackageAsync(string clientId, string? productId) =>
        _invoices.Find(i => i.ClientId == clientId && i.Notes != null &&
            i.Notes.StartsWith("Online package purchase") && (i.Status == "UNPAID" || i.Status == "PENDING") &&
            i.Lines.Any(l => l.ProductId == productId)).AnyAsync();

    public Task<bool> ExistsAsync(string? attendanceId) =>
        _invoices.Find(i => i.Lines.Any(l => l.AttendanceId == attendanceId)).AnyAsync();

    public async Task<bool> ReopenAsync(string invoiceId) =>
        (await _invoices.UpdateOneAsync(i => i.Id == invoiceId && i.Status == "PAID",
            Builders<Invoice>.Update.Set(i => i.Status, "PARTIAL"))).ModifiedCount == 1;
}
