# Inbox

`/inbox` is laid out like a mail client, in three panes:

| Pane | Content |
| --- | --- |
| Folders (left) | **Action required**: documents waiting for the user's workflow decision (the same queue as the home page). **Notifications**: changes to documents that involve the user, without mentions. **Archive**: notifications the user put away. Below them, links to the pages that stay separate: **Tasks** (`/tasks`, open tasks counted) and **Mentions** (`/mentions`, unread mentions counted). |
| List (middle) | Search, the *Unread* filter and *Mark all as read* (notifications only), category chips, and check boxes to select several notifications (mark read or unread, archive or move back). Approvals are grouped by module; notifications by day (today, yesterday, this week, older). |
| Reading pane (right) | The selected document: type, number, party, status, amount, summary, the list-view fields (`inListView`, at most 6), the workflow steps and who it waits on, the last 3 comments, and the workflow actions the user may take, with *Open document*. |

Behaviour:

- Opening a notification marks it as read. A notification without a document shows its text only (no link).
- Actions run through `DocumentService.RunActionAsync` on the version shown, with the same permission, condition and
  version checks as the form. An action that requires a comment asks for the reason first. After a decision the next item
  of *Action required* opens, as in a mail client.
- The page updates from the live notification feed; it no longer polls every 5 seconds.
- `/inbox?folder=approvals`, `/inbox?folder=notifications`, `/inbox?folder=archive` and `/inbox?folder=delegated` open a folder directly. Without it, the page opens
  *Action required*, or *Notifications* when nothing waits for a decision and there are unread notifications.
- On narrow screens the folders become a strip and the list and reading pane take turns (with a *Back* button).

## Archive and unread

Archiving a notification removes it from *Notifications*, marks it read and keeps it in *Archive*, where it can be moved
back. *Mark as unread* puts it back in the unread count. Both need a store that keeps them
(`INotificationStore.SupportsArchive`): the in-memory and PostgreSQL stores do (migration `051_notification_archive.sql`
adds `archived_at` and `category`). For a custom store that does not, the Inbox hides the archive and *Mark as unread*.
The list shows the latest 200 notifications of the user, archived ones included.

## Categories

Each notification has a category: `document`, `assignment`, `share`, `following`, `alert` (notification rules), `system`
(background tasks, administration summary) or `mention` (only on `/mentions`), see `NotificationCategories`. Rows written
before the migration get one from `NotificationCategories.Of` (no document: `system`; otherwise `document`). The
category chips appear when the folder holds more than one category.

An application writes its own category by setting `Category` on the notification and registers its label and Lucide
icon at startup:

```csharp
InboxCategories.Register("leave", "Leave", "plane");
inbox.Add(new Notification(id, tenant, userId, subject, body, "Leave Application", name, now, Category: "leave"));
```

## Inbox settings

*Inbox settings* (gear at the bottom of the folders) opens in the reading pane. Settings are stored per user in
`IUserPreferenceStore` under `inbox:settings` (`InboxPreferences`).

**Out of office.** The user sets a period (at most 366 days), an optional message and an optional delegate (an active
user of the same tenant, not themselves). While the period is active:

- the user's Inbox shows a banner with *Change* and *Turn off*;
- the delegate gets a **Delegated to me** folder with the user's approval queue (documents already in the delegate's own
  queue are left out), grouped per colleague, and the reading pane says who the document waits for.

Delegation shares the *view* of the queue, by the delegator's consent. It does **not** grant workflow authority: the
delegate sees only the actions their own roles allow, and the document summary follows their own read permission.
Approval authority stays in the workflow and application configuration (the ERP's acting approvers, for example).
The delegate keeps an index of who delegated to them (`inbox:delegators`); every entry is checked against the
delegator's own settings, and the delegator must still be active.

**Notification categories.** Each category can be hidden. Hidden categories are left out of *All*, of the unread count
in the Inbox and of the sidebar badge; their notifications are kept and open from the category chip (shown with a
bell-off icon). The badge uses the settings cached on the server (refreshed every 5 minutes).

**Saved views.** The bookmark button next to the folder title saves the current folder, category, *Unread* filter and
search under a name (at most 10 views, names up to 40 characters; the same name replaces the earlier view). Saved views
are listed in the left pane; hover to delete, or delete them in the settings.

## Keyboard shortcuts

| Key | Action |
| --- | --- |
| `j` / `↓`, `k` / `↑` | Next, previous item (opens it) |
| `o` | Open the document |
| `e` | Archive, or move back to the Inbox (the checked notifications, otherwise the open one) |
| `u` | Mark read or unread |
| `x` | Check the open notification |
| `/` | Search |
| `Esc` | Close the shortcuts, clear the check boxes, or close the reading pane |
| `?` | Show the shortcuts |

Keys typed in a text field, or pressed with Ctrl, Alt or Cmd, are left alone (`frogframe.inbox` in `desk.js`).

The data comes from `Framework.Web.Inbox.InboxService` (registered by `AddFrogFramework`): `ApprovalsAsync`,
`Notifications`, `Archived`, `CountsAsync`, `MarkRead`, `MarkAllRead`, `SetRead`, `SetArchived` and `DetailAsync`. A document the user may not read shows the
reason in the reading pane instead of its content.
