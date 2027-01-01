$login = Invoke-RestMethod -Method POST -Uri "http://localhost:5111/api/auth/login" -ContentType "application/json" -Body '{"email":"admin@soulpilates.com.vn","password":"password"}'
$token = $login.token
Write-Host "Logged in, token prefix: $($token.Substring(0,30))..."

$headers = @{Authorization="Bearer $token"}

# Unlock May 2026 first
Write-Host "`n=== Unlocking May 2026 ==="
try {
    $unlockResult = Invoke-RestMethod -Method POST -Uri "http://localhost:5111/api/accounting/washout/2026/5/lock" -ContentType "application/json" -Body '{"locked":false}' -Headers $headers
    Write-Host "Unlock result: locked=$($unlockResult.locked)"
} catch {
    Write-Host "Unlock error: $($_.Exception.Message)"
}

# Recompute May 2026 (params are query)
Write-Host "`n=== Recomputing May 2026 washout ==="
try {
    $result = Invoke-RestMethod -Method POST -Uri "http://localhost:5111/api/accounting/washout?month=5&year=2026" -Headers $headers
    Write-Host "Washout TotalPayroll: $($result.totalPayroll)"
    Write-Host "Washout TotalNetBeforeAllocations: $($result.totalNetBeforeAllocations)"
} catch {
    Write-Host "Recompute error: $($_.Exception.Message)"
}

# Check the summary
Write-Host "`n=== Getting washout summary ==="
$summary = Invoke-RestMethod -Uri "http://localhost:5111/api/accounting/washout/2026/5/summary" -Headers $headers
Write-Host "StaffPayables count: $($summary.staffPayables.Count)"
foreach ($sp in $summary.staffPayables) {
    Write-Host "  Staff: $($sp.staffName) | Salary: $($sp.salaryAmount) | Commission: $($sp.commissionAmount) | Total: $($sp.totalPayable)"
}
Write-Host "OwnerDistributions count: $($summary.distributions.Count)"
foreach ($od in $summary.distributions) {
    Write-Host "  Owner: $($od.ownerStaffId) | Salary: $($od.salaryAmount) | Commission: $($od.commissionAmount) | Allocation: $($od.allocationShare) | Total: $($od.totalPayable)"
}

# Check dashboard KPI
Write-Host "`n=== Dashboard KPI ==="
$kpis = Invoke-RestMethod -Uri "http://localhost:5111/api/analytics/dashboard-kpis" -Headers $headers
Write-Host "PayrollEstimateVnd: $($kpis.payrollEstimateVnd)"
Write-Host "PayrollEstimatePeriodLabel: $($kpis.payrollEstimatePeriodLabel)"
