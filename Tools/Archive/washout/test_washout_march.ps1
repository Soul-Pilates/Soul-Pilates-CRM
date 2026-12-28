$login = Invoke-RestMethod -Method POST -Uri "http://localhost:5111/api/auth/login" -ContentType "application/json" -Body '{"email":"admin@soulpilates.com.vn","password":"password"}'
$token = $login.token
$headers = @{Authorization="Bearer $token"}

# Unlock and recompute March 2026 (Santino was teaching here)
Write-Host "=== Unlocking March 2026 ==="
try {
    Invoke-RestMethod -Method POST -Uri "http://localhost:5111/api/accounting/washout/2026/3/lock" -ContentType "application/json" -Body '{"locked":false}' -Headers $headers | Out-Null
    Write-Host "Unlocked"
} catch { Write-Host "Already unlocked or not locked" }

Write-Host "`n=== Recomputing March 2026 washout ==="
try {
    $result = Invoke-RestMethod -Method POST -Uri "http://localhost:5111/api/accounting/washout?month=3&year=2026" -Headers $headers
    Write-Host "Washout TotalPayroll: $($result.totalPayroll)"
} catch {
    Write-Host "Error: $($_.Exception.Message)"
}

Write-Host "`n=== March 2026 Summary ==="
$summary = Invoke-RestMethod -Uri "http://localhost:5111/api/accounting/washout/2026/3/summary" -Headers $headers
Write-Host "StaffPayables count: $($summary.staffPayables.Count)"
foreach ($sp in $summary.staffPayables) {
    Write-Host "  Staff: $($sp.staffName) | Salary: $($sp.salaryAmount) | Commission: $($sp.commissionAmount) | Total: $($sp.totalPayable)"
}
Write-Host "OwnerDistributions count: $($summary.distributions.Count)"
foreach ($od in $summary.distributions) {
    Write-Host "  Owner: $($od.ownerStaffId) | Salary: $($od.salaryAmount) | Commission: $($od.commissionAmount) | Allocation: $($od.allocationShare) | Total: $($od.totalPayable)"
}
