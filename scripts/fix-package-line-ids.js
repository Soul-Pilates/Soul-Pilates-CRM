const dbx = db.getSiblingDB("soulpilates");
for (const pkg of dbx.ClientPackages.find({ InvoiceLineId: { $type: "objectId" } })) {
  dbx.ClientPackages.updateOne(
    { _id: pkg._id },
    { $set: { InvoiceLineId: pkg.InvoiceLineId.toString() } },
  );
}
print("package_invoice_line_ids_fixed");
