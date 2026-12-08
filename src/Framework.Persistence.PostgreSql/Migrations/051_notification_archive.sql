-- Inbox: archived notifications leave the Inbox (archived_at set, kept for the Archive folder), and each notification
-- carries a category (document, assignment, mention, share, following, alert, system, or an application's own key).
-- Rows written before this migration have no category; the framework infers it (NotificationCategories.Of).
ALTER TABLE frogframe_notifications ADD COLUMN IF NOT EXISTS archived_at timestamptz;
ALTER TABLE frogframe_notifications ADD COLUMN IF NOT EXISTS category text;
