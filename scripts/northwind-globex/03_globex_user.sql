-- =============================================================================
-- Step 03: Globex Administrator User (for REST API Accounting Import)
-- Username: admin_globex
-- Password: Globex!2026
-- Idempotent (ON CONFLICT DO UPDATE). Safe to re-run on a fresh database.
-- =============================================================================
\set ON_ERROR_STOP on
\if :{?tenant}
\else
  \set tenant globex
\endif

BEGIN;

INSERT INTO frogframe_users (
  id, user_name, normalized_user_name, email, normalized_email,
  full_name, tenant_id, roles, is_active,
  password_hash, security_stamp, concurrency_stamp,
  lockout_enabled, access_failed_count, created_at,
  two_factor_enabled, recovery_codes, must_change_password
)
VALUES (
  'globex-admin-0001',
  'admin_globex',
  'ADMIN_GLOBEX',
  'admin@globex.co.id',
  'ADMIN@GLOBEX.CO.ID',
  'Globex Administrator',
  :'tenant',
  ARRAY['Administrator', 'System Manager'],
  true,
  'AQAAAAIAAYagAAAAELGwz0ruvRk00SO1IM/9D7cRyXEeTVOTAPsKFUaMmHkbOpPyFifdDaODM6oE57v49w==',
  'GLOBEX-SEC-STAMP-0001',
  'GLOBEX-CONC-STAMP-0001',
  true,
  0,
  NOW(),
  false,
  ARRAY[]::text[],
  false
)
ON CONFLICT (normalized_user_name) DO UPDATE
SET tenant_id = EXCLUDED.tenant_id,
    roles = EXCLUDED.roles,
    is_active = true,
    password_hash = EXCLUDED.password_hash;

COMMIT;
