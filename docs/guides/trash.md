# Trash (Soft Delete)

Deleting a document no longer erases it. It moves to the **Trash**, where it can be restored or deleted permanently.

## What happens on delete

Only draft documents can be deleted (unchanged). When a user deletes one from the form, from the list (bulk delete) or through `DELETE /api/data/{doctype}/{name}`:

- The row in `frogframe_documents` gets `deleted_at` and `deleted_by`, and its version goes up by one.
- The audit trail records **Moved to Trash**; the `document.deleted` outbox event is sent (webhooks, notifications).
- The document disappears from lists, search, reports, reporting views (SQL dashboards), link checks and ledger posting.
- Open assignments on it are cancelled with the note *Document moved to Trash*. Shares, followers and bookmarks are kept.
- The name stays taken. Creating a new document with the same name is refused with a message that points to the Trash.

## Trash page

`/trash` (sidebar **Trash**) lists the documents the user is allowed to delete, newest first, with search (name, DocType, user) and a DocType filter.

- **Restore** brings the document back as it was. Assignments cancelled by the deletion are reopened. The restore is refused when a Link field (also in child tables) points to a document that no longer exists or is itself in the Trash: restore that document first.
- **Delete Permanently** erases the row. The audit entry **Permanently Deleted** remains, and the `document.purged` event removes shares, followers and bookmarks.

The list scans the most recent 1,000 Trash entries per request; use the search or the DocType filter to reach older ones.

## Retention

The daily job `Framework.TrashPurge` permanently deletes documents that have been in the Trash longer than `Trash:RetentionDays` (default **30**). Set it to `0` to keep documents until someone deletes them by hand.

```json
{ "Trash": { "RetentionDays": 30 } }
```

## API

| Method | Path | Scope | Notes |
|---|---|---|---|
| `GET` | `/api/trash?doctype=&search=&skip=&take=` | `doc:{doctype}:list` (`doc:*:list` without DocType) | Items with `name`, `doctype`, `owner`, `version`, `deleted_at`, `deleted_by` |
| `POST` | `/api/trash/{doctype}/{name}/restore` | `doc:{doctype}:delete` | `If-Match: "<version>"`; returns the restored document |
| `DELETE` | `/api/trash/{doctype}/{name}` | `doc:{doctype}:delete` | `If-Match: "<version>"`; permanent |

## Events

| Event | When |
|---|---|
| `document.deleted` | Moved to the Trash (still restorable) |
| `document.restored` | Restored from the Trash |
| `document.purged` | Deleted permanently (by a user or by the retention job) |

Event handlers that clean up data belonging to a document should listen to `document.purged`, not `document.deleted`.

## Custom SQL

Code that reads `frogframe_documents` directly must add `deleted_at IS NULL` (the framework stores, reporting views and the ledger already do).
