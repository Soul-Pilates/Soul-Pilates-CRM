const dbx = db.getSiblingDB("soulpilates");
for (const session of dbx.CalendarSessions.find({ FreelancePackageId: { $type: "objectId" } })) {
  dbx.CalendarSessions.updateOne(
    { _id: session._id },
    { $set: { FreelancePackageId: session.FreelancePackageId.toString() } },
  );
}
print("freelance_package_ids_fixed");
