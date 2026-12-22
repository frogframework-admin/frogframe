<#
.SYNOPSIS
    End-to-end reproducible importer for Northwind sample data into the FrogFrame 'globex' tenant.
.DESCRIPTION
    Executes every step in sequence:
      01_northwind_source.sql              - Loads Northwind PostgreSQL tables into schema 'northwind'
      02_globex_prerequisites.sql          - Seeds tenant 'globex' and accounting master prerequisites
      03_globex_user.sql                   - Creates 'admin_globex' administrator user for REST API login
      04_northwind_to_frogframe_masters.sql - Imports ItemGroup, Item, Customer, Vendor into 'globex'
      05_northwind_export_transactions.sql  - Exports shifted 2026 Northwind orders to northwind_orders.json
      06_import_northwind_accounting.py     - Posts & submits SalesInvoice and PaymentEntry via REST API
#>
[CmdletBinding()]
param(
    [string]$ContainerName = "frogframe-postgres",
    [string]$DbUser = "frogframe",
    [string]$DbName = "frogframe",
    [string]$Tenant = "globex",
    [string]$BaseUrl = "http://localhost:5080",
    [string]$ApiUser = "admin_globex",
    [string]$ApiPassword = "Globex!2026",
    [string]$Company = "GLOBEX",
    [string]$BankAccount = "BANK-BCA-01",
    [string]$IncomeAccount = "4100",
    [string]$ExpenseAccount = "5100",
    [string]$CostCenter = "CC-200",
    [string]$Currency = "IDR",
    [int]$TargetYear = 2026,
    [int]$MaxOrders = 50,
    [double]$RateMultiplier = 15000,
    [switch]$SkipPayments,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path

function Invoke-PsqlFile {
    param(
        [string]$FilePath,
        [string[]]$ExtraArgs = @()
    )
    $argStr = ($ExtraArgs -join " ")
    $cmd = "docker exec -i $ContainerName psql -U $DbUser -d $DbName -v ON_ERROR_STOP=1 $argStr -f - < `"$FilePath`""
    cmd /c $cmd
    if ($LASTEXITCODE -ne 0) {
        throw "psql failed for $FilePath (exit code $LASTEXITCODE)"
    }
}

Write-Host "[1/6] Loading Northwind source schema (01_northwind_source.sql)..." -ForegroundColor Cyan
Invoke-PsqlFile -FilePath (Join-Path $dir "01_northwind_source.sql")

Write-Host "[2/6] Seeding Globex tenant and accounting prerequisites (02_globex_prerequisites.sql)..." -ForegroundColor Cyan
Invoke-PsqlFile -FilePath (Join-Path $dir "02_globex_prerequisites.sql") -ExtraArgs @("-v", "tenant=$Tenant", "-v", "owner=$ApiUser")

Write-Host "[3/6] Ensuring Globex API administrator user (03_globex_user.sql)..." -ForegroundColor Cyan
Invoke-PsqlFile -FilePath (Join-Path $dir "03_globex_user.sql") -ExtraArgs @("-v", "tenant=$Tenant")

Write-Host "[4/6] Importing Northwind master data into tenant '$Tenant' (04_northwind_to_frogframe_masters.sql)..." -ForegroundColor Cyan
Invoke-PsqlFile -FilePath (Join-Path $dir "04_northwind_to_frogframe_masters.sql") -ExtraArgs @(
    "-v", "tenant=$Tenant",
    "-v", "nw_schema=northwind",
    "-v", "owner=$ApiUser",
    "-v", "customer_group=Corporate",
    "-v", "vendor_group=Distributor",
    "-v", "uom=PCS",
    "-v", "income_account=$IncomeAccount",
    "-v", "expense_account=$ExpenseAccount",
    "-v", "currency=$Currency"
)

$ordersJson = Join-Path $dir "northwind_orders.json"
Write-Host "[5/6] Exporting shifted $TargetYear Northwind orders to $ordersJson..." -ForegroundColor Cyan
$exportSql = Join-Path $dir "05_northwind_export_transactions.sql"
$exportCmd = "docker exec -i $ContainerName psql -U $DbUser -d $DbName -v ON_ERROR_STOP=1 -At -v nw_schema=northwind -v target_year=$TargetYear -v max_orders=$MaxOrders -f - < `"$exportSql`" > `"$ordersJson`""
cmd /c $exportCmd
if ($LASTEXITCODE -ne 0) {
    throw "Failed to export Northwind orders (exit code $LASTEXITCODE)"
}

Write-Host "[6/6] Posting and submitting SalesInvoices & PaymentEntries via REST API..." -ForegroundColor Cyan
$pyArgs = @(
    (Join-Path $dir "06_import_northwind_accounting.py"),
    "--input", $ordersJson,
    "--base-url", $BaseUrl,
    "--user", $ApiUser,
    "--password", $ApiPassword,
    "--company", $Company,
    "--bank-account", $BankAccount,
    "--income-account", $IncomeAccount,
    "--cost-center", $CostCenter,
    "--currency", $Currency,
    "--rate-multiplier", $RateMultiplier
)
if ($SkipPayments) { $pyArgs += "--skip-payments" }
if ($DryRun) { $pyArgs += "--dry-run" }

& python @pyArgs
if ($LASTEXITCODE -ne 0) {
    throw "Accounting import script failed (exit code $LASTEXITCODE)"
}

Write-Host "`nAll steps completed successfully for tenant '$Tenant'." -ForegroundColor Green
