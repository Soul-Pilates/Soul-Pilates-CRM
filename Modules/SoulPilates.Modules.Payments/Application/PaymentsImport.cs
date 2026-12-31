using MongoDB.Driver;
using SoulPilates.Modules.Payments.Contracts;

namespace SoulPilates.Modules.Payments.Application;

internal sealed class PaymentsImport(IMongoDatabase db) : IPaymentsImport
{
    private readonly IMongoCollection<Payment> _payments = db.GetCollection<Payment>("Payments");

    public Task InsertPaymentAsync(Payment item, CancellationToken ct) =>
        _payments.InsertOneAsync(item, cancellationToken: ct);
}
