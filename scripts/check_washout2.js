// Check if there are multiple payroll runs per month and also verify washout Dec 2025 discrepancy

print("=== PayrollRun count per month ===");
var allRuns = db.PayrollRuns.find({}).sort({PeriodEnd:1}).toArray();
var runsByMonth = {};
allRuns.forEach(function(r) {
    var key = r.PeriodStart.toISOString().substring(0,7);
    if (!runsByMonth[key]) runsByMonth[key] = [];
    runsByMonth[key].push({id: r._id, total: r.TotalPayroll, start: r.PeriodStart, end: r.PeriodEnd});
});
for (var k in runsByMonth) {
    print("  " + k + ": " + runsByMonth[k].length + " run(s) → sum = " + 
        runsByMonth[k].reduce(function(s, r) { return s + parseFloat(r.total.toString()); }, 0));
}

print("\n=== Dec 2025 payroll runs vs washout ===");
var decWashout = db.MonthlyWashouts.findOne({Year:2025, Month:12});
print("Washout TotalPayroll:", decWashout ? decWashout.TotalPayroll : "N/A");
var decStart = new Date("2025-12-01T00:00:00Z");
var decEnd = new Date("2025-12-31T23:59:59.999Z");
db.PayrollRuns.find({PeriodEnd: {$gte: decStart, $lte: decEnd}}).forEach(function(d) {
    print("  PayrollRun:", d._id, "Period:", d.PeriodStart, "to", d.PeriodEnd, "Total:", d.TotalPayroll);
    d.Results.forEach(function(r) {
        print("    →", r.InstructorNameSnapshot, "= ", r.TotalPay);
    });
});

print("\n=== March 2026 payroll runs vs washout ===");
var marWashout = db.MonthlyWashouts.findOne({Year:2026, Month:3});
print("Washout TotalPayroll:", marWashout ? marWashout.TotalPayroll : "N/A");
print("PayrollRun TotalPayroll: 39,727,775 (Nhi 34,727,775 + Santino 5,000,000)");
print("Washout shows: 48,670,969.40 → discrepancy of ~8,943,194.40");
print("This suggests there may be ANOTHER payroll run overlapping March?");

// Check for overlapping payroll runs
print("\n=== Looking for any payroll runs overlapping March ===");
var marStart = new Date("2026-03-01T00:00:00Z");
var marEnd = new Date("2026-03-31T23:59:59.999Z");
db.PayrollRuns.find({PeriodEnd: {$gte: marStart, $lte: marEnd}}).forEach(function(d) {
    print("  ", d._id, "Period:", d.PeriodStart.toISOString(), "to", d.PeriodEnd.toISOString(), "Total:", d.TotalPayroll);
});

print("\n=== Owner Salary info (are owners also staff?) ===");
db.OwnerProfiles.find({}).forEach(function(o) {
    print("  Owner:", o.Name, "StaffId:", o.StaffId, "Active:", o.IsActiveOwner);
});

print("\n=== Staff with salary ===");
db.Staff.find({BaseSalary: {$gt: 0}}, {Name:1, BaseSalary:1, IsInstructor:1}).forEach(function(s) {
    print("  Staff:", s.Name, "BaseSalary:", s.BaseSalary, "IsInstructor:", s.IsInstructor);
});
