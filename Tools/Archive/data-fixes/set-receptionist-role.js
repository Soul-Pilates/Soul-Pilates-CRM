const dbx = db.getSiblingDB("soulpilates");
dbx.Users.updateOne(
  { Email: "sarah@soulpilates.test" },
  { $set: { Role: "Receptionist" } },
);
print("receptionist_role_updated");
