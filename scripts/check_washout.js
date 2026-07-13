// Diagnostic script: verify washout calculations against payroll data

print("=== StaffPayables count ===");
print("Count:", db.StaffPayables.countDocuments({}));

print("\n=== PayrollRuns (all months) ===");
db.PayrollRuns.find({}, {PeriodStart:1, PeriodEnd:1, TotalPayroll:1})
  .sort({PeriodEnd: 1}).forEach(function(d) {
    var start = d.PeriodStart.toISOString().substring(0,10);
    var end = d.PeriodEnd.toISOString().substring(0,10);
    print("  " + start + " → " + end + " | TotalPayroll: " + d.TotalPayroll);
  });

print("\n=== MonthlyWashouts (TotalPayroll comparison) ===");
db.MonthlyWashouts.find({}, {Year:1, Month:1, TotalPayroll:1, TotalSalesRevenue:1, TotalFixedExpenses:1, TotalNetBeforeAllocations:1, OwnersPool:1})
  .sort({Year:1, Month:1}).forEach(function(w) {
    print("  " + w.Year + "-" + String(w.Month).padStart(2,"0") +
          " | Revenue: " + w.TotalSalesRevenue +
          " | Payroll: " + w.TotalPayroll +
          " | FixedExp: " + w.TotalFixedExpenses +
          " | Net: " + w.TotalNetBeforeAllocations +
          " | OwnersPool: " + w.OwnersPool);
  });

print("\n=== OwnerDistributions — Salary/Commission breakdown ===");
db.OwnerDistributions.find({}).sort({Year:1, Month:1}).forEach(function(d) {
    print("  " + d.Year + "-" + String(d.Month).padStart(2,"0") +
          " | OwnerStaffId: " + d.OwnerStaffId +
          " | Allocation: " + d.AllocationShare +
          " | Salary: " + d.SalaryAmount +
          " | Commission: " + d.CommissionAmount +
          " | Reimbursement: " + d.ReimbursementAmount +
          " | Bonus: " + d.BonusAmount +
          " | LoanAdj: " + d.LoanAdjustment +
          " | TotalPayable: " + d.TotalPayable);
  });

print("\n=== Instructor breakdown per PayrollRun ===");
db.PayrollRuns.find({}).sort({PeriodEnd:1}).forEach(function(d) {
    var monthLabel = d.PeriodStart.toISOString().substring(0,7);
    d.Results.forEach(function(r) {
        print("  " + monthLabel + " | " + r.InstructorNameSnapshot +
              " → BaseSalary: " + r.BaseSalaryAmount +
              " | GroupEarnings: " + r.GroupClassEarnings +
              " | PrivateEarnings: " + r.PrivateClassEarnings +
              " | TotalPay: " + r.TotalPay);
    });
  });

print("\n=== ANALYSIS: PayrollRun.TotalPayroll is in washout but NOT broken into StaffPayable rows ===");
print("StaffPayables collection is EMPTY → instructor salaries/commissions are NOT distributed to individual payees");
print("They are only subtracted as a lump sum from the net before allocations.");
