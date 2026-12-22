-- =============================================================================
-- Step 02: AdventureWorks Additional Prerequisites for Globex (JobProfile)
-- Idempotent (ON CONFLICT DO UPDATE). Safe to re-run.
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

BEGIN;

INSERT INTO frogframe_documents
  (tenant_id, doctype, name, owner, docstatus, created, modified, modified_by, version, schema_version, data)
VALUES (
  :'tenant',
  'JobProfile',
  'Staff',
  :'owner',
  0,
  NOW(), NOW(), :'owner', 1, 1,
  '{"job_code": "Staff", "is_active": true, "job_level": "Staff", "job_title": "Staff", "job_family": "General Operations", "is_manager_job": false}'::jsonb
)
ON CONFLICT (tenant_id, doctype, name) DO UPDATE
SET data = EXCLUDED.data, modified = NOW(), modified_by = EXCLUDED.modified_by;

COMMIT;
