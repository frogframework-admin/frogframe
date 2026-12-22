-- =============================================================================
-- AdventureWorks (PostgreSQL) -> FrogFrame Master Data Importer
-- Imports: ItemGroup, Item, Customer, Vendor, Employee
-- Expects AdventureWorks schemas: production, sales, purchasing, person, humanresources
-- Idempotent (ON CONFLICT DO UPDATE). Safe to re-run.
--
-- Usage:
--   psql "$DATABASE_URL" \
--     -v tenant=acme \
--     -v owner=admin \
--     -v company='PT Acme Nusantara' \
--     -v customer_group='Corporate' \
--     -v vendor_group='Distributor' \
--     -v uom='PCS' \
--     -v job_profile='Staff' \
--     -v income_account='4100' \
--     -v expense_account='5100' \
--     -v currency='IDR' \
--     -f adventureworks_to_frogframe_masters.sql
-- =============================================================================
\set ON_ERROR_STOP on
\if :{?tenant}
\else
  \set tenant globex
\endif
\if :{?owner}
\else
  \set owner admin_globex
\endif
\if :{?company}
\else
  \set company 'GLOBEX'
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
\if :{?job_profile}
\else
  \set job_profile 'Staff'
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

-- 1. ItemGroup (from production.productcategory + production.productsubcategory)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'ItemGroup',
  c.name,
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'group_name', c.name,
    'is_group', true,
    'income_account', :'income_account',
    'expense_account', :'expense_account'
  )
FROM production.productcategory c
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'ItemGroup',
  sc.name,
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'group_name', sc.name,
    'parent_item_group', c.name,
    'is_group', false,
    'income_account', :'income_account',
    'expense_account', :'expense_account'
  )
FROM production.productsubcategory sc
JOIN production.productcategory c ON c.productcategoryid = sc.productcategoryid
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

-- 2. Item (from production.product)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'Item',
  'AW-ITEM-' || LPAD(p.productid::text, 5, '0'),
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'item_code', 'AW-ITEM-' || LPAD(p.productid::text, 5, '0'),
    'item_name', p.name,
    'item_type', 'Goods',
    'item_group', COALESCE(sc.name, 'Components'),
    'uom', :'uom',
    'is_active', true,
    'description', COALESCE(p.productnumber, ''),
    'is_sales_item', (p.finishedgoodsflag = true),
    'is_purchase_item', true,
    'is_stock_item', false,
    'reorder_level', COALESCE(p.reorderpoint, 0),
    'income_account', :'income_account',
    'expense_account', :'expense_account'
  )
FROM production.product p
LEFT JOIN production.productsubcategory sc ON sc.productsubcategoryid = p.productsubcategoryid
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

-- 3. Customer (from sales.customer + sales.store / person.person)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'Customer',
  'AW-CUST-' || LPAD(c.customerid::text, 6, '0'),
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'customer_name', COALESCE(s.name, NULLIF(TRIM(COALESCE(p.firstname, '') || ' ' || COALESCE(p.lastname, '')), ''), 'Customer ' || c.customerid),
    'customer_type', CASE WHEN s.name IS NOT NULL THEN 'Company' ELSE 'Individual' END,
    'customer_group', :'customer_group',
    'is_active', true,
    'default_currency', :'currency',
    'is_pkp', false
  )
FROM sales.customer c
LEFT JOIN sales.store s ON s.businessentityid = c.storeid
LEFT JOIN person.person p ON p.businessentityid = c.personid
LIMIT 500
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

-- 4. Vendor (from purchasing.vendor)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'Vendor',
  'AW-SUPP-' || LPAD(v.businessentityid::text, 5, '0'),
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'vendor_name', v.name,
    'vendor_type', 'Company',
    'vendor_group', :'vendor_group',
    'is_active', true,
    'on_hold', false,
    'default_currency', :'currency',
    'is_pkp', false
  )
FROM purchasing.vendor v
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

-- 5. Employee (from humanresources.employee + person.person)
INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
SELECT
  :'tenant',
  'Employee',
  'AW-EMP-' || LPAD(e.businessentityid::text, 5, '0'),
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  jsonb_build_object(
    'employee_number', 'AW-EMP-' || LPAD(e.businessentityid::text, 5, '0'),
    'full_name', TRIM(COALESCE(p.firstname, '') || ' ' || COALESCE(p.lastname, '')),
    'gender', CASE WHEN UPPER(e.gender) = 'F' THEN 'Female' ELSE 'Male' END,
    'date_of_birth', to_char(e.birthdate, 'YYYY-MM-DD'),
    'company', :'company',
    'job_profile', :'job_profile',
    'employment_type', 'Permanent (PKWTT)',
    'hire_date', to_char(e.hiredate, 'YYYY-MM-DD'),
    'status', CASE WHEN e.currentflag = true THEN 'Active' ELSE 'Left' END
  )
FROM humanresources.employee e
JOIN person.person p ON p.businessentityid = e.businessentityid
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

COMMIT;
