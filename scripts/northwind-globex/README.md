# Northwind -> FrogFrame (`globex` Tenant) Reproducible Importer

This directory contains self-contained, step-by-step files to restore and import the **Northwind** sample dataset (master data + submitted accounting transactions) into the **`globex`** tenant on any fresh FrogFrame database.

## Files & Steps

| Step | File | Purpose |
| --- | --- | --- |
| 1 | `01_northwind_source.sql` | Creates the `northwind` PostgreSQL schema and loads the Northwind sample tables (`categories`, `products`, `customers`, `suppliers`, `orders`, `order_details`, etc.). |
| 2 | `02_globex_prerequisites.sql` | Ensures the `globex` tenant exists and seeds all required accounting master data (`Company` `GLOBEX`, `BankAccount` `BANK-BCA-01`, `Account` COA, `FiscalYear` 2026–2027, `AccountingPeriod` 2026-01..2026-12 Open, `CostCenter`, `CustomerGroup`, `VendorGroup`, `UOM`, `Currency`, `Bank`, `PaymentTerm`, `HolidayList`). |
| 3 | `03_globex_user.sql` | Creates the `admin_globex` user in `frogframe_users` (tenant `globex`, roles `Administrator`, `System Manager`, password `Globex!2026`) used for REST API authentication. |
| 4 | `04_northwind_to_frogframe_masters.sql` | Imports Northwind `ItemGroup`, `Item`, `Customer`, and `Vendor` documents into tenant `globex` (idempotent `ON CONFLICT DO UPDATE`). |
| 5 | `05_northwind_export_transactions.sql` | Exports Northwind orders as JSON (`northwind_orders.json`), shifting historical 1996–1998 order dates into the open `2026` fiscal year. |
| 6 | `06_import_northwind_accounting.py` | Authenticates as `admin_globex` against FrogFrame REST API and creates + submits `SalesInvoice` and `PaymentEntry` documents so GL entries, SHA-256 hash chains, Trial Balance, P&L, Balance Sheet, and AR Aging are generated cleanly. |
| All | `run_all.ps1` | Runs steps 1 through 6 sequentially against the local Docker PostgreSQL container (`frogframe-postgres`) and FrogFrame app (`http://localhost:5080`). |

## Quick Restore on a New Database

Ensure `frogframe-postgres` and `frogframe-app` are running and migrated, then execute:

```powershell
.\scripts\northwind-globex\run_all.ps1
```

### Optional Parameters

```powershell
# Preview API payloads without posting transactions
.\scripts\northwind-globex\run_all.ps1 -DryRun

# Import 100 orders instead of the default 50
.\scripts\northwind-globex\run_all.ps1 -MaxOrders 100
```

> **Note**: Steps 1–4 are idempotent and safe to re-run. Step 6 creates new `SalesInvoice` and `PaymentEntry` documents via the REST API, so only run Step 6 once per fresh database (or clear existing `SalesInvoice` / `PaymentEntry` documents first).
