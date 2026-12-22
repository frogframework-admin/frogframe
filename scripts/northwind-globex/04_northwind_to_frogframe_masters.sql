-- =============================================================================
-- Northwind (PostgreSQL) -> FrogFrame Master Data Importer
-- Imports: ItemGroup (categories), Item (products), Customer (customers), Vendor (suppliers)
-- Idempotent (ON CONFLICT DO UPDATE). Safe to re-run.
--
-- Usage:
--   psql "$DATABASE_URL" \
--     -v tenant=acme \
--     -v nw_schema=northwind \
--     -v owner=admin \
--     -v customer_group='Corporate' \
--     -v vendor_group='Distributor' \
--     -v uom='PCS' \
--     -v income_account='4100' \
--     -v expense_account='5100' \
--     -v currency='IDR' \
--     -f northwind_to_frogframe_masters.sql
-- =============================================================================
\set ON_ERROR_STOP on
\if :{?tenant}
\else
  \set tenant globex
\endif
\if :{?nw_schema}
  \set nw_schema :nw_schema
\else
  \set nw_schema northwind
\endif
\if :{?owner}
\else
  \set owner admin_globex
\endif
\if :{?customer_group}
\else
  \set customer_group 'Corporate'
\endif
\if :{?vendor_group}
\else
  \set vendor_group 'Distributor'
\endif
\if :{?uom}
\else
  \set uom 'PCS'
\endif
\if :{?income_account}
\else
  \set income_account '4100'
\endif
\if :{?expense_account}
\else
  \set expense_account '5100'
\endif
\if :{?currency}
\else
  \set currency 'IDR'
\endif

BEGIN;

-- 1. ItemGroup (from Northwind categories)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'ItemGroup',
  c.category_name,
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'group_name', c.category_name,
    'is_group', false,
    'income_account', :'income_account',
    'expense_account', :'expense_account'
  )
FROM :nw_schema.categories c
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

-- 2. Item (from Northwind products)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'Item',
  'NW-ITEM-' || LPAD(p.product_id::text, 4, '0'),
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'item_code', 'NW-ITEM-' || LPAD(p.product_id::text, 4, '0'),
    'item_name', p.product_name,
    'item_type', 'Goods',
    'item_group', COALESCE(c.category_name, 'Products'),
    'uom', :'uom',
    'is_active', true,
    'description', COALESCE(p.quantity_per_unit, ''),
    'is_sales_item', true,
    'is_purchase_item', true,
    'is_stock_item', false,
    'reorder_level', COALESCE(p.reorder_level, 0),
    'income_account', :'income_account',
    'expense_account', :'expense_account'
  )
FROM :nw_schema.products p
LEFT JOIN :nw_schema.categories c ON c.category_id = p.category_id
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

-- 3. Customer (from Northwind customers)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'Customer',
  'NW-CUST-' || UPPER(TRIM(cu.customer_id)),
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'customer_name', cu.company_name,
    'customer_type', 'Company',
    'customer_group', :'customer_group',
    'is_active', true,
    'phone', COALESCE(cu.phone, ''),
    'default_currency', :'currency',
    'is_pkp', false
  )
FROM :nw_schema.customers cu
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

-- 4. Vendor (from Northwind suppliers)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'Vendor',
  'NW-SUPP-' || LPAD(s.supplier_id::text, 4, '0'),
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'vendor_name', s.company_name,
    'vendor_type', 'Company',
    'vendor_group', :'vendor_group',
    'is_active', true,
    'on_hold', false,
    'phone', COALESCE(s.phone, ''),
    'default_currency', :'currency',
    'is_pkp', false
  )
FROM :nw_schema.suppliers s
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

COMMIT;
