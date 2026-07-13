const db = db.getSiblingDB('soulpilates');

const incomeTotal = db.Invoices.aggregate([
  { $match: { InvoiceNumber: { $regex: /^SP-MIG-/ } } },
  { $group: { _id: null, total: { $sum: "$TotalNet" } } }
]).toArray();

const merchTotal = db.Invoices.aggregate([
  { $match: { InvoiceNumber: { $regex: /^SP-MERCH-/ } } },
  { $group: { _id: null, total: { $sum: "$TotalNet" } } }
]).toArray();

const allInvoices = db.Invoices.countDocuments();
const allPayments = db.Payments.countDocuments();
const allClients = db.Clients.countDocuments();
const allAttendances = db.Attendances.countDocuments();
const allExpenses = db.Expenses.countDocuments();
const allPackages = db.ClientPackages.countDocuments();

const incomeNet = incomeTotal[0]?.total || 0;
const merchNet = merchTotal[0]?.total || 0;
const combined = incomeNet + merchNet;
const target = 555241888;
const delta = combined - target;

print('=== FINANCIAL VALIDATION ===');
print('Income Log Net Total:  ' + incomeNet);
print('Merchandise Net Total: ' + merchNet);
print('Combined Revenue:      ' + combined);
print('Target Revenue:        ' + target);
print('Delta (variance):      ' + delta);
print('');
print('=== COLLECTION COUNTS ===');
print('Invoices:    ' + allInvoices);
print('Payments:    ' + allPayments);
print('Clients:     ' + allClients);
print('Attendances: ' + allAttendances);
print('Expenses:    ' + allExpenses);
print('ClientPkgs:  ' + allPackages);
