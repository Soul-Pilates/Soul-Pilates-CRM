const dbx = db.getSiblingDB("soulpilates");
const fields = [
  "ReceptionistDailyTasks",
  "ReceptionistRevenueTiers",
  "ReceptionistPackageSalesTiers",
  "ReceptionistGoogleReviewTiers",
];

for (const coll of ["Settings", "GlobalSettings"]) {
  const doc = dbx.getCollection(coll).findOne();
  if (!doc) continue;

  for (const field of fields) {
    if (!Array.isArray(doc[field])) continue;
    doc[field] = doc[field].map((item) => {
      if (item.Id !== undefined) {
        item._id = item.Id;
        delete item.Id;
      }
      return item;
    });
  }

  dbx.getCollection(coll).replaceOne({ _id: doc._id }, doc);
}

print("settings_nested_ids_fixed");
