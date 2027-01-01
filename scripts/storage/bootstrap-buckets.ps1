# Soul Pilates — RustFS bucket bootstrap (PowerShell)
#
# Idempotently creates the public bucket and grants anonymous read.
# Requires `mc` (MinIO Client) on PATH:
#   winget install --id=MinIO.MinIOClient -e
#
# If you don't have `mc`, the RustFS web console at http://localhost:9101
# can be used to create the bucket and set the access policy manually.

$ErrorActionPreference = "Stop"

$Endpoint   = "http://localhost:9300"
$Alias      = "spilates"
$Bucket     = "soulpilates-public"
$AccessKey  = "rustfsadmin"
$SecretKey  = "rustfsadmin123"

if (-not (Get-Command mc -ErrorAction SilentlyContinue)) {
    Write-Host "mc (MinIO Client) not found on PATH." -ForegroundColor Red
    Write-Host "Install with: winget install -e --id MinIO.Client"
    Write-Host "Or use the RustFS web console at http://localhost:9301 to create the '$Bucket' bucket and set anonymous-read policy."
    exit 1
}

Write-Host "[1/3] Setting mc alias '$Alias' -> $Endpoint"
mc alias set $Alias $Endpoint $AccessKey $SecretKey | Out-Null

Write-Host "[2/3] Creating bucket '$Bucket' (if missing)"
mc mb --ignore-existing "$Alias/$Bucket" | Out-Null

Write-Host "[3/3] Setting anonymous read on '$Bucket'"
mc anonymous set download "$Alias/$Bucket" | Out-Null

Write-Host ""
Write-Host "Done. Public URL base: $Endpoint/$Bucket" -ForegroundColor Green
