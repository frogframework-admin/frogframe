-- =============================================================================
-- Export Northwind Orders -> JSON array for FrogFrame REST API Accounting Importer
-- Shifts historical Northwind dates (1996-1998) into the target open fiscal year
-- (default: 2026) so FrogFrame AccountingPeriod validation passes cleanly.
--
-- Usage:
--   psql "$DATABASE_URL" -At \
--     -v nw_schema=northwind \
--     -v target_year=2026 \
--     -v max_orders=50 \
--     -f northwind_export_transactions.sql > northwind_orders.json
-- =============================================================================
\if :{?nw_schema}
\else
  \set nw_schema northwind
\endif
\if :{?target_year}
\else
  \set target_year 2026
\endif
\if :{?max_orders}
\else
  \set max_orders 50
\endif

WITH date_bounds AS (
  SELECT MIN(order_date) AS min_dt, MAX(order_date) AS max_dt
  FROM :nw_schema.orders
  WHERE order_date IS NOT NULL
),
sampled_orders AS (
  SELECT
    o.order_id,
    'NW-CUST-' || UPPER(TRIM(o.customer_id)) AS customer_code,
    c.company_name AS customer_name,
    -- Map original order_date linearly into Jan 5 .. Nov 30 of target_year (fits open fiscal year)
    (make_date(:target_year, 1, 5) +
      FLOOR(
        EXTRACT(EPOCH FROM (o.order_date::timestamp - b.min_dt::timestamp)) /
        NULLIF(EXTRACT(EPOCH FROM (b.max_dt::timestamp - b.min_dt::timestamp)), 0) * 320
      )::int
    ) AS posting_date,
    o.ship_country,
    CASE (o.order_id % 4)
      WHEN 0 THEN 'Direct'
      WHEN 1 THEN 'Online / E-Commerce'
      WHEN 2 THEN 'Marketplace'
      ELSE 'Partner / Distributor'
    END AS sales_channel
  FROM :nw_schema.orders o
  JOIN :nw_schema.customers c ON c.customer_id = o.customer_id
  CROSS JOIN date_bounds b
  WHERE o.order_date IS NOT NULL
  ORDER BY o.order_id
  LIMIT :max_orders
),
order_items AS (
  SELECT
    od.order_id,
    jsonb_agg(
      jsonb_build_object(
        'item', 'NW-ITEM-' || LPAD(od.product_id::text, 4, '0'),
        'item_name', p.product_name,
        'qty', od.quantity,
        'rate', ROUND(od.unit_price::numeric, 2),
        'discount_percent', ROUND((COALESCE(od.discount, 0) * 100)::numeric, 2)
      )
      ORDER BY od.product_id
    ) AS items
  FROM :nw_schema.order_details od
  JOIN :nw_schema.products p ON p.product_id = od.product_id
  WHERE od.order_id IN (SELECT order_id FROM sampled_orders)
  GROUP BY od.order_id
)
SELECT COALESCE(
  jsonb_pretty(
    jsonb_agg(
      jsonb_build_object(
        'order_id', s.order_id,
        'customer', s.customer_code,
        'customer_name', s.customer_name,
        'posting_date', to_char(s.posting_date, 'YYYY-MM-DD'),
        'due_date', to_char(s.posting_date + INTERVAL '30 days', 'YYYY-MM-DD'),
        'sales_channel', s.sales_channel,
        'items', i.items
      )
      ORDER BY s.posting_date, s.order_id
    )
  ),
  '[]'
)
FROM sampled_orders s
JOIN order_items i ON i.order_id = s.order_id;
