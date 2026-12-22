# AdventureWorks -> FrogFrame (`globex` Tenant) Reproducible Importer

This directory contains self-contained, step-by-step files to restore and import the **AdventureWorks** sample dataset (Order-to-Cash + Procure-to-Pay + HR Employees) into the **`globex`** tenant on any fresh FrogFrame database.

## Files & Steps

| Step | File | Purpose |
| --- | --- | --- |
| 0 | `../northwind-globex/02_globex_prerequisites.sql` & `03_globex_user.sql` | Automatically applied by `run_all.ps1` to ensure tenant `globex`, accounting COA/Company/BankAccount, and `admin_globex` exist on a fresh database. |
| 1 | `01_adventureworks_source.sql` | Creates AdventureWorks PostgreSQL schemas (`production`, `sales`, `purchasing`, `person`, `humanresources`) and loads the official AdventureWorks sample tables. |
| 2 | `02_globex_aw_prerequisites.sql` | Seeds `JobProfile` `Staff` into tenant `globex` for Employee records. |
| 3 | `03_adventureworks_to_frogframe_masters.sql` | Imports `ItemGroup` (categories & subcategories), `Item`, `Customer` (500), `Vendor`, and `Employee` into tenant `globex`. |
| 4 | `04_adventureworks_export_transactions.sql` | Exports shifted `2026` sales orders (`max_sales=40`) and purchase orders (`max_purchases=25`) to `adventureworks_transactions.json`. |
| 5 | `05_import_adventureworks_accounting.py` | Authenticates as `admin_globex` against FrogFrame REST API and posts + submits `SalesInvoice`, `PurchaseInvoice`, and `PaymentEntry` (Receive & Pay) with automatic HTTP 429 rate-limit retry and `If-Match` ETag handling. |
| All | `run_all.ps1` | Runs every step sequentially against `frogframe-postgres` and `http://localhost:5080`. |

## Quick Restore on a New Database

```powershell
# Run Northwind + AdventureWorks together, or AdventureWorks standalone:
.\scripts\northwind-globex\run_all.ps1
.\scripts\adventureworks-globex\run_all.ps1
```
