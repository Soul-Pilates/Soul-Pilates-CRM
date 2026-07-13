// Owner-staff cross-reference (fixed)

var ownerProfiles = db.OwnerProfiles.find({IsActiveOwner: true}).toArray();
var ownerStaffIds = ownerProfiles.map(function(o) { return o.StaffId.toString(); });
print("Owner StaffIds:", JSON.stringify(ownerStaffIds));

print("\n=== PayrollRun instructors — which are owners? ===");
db.PayrollRuns.find({}).sort({PeriodEnd:1}).forEach(function(d) {
    var monthLabel = d.PeriodStart.toISOString().substring(0,7);
    d.Results.forEach(function(r) {
        var isOwner = ownerStaffIds.indexOf(r.InstructorId.toString()) >= 0;
        print("  " + monthLabel + " | " + r.InstructorNameSnapshot +
              " (ID:" + r.InstructorId + ") isOwner:" + isOwner +
              " BaseSalary:" + r.BaseSalaryAmount +
              " Total:" + r.TotalPay);
    });
});

// The key finding: which instructors are NOT owners and need StaffPayable rows?
print("\n=== NON-OWNER instructors needing StaffPayable rows ===");
db.PayrollRuns.find({}).sort({PeriodEnd:1}).forEach(function(d) {
    var monthLabel = d.PeriodStart.toISOString().substring(0,7);
    d.Results.forEach(function(r) {
        var isOwner = ownerStaffIds.indexOf(r.InstructorId.toString()) >= 0;
        if (!isOwner) {
            print("  NEEDS StaffPayable: " + monthLabel + " | " + r.InstructorNameSnapshot +
                  " → Salary:" + r.BaseSalaryAmount +
                  " Commission:" + (parseFloat(r.TotalPay.toString()) - parseFloat(r.BaseSalaryAmount.toString())).toFixed(2) +
                  " Total:" + r.TotalPay);
        }
    });
});

// ALSO: Washout TotalPayroll includes owner salaries that are NOT reflected on OwnerDistribution rows
print("\n=== OWNER instructors — salary NOT on OwnerDistribution ===");
db.PayrollRuns.find({}).sort({PeriodEnd:1}).forEach(function(d) {
    var monthLabel = d.PeriodStart.toISOString().substring(0,7);
    d.Results.forEach(function(r) {
        var isOwner = ownerStaffIds.indexOf(r.InstructorId.toString()) >= 0;
        if (isOwner) {
            print("  OWNER salary missing from distribution: " + monthLabel + " | " + r.InstructorNameSnapshot +
                  " → Salary:" + r.BaseSalaryAmount +
                  " Commission:" + (parseFloat(r.TotalPay.toString()) - parseFloat(r.BaseSalaryAmount.toString())).toFixed(2) +
                  " Total:" + r.TotalPay);
        }
    });
});

// Washout vs PayrollRun alignment check  
print("\n=== Washout TotalPayroll vs PayrollRun sum ===");
db.MonthlyWashouts.find({}).sort({Year:1, Month:1}).forEach(function(w) {
    var start = new Date(Date.UTC(w.Year, w.Month - 1, 1));
    var end = new Date(Date.UTC(w.Year, w.Month, 1));
    end.setTime(end.getTime() - 1);
    var runs = db.PayrollRuns.find({PeriodEnd: {$gte: start, $lte: end}}).toArray();
    var runSum = runs.reduce(function(s, r) { return s + parseFloat(r.TotalPayroll.toString()); }, 0);
    var washoutPayroll = parseFloat(w.TotalPayroll.toString());
    var diff = washoutPayroll - runSum;
    print("  " + w.Year + "-" + String(w.Month).padStart(2,"0") +
          " | Washout: " + washoutPayroll.toFixed(2) +
          " | RunSum: " + runSum.toFixed(2) +
          " | Diff: " + diff.toFixed(2) +
          (Math.abs(diff) > 1 ? " ⚠ MISMATCH" : " ✓"));
});
