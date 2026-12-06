-- Track whether the user must change their password before accessing the application
-- (e.g. created with or reset to the default password).
ALTER TABLE frogframe_users
    ADD COLUMN IF NOT EXISTS must_change_password boolean NOT NULL DEFAULT false;
