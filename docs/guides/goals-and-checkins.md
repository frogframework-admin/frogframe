# Goals (OKR) and 1:1 Check-ins

This feature complements Appraisals. OKR goals run continuously throughout the period (quarter or semester), whereas Appraisals evaluate performance at the end of the review cycle. 1:1 check-ins are recurring meetings between employees and their managers to discuss goals, development, and action items.

## Goals (OKR) — `OkrObjective`

| Section | Content |
|---|---|
| Identity | Employee, manager (`reports_to`, populated automatically from employee record), period (`2026-Q1` / `2026-H1` / `2026-FY`) |
| Level | Company, Department, Individual |
| Alignment | `parent_objective` must belong to the same period and cannot point to itself |
| Key Results (`KeyResult`) | Description, target direction (Increase, Decrease, Milestone), initial value, target, current value, weight, confidence (On track / At risk / Off track) |
| Progress | Calculated automatically per key result, then weighted into an overall goal progress average |
| Status | Draft → Active → Achieved / Missed / Cancelled |

**Key Result Progress Formula**

- **Increase**: `(current − start) ÷ (target − start) × 100`
- **Decrease**: `(start − current) ÷ (start − target) × 100`
- **Milestone**: 100 when completed, 0 when not completed
- Results are clamped between 0 and 100. Values below start are treated as 0; values beyond target are capped at 100.

**Rules**

- Key result weights must sum to 100 before a goal can transition to Active, Achieved, or Missed. During Draft, the sum may be under 100.
- Goals that are Achieved, Missed, or Cancelled are locked. Only HR-Talent can modify locked goals.
- An employee and their manager (via `reports_to`) can create and edit goals. Other peers cannot edit them.
- **Goals are readable by all employees by default**, allowing staff to align their individual goals with manager, department, or company goals. If an organization prefers private individual goals, remove the `Employee` / `read` / `all` permission rule from `OkrObjective.doctype.json`. Consequently, staff will only be able to align with goals they have permission to view.
- **Company**-level goals can only be created or assigned by HR-Talent.
- Alignment cycles (e.g., A → B → A) are strictly rejected.

## 1:1 Check-in — `OneOnOne`

| Section | Editable By |
|---|---|
| Meeting time, status (Scheduled, Completed, Cancelled) | Employee and manager |
| Agenda (shared) | Employee and manager |
| Employee notes (`employee_notes`) | Employee only |
| Manager notes (`manager_notes`) | Manager only |
| Discussed objectives (`OneOnOneObjective`) | Employee and manager. Goal progress snapshot is copied when saving. |
| Action items (`OneOnOneAction`) | Employee and manager. Default assignee is the employee. |

**Rules**

- The manager is set from the employee's `reports_to` at check-in creation time and remains fixed. If reporting lines change later, historical check-ins remain associated with the manager at the time.
- Completed or Cancelled check-ins are locked. HR-Talent may still correct locked records.
- When status changes to Completed, `completed_at` timestamp is recorded automatically.

## Report — "Goal & 1:1 Coverage" (`erp-goal-checkin`)

Per employee: count of active goals, average goal progress, date of the last Completed 1:1, count of open action items, and count of overdue action items. Period filter applies to goals. HR-Talent, HR-Admin, and system administrators can view all employees. Other users only see themselves and their direct reports.

## Navigation Menus

Under Talent Management: **Goals (OKR)** and **1:1 Check-in**.

## Reminders and Dashboards

**Daily Reminder Job** (`Erp.OneOnOneReminders`, runs daily). Notifications are delivered to user inboxes and sent once per item per day:

- Employee and manager are notified one day before and on the day of a scheduled 1:1.
- Action item assignees are notified on the due date and daily thereafter while the item remains open and overdue.
- Every Monday, managers receive a digest of direct reports who need a 1:1 scheduled (see criteria below). Only check-ins with the current manager are counted.

**"1:1s to Schedule" Widget** on the home page within the manager's team panel. A direct report is listed when:

- they have never had a Completed 1:1, or their last 1:1 occurred more than 30 days ago, **and**
- there is no 1:1 scheduled within the next 14 days.

The widget sorts employees by longest elapsed time since their last 1:1, showing overdue action items and active goal counts. The 30-day and 14-day thresholds are defined in `CheckInRules` (`src/Apps.Erp/Home/CheckInDueService.cs`).

## Current Version Limitations

- ESS (mobile app) endpoints for goals and 1:1 check-ins are not yet available.
- OKR goals are not yet automatically incorporated into formal Appraisal review cycles. Appraisal goals (`AppraisalGoal`) remain standalone.
- Indonesian translations for this feature are currently limited to widget labels in `framework.id.translations.json`.
