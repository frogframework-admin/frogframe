<#
.SYNOPSIS
    End-to-end reproducible importer for AdventureWorks sample data into the FrogFrame 'globex' tenant.
.DESCRIPTION
    Executes every step in sequence:
      (Auto) Ensures Globex tenant, accounting prerequisites & admin_globex user exist
      01_adventureworks_source.sql              - Loads AdventureWorks schemas & sample tables into PostgreSQL
      02_globex_aw_prerequisites.sql            - Seeds JobProfile 'Staff' for Employee import
      03_adventureworks_to_frogframe_masters.sql - Imports ItemGroup, Item, Customer, Vendor, Employee into 'globex'
      04_adventureworks_export_transactions.sql  - Exports shifted 2026 Sales & Purchase orders to JSON
      05_import_adventureworks_accounting.py     - Posts & submits SalesInvoice, PurchaseInvoice, PaymentEntry via REST API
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
    [int]$MaxSales = 40,
    [int]$MaxPurchases = 25,
    [double]$RateMultiplier = 15000,
    [switch]$SkipSales,
    [switch]$SkipPurchases,
    [switch]$SkipPayments,
    [switch]$DryRun
)

$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$nwDir = Join-Path (Split-Path -Parent $dir) "northwind-globex"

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

# Ensure shared Globex tenant, accounting COA/Company/BankAccount, and admin_globex exist on a fresh DB
$sharedPrereq = Join-Path $nwDir "02_globex_prerequisites.sql"
$sharedUser = Join-Path $nwDir "03_globex_user.sql"
if (Test-Path $sharedPrereq) {
    Write-Host "[0/5] Ensuring shared Globex accounting prerequisites & user..." -ForegroundColor DarkCyan
    Invoke-PsqlFile -FilePath $sharedPrereq -ExtraArgs @("-v", "tenant=$Tenant", "-v", "owner=$ApiUser")
    Invoke-PsqlFile -FilePath $sharedUser -ExtraArgs @("-v", "tenant=$Tenant")
}

Write-Host "[1/5] Loading AdventureWorks source schemas & tables (01_adventureworks_source.sql)..." -ForegroundColor Cyan
Invoke-PsqlFile -FilePath (Join-Path $dir "01_adventureworks_source.sql")

Write-Host "[2/5] Seeding AdventureWorks HR prerequisite JobProfile (02_globex_aw_prerequisites.sql)..." -ForegroundColor Cyan
Invoke-PsqlFile -FilePath (Join-Path $dir "02_globex_aw_prerequisites.sql") -ExtraArgs @("-v", "tenant=$Tenant", "-v", "owner=$ApiUser")

Write-Host "[3/5] Importing AdventureWorks master data into tenant '$Tenant' (03_adventureworks_to_frogframe_masters.sql)..." -ForegroundColor Cyan
Invoke-PsqlFile -FilePath (Join-Path $dir "03_adventureworks_to_frogframe_masters.sql") -ExtraArgs @(
    "-v", "tenant=$Tenant",
    "-v", "owner=$ApiUser",
    "-v", "company=$Company",
    "-v", "customer_group=Corporate",
    "-v", "vendor_group=Distributor",
    "-v", "uom=PCS",
    "-v", "job_profile=Staff",
    "-v", "income_account=$IncomeAccount",
    "-v", "expense_account=$ExpenseAccount",
    "-v", "currency=$Currency"
)

$txJson = Join-Path $dir "adventureworks_transactions.json"
Write-Host "[4/5] Exporting shifted $TargetYear AdventureWorks sales & purchase orders to $txJson..." -ForegroundColor Cyan
$exportSql = Join-Path $dir "04_adventureworks_export_transactions.sql"
$exportCmd = "docker exec -i $ContainerName psql -U $DbUser -d $DbName -v ON_ERROR_STOP=1 -At -v tenant=$Tenant -v target_year=$TargetYear -v max_sales=$MaxSales -v max_purchases=$MaxPurchases -f - < `"$exportSql`" > `"$txJson`""
cmd /c $exportCmd
if ($LASTEXITCODE -ne 0) {
    throw "Failed to export AdventureWorks transactions (exit code $LASTEXITCODE)"
}

Write-Host "[5/5] Posting and submitting SalesInvoices, PurchaseInvoices & PaymentEntries via REST API..." -ForegroundColor Cyan
$pyArgs = @(
    (Join-Path $dir "05_import_adventureworks_accounting.py"),
    "--input", $txJson,
    "--base-url", $BaseUrl,
    "--user", $ApiUser,
    "--password", $ApiPassword,
    "--company", $Company,
    "--bank-account", $BankAccount,
    "--income-account", $IncomeAccount,
    "--expense-account", $ExpenseAccount,
    "--cost-center", $CostCenter,
    "--currency", $Currency,
    "--rate-multiplier", $RateMultiplier
)
if ($SkipSales) { $pyArgs += "--skip-sales" }
if ($SkipPurchases) { $pyArgs += "--skip-purchases" }
if ($SkipPayments) { $pyArgs += "--skip-payments" }
if ($DryRun) { $pyArgs += "--dry-run" }

& python @pyArgs
if ($LASTEXITCODE -ne 0) {
    throw "AdventureWorks accounting import script failed (exit code $LASTEXITCODE)"
}

Write-Host "`nAll AdventureWorks steps completed successfully for tenant '$Tenant'." -ForegroundColor Green
