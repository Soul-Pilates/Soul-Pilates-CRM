// Read-only. Run against the restored database before any production change.
(() => {
  const number = "SP-INV-260703-0007";
  const invoices = db.Invoices.find({InvoiceNumber: number}).sort({IssueDate: 1, _id: 1}).toArray();
  printjson(invoices.map(i => ({
    id: i._id, issued: i.IssueDate, created: i.CreatedAt, status: i.Status,
    sameClientAsFirst: String(i.ClientId) === String(invoices[0].ClientId),
    total: i.TotalNet, method: i.PaymentMethod,
    lines: (i.Lines || []).map(l => ({attendance: l.AttendanceId, product: l.ProductId, quantity: l.Quantity, total: l.LineTotal})),
    payments: db.Payments.find({InvoiceId: {$in: [i._id, String(i._id)]}},
      {AmountPaid: 1, PaymentDate: 1, PaymentMethod: 1, ReversesPaymentId: 1, SettlementReference: 1}).toArray(),
    orders: db.PayOsAttempts.find({InvoiceId: {$in: [i._id, String(i._id)]}},
      {Status: 1, Purpose: 1, Amount: 1, Provider: 1}).toArray()
  })));
  printjson(db.Invoices.aggregate([
    {$match: {InvoiceNumber: {$gte: "SP-INV-", $lt: "SP-INV."}}},
    {$group: {_id: "$InvoiceNumber", count: {$sum: 1}}},
    {$match: {count: {$gt: 1}}}
  ]).toArray());
})();
