# Case Management

Case management handles complaints, questions and requests from **customers** and from **employees**, from the moment they come in until they are closed: who works on them, by when (SLA), how they were resolved, and who approved a refund or compensation.

The module is in the CRM application, menu **Case Management** (`Cases` and `Case Setup` groups).

## DocTypes

| DocType | Purpose |
|---|---|
| `Case` | One complaint or request (`CASE-YYYY-######`). Requester, classification, assignment, SLA, resolution, closure and an internal activity log. Workflow `CaseLifecycle`. |
| `CaseType` | Kind of case (for example *Customer complaint*, *Information request*, *Employee complaint*): who may raise it (customer, employee or both), default priority, team and SLA policy, and whether every resolution needs supervisor approval. |
| `CaseCategory` | Finer classification within a case type (for example *Damaged product*, *Billing error*), with an optional default team and a parent category. |
| `CaseTeam` | The team that works cases: supervisor and members (*Agent* or *Lead*). Only active members and the supervisor can be assigned a case of the team. |
| `CaseSLAPolicy` | Target hours per priority for the first response and for the resolution. |
| `CaseSettings` | Default team and SLA policy, the compensation amount above which approval is needed, and whether SLA breaches are notified. |
| `CaseUpdate` | Child table: the internal log of a case (internal note, customer contact, escalation, resolution, customer feedback), with author and attachment. |
| `CaseTeamMember`, `CaseSLATarget` | Child tables of `CaseTeam` and `CaseSLAPolicy`. |

## Roles

| Role | Can do |
|---|---|
| `Case-Agent` | Creates and works cases: accept, wait for requester, escalate, resolve or propose a resolution, close, reopen. Edits priority, team and assignment. |
| `Case-Supervisor` | Everything an agent can, plus: resolve or propose a resolution for an escalated case, return it to the agent, **approve or reject a proposed resolution**, cancel any open case. |
| `Case-Admin` | Setup: case types, categories, teams, SLA policies and Case Settings, and full access to cases. Workflow actions need `Case-Agent` or `Case-Supervisor` as well (the *Customer Service* group grants all three). |
| `Employee` | Raises cases for **themselves** and sees only their own cases. Sees the status, priority, assignee and resolution, but **not** the internal log (`updates`, permission level 2). Adds details in *Additional information from requester*; on their own case can cancel it while new, mark *Requester replied*, and close or reopen it after it is resolved. |
| `CRM-Sales`, `Finance-Receivable` | Read cases (sales follow-up, billing complaints), including the internal log. |

The role group **Customer Service** grants all three `Case-*` roles.

Segregation of duties: a supervisor cannot approve the resolution of a case assigned to themselves (`assigned_to != user.employee`).

## Workflow `CaseLifecycle`

```
New ──Accept──▶ In Progress ──Resolve──▶ Resolved ──Close──▶ Closed
 │                 │  ▲   │                  │
 │      Wait for   │  │   └─Propose resolution─▶ Pending Approval ──Approve──▶ Resolved
 │      requester  ▼  │ Requester replied           └──Reject──▶ In Progress
 │         Awaiting Requester                  Resolved ──Reopen──▶ In Progress
 │                 │
 │   In Progress / Awaiting Requester ──Escalate──▶ Escalated ──Return to agent / Resolve──▶
 └──Cancel──▶ Cancelled   (supervisors can cancel any open case)
```

