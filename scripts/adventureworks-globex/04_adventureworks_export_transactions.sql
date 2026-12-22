-- =============================================================================
-- Export AdventureWorks Sales & Purchasing Transactions -> JSON for FrogFrame REST API
-- Shifts historical dates (2011-2014) into the target open fiscal year (default: 2026)
-- Output: {"sales_orders": [...], "purchase_orders": [...]}
--
-- Usage:
--   psql "$DATABASE_URL" -At \
--     -v target_year=2026 \
--     -v max_sales=40 \
--     -v max_purchases=25 \
--     -f adventureworks_export_transactions.sql > adventureworks_transactions.json
-- =============================================================================
\if :{?tenant}
\else
  \set tenant globex
\endif
\if :{?target_year}
\else
  \set target_year 2026
\endif
\if :{?max_sales}
\else
  \set max_sales 40
\endif
\if :{?max_purchases}
\else
  \set max_purchases 25
\endif

WITH sales_bounds AS (
  SELECT MIN(orderdate) AS min_dt, MAX(orderdate) AS max_dt
  FROM sales.salesorderheader
  WHERE orderdate IS NOT NULL
),
sampled_sales AS (
  SELECT
    h.salesorderid,
    'AW-CUST-' || LPAD(h.customerid::text, 6, '0') AS customer_code,
    (make_date(:target_year, 1, 5) +
      FLOOR(
        EXTRACT(EPOCH FROM (h.orderdate::timestamp - b.min_dt::timestamp)) /
        NULLIF(EXTRACT(EPOCH FROM (b.max_dt::timestamp - b.min_dt::timestamp)), 0) * 320
      )::int
    ) AS posting_date,
    CASE WHEN h.onlineorderflag THEN 'Online / E-Commerce' ELSE 'Direct' END AS sales_channel,
    CASE WHEN h.salespersonid IS NOT NULL THEN 'AW-EMP-' || LPAD(h.salespersonid::text, 5, '0') ELSE NULL END AS sales_rep
  FROM sales.salesorderheader h
  CROSS JOIN sales_bounds b
  WHERE h.orderdate IS NOT NULL
    AND EXISTS (
      SELECT 1 FROM frogframe_documents d
      WHERE d.tenant_id = :'tenant' AND d.doctype = 'Customer' AND d.name = 'AW-CUST-' || LPAD(h.customerid::text, 6, '0')
    )
  ORDER BY h.salesorderid
  LIMIT :max_sales
),
sales_items AS (
  SELECT
    d.salesorderid,
    jsonb_agg(
      jsonb_build_object(
        'item', 'AW-ITEM-' || LPAD(d.productid::text, 5, '0'),
        'item_name', p.name,
        'qty', d.orderqty,
        'rate', ROUND(d.unitprice::numeric, 2),
        'discount_percent', ROUND((COALESCE(d.unitpricediscount, 0) * 100)::numeric, 2)
      )
      ORDER BY d.salesorderdetailid
    ) AS items
  FROM sales.salesorderdetail d
  JOIN production.product p ON p.productid = d.productid
  WHERE d.salesorderid IN (SELECT salesorderid FROM sampled_sales)
  GROUP BY d.salesorderid
),
sales_json AS (
  SELECT COALESCE(
    jsonb_agg(
      jsonb_build_object(
        'order_id', s.salesorderid,
        'customer', s.customer_code,
        'posting_date', to_char(s.posting_date, 'YYYY-MM-DD'),
        'due_date', to_char(s.posting_date + INTERVAL '30 days', 'YYYY-MM-DD'),
        'sales_channel', s.sales_channel,
        'sales_rep', s.sales_rep,
        'items', i.items
      )
      ORDER BY s.posting_date, s.salesorderid
    ),
    '[]'::jsonb
  ) AS data
  FROM sampled_sales s
  JOIN sales_items i ON i.salesorderid = s.salesorderid
),
purch_bounds AS (
  SELECT MIN(orderdate) AS min_dt, MAX(orderdate) AS max_dt
  FROM purchasing.purchaseorderheader
  WHERE orderdate IS NOT NULL
),
sampled_purch AS (
  SELECT
    h.purchaseorderid,
    'AW-SUPP-' || LPAD(h.vendorid::text, 5, '0') AS vendor_code,
    (make_date(:target_year, 1, 5) +
      FLOOR(
        EXTRACT(EPOCH FROM (h.orderdate::timestamp - b.min_dt::timestamp)) /
        NULLIF(EXTRACT(EPOCH FROM (b.max_dt::timestamp - b.min_dt::timestamp)), 0) * 320
      )::int
    ) AS posting_date
  FROM purchasing.purchaseorderheader h
  CROSS JOIN purch_bounds b
  WHERE h.orderdate IS NOT NULL
  ORDER BY h.purchaseorderid
  LIMIT :max_purchases
),
purch_items AS (
  SELECT
    d.purchaseorderid,
    jsonb_agg(
      jsonb_build_object(
        'item', 'AW-ITEM-' || LPAD(d.productid::text, 5, '0'),
        'item_name', p.name,
        'qty', d.orderqty,
        'rate', ROUND(d.unitprice::numeric, 2)
      )
      ORDER BY d.purchaseorderdetailid
    ) AS items
  FROM purchasing.purchaseorderdetail d
  JOIN production.product p ON p.productid = d.productid
  WHERE d.purchaseorderid IN (SELECT purchaseorderid FROM sampled_purch)
  GROUP BY d.purchaseorderid
),
purch_json AS (
  SELECT COALESCE(
    jsonb_agg(
      jsonb_build_object(
        'po_id', sp.purchaseorderid,
        'vendor', sp.vendor_code,
        'posting_date', to_char(sp.posting_date, 'YYYY-MM-DD'),
        'due_date', to_char(sp.posting_date + INTERVAL '30 days', 'YYYY-MM-DD'),
        'items', pi.items
      )
      ORDER BY sp.posting_date, sp.purchaseorderid
    ),
    '[]'::jsonb
  ) AS data
  FROM sampled_purch sp
  JOIN purch_items pi ON pi.purchaseorderid = sp.purchaseorderid
)
SELECT jsonb_pretty(
  jsonb_build_object(
    'sales_orders', (SELECT data FROM sales_json),
    'purchase_orders', (SELECT data FROM purch_json)
  )
);