| From | Action | To | Who | Condition |
|---|---|---|---|---|
| New | Accept | In Progress | Agent, Supervisor | Team chosen. Without an assignee, the case goes to the team member who accepts it. |
| New | Cancel | Cancelled | Agent, Supervisor, the requesting employee | Comment required |
| In Progress | Wait for requester | Awaiting Requester | Agent, Supervisor | Comment required (the question for the requester) |
| Awaiting Requester | Requester replied | In Progress | Agent, Supervisor, the requesting employee | |
| In Progress, Awaiting Requester | Escalate | Escalated | Agent, Supervisor | Comment required |
| Escalated | Return to agent | In Progress | Supervisor | Case has an assignee; comment required |
| In Progress (Agent, Supervisor), Escalated (Supervisor) | Resolve | Resolved | see column *From* | No approval needed; resolution type and summary filled in |
| In Progress (Agent, Supervisor), Escalated (Supervisor) | Propose resolution | Pending Approval | see column *From* | Approval needed; resolution type and summary filled in |
| Pending Approval | Approve resolution | Resolved | Supervisor | Not the assignee |
| Pending Approval | Reject resolution | In Progress | Supervisor | Comment required |
| Resolved | Close | Closed (submitted) | Agent, Supervisor, the requesting employee | |
| Resolved | Reopen | In Progress | Agent, Supervisor, the requesting employee | Comment required |
| any open state | Cancel | Cancelled | Supervisor | Comment required |

## What the system does (`CaseHook`)

On save:
- **Requester**: the requester type must fit the case type. For an employee case the customer fields are cleared, and the contact name, email and phone come from the employee. For a customer case they come from the contact person, then from the customer. A customer case needs a way to reach the customer (contact, email, phone or customer).
- **Defaults**: priority from the case type; team from the category, then the case type, then Case Settings; SLA policy from the case type, then Case Settings; *Opened at* is the time of the first save.
- **Checks**: an inactive case type cannot be used for a new case; the category must belong to the case type; the assignee must be an active member (or the supervisor) of the team; an employee without a case role can only raise a case for themselves.
- **SLA due dates**: *First response due* and *Resolution due* = *Opened at* + the target hours of the policy for the priority, in **calendar hours**. They are recalculated when the priority, SLA policy or case type changes. A priority that the policy does not list has no due dates.
- **First response**: set when the case is accepted, or from the earliest *Customer contact* update.
- **Approval**: *Requires approval* is set when the case type requires it, the resolution is a *Refund*, *Credit note* or *Compensation*, or the compensation amount is above the threshold in Case Settings (threshold 0: any amount above 0). Compensation needs a resolution of Refund, Credit note, Compensation or Replacement.
- **Breach flags**: *Response breached* / *Resolution breached* are set when a target was met late, or is still open and past its due time.

On workflow actions: accepting records the first response; escalating sets *Escalated*, raises the escalation level and defaults *Escalated to* to the team supervisor; resolving records *Resolved at* (and *Approved by* when it came from Pending Approval); reopening increments the reopen count and clears the resolution time and approver; closing or cancelling records *Closed at*.

Notifications (`TicketNotifier`): the assignee, otherwise the team, hears of a new case, an answer and a reopened case; the supervisor of an escalation and of a resolution to approve; the requesting employee when the case is taken up, needs an answer or is resolved. Employees make and follow their cases in the ESS app too ([ess-mobile-api.md](ess-mobile-api.md), section 25). The comment given with *Wait for requester* is shown to the employee there.

`CaseTeamHook` fills member names from the employee records, refuses duplicate members and a supervisor who has left.

## SLA job

`Erp.CaseSla` runs **hourly**. For every open case it sets the breach flags whose due time has passed, and notifies the assignee and the team supervisor in the inbox, once per case and target. Turn the notifications off with **Case Settings › Notify on SLA breach**. A case that is being edited at the same moment is skipped and picked up on the next run.

## Setting up

1. **Case SLA Policy**: one row per priority with first-response and resolution hours.
2. **Case Team**: supervisor and members. Give members the `Case-Agent` role and the supervisor `Case-Supervisor` (or the *Customer Service* group).
3. **Case Type** and **Case Category**: defaults for team, priority and SLA.
4. **Case Settings**: default team and SLA policy, approval threshold, breach notifications.

Demo data: `deploy/sql/seed-phase-11.sql` (two SLA policies, two teams, three case types, five categories, settings and three cases: *New*, *Pending Approval* and *Resolved*). Demo users: `marketing01` is a Case-Agent in *Customer Care*, `marketing02` is its Case-Supervisor and Case-Admin.

## API

`Case` is available through the REST API (`/api/data/Case`: list, read, create, update, and workflow actions), see [API integrations](api-integrations.md) and [OpenAPI](openapi.md).
