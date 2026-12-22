# ErrandRuns Admin Dashboard API

All routes are versioned under `/api/v1/admin` and require a valid JWT. Administrative access is IAM permission-based; an ordinary `Customer`, `Runner`, or `Vendor` role grants no admin access. New permission claims are embedded at sign-in, so staff must sign out/in after a role change.

## IAM roles and permissions

At startup, the API ensures these Identity roles and their permission claims:

| Role | Access scope |
| --- | --- |
| `Admin` | Full dashboard permissions |
| `OperationsAdmin` | Dashboard, errand tracking/cancellation, runner/vendor review, disputes |
| `SupportAdmin` | Dashboard, user lookup, errand tracking, disputes |
| `ComplianceAdmin` | Dashboard, user lookup, runner/vendor review, disputes, security, audit |
| `SecurityAdmin` | Dashboard, staff role management, security, audit |
| `AnalystAdmin` | Dashboard, user lookup, errand tracking |

Staff role assignment deliberately cannot grant the full `Admin` role. An initial full administrator must be provisioned by an authorized database/operator procedure. All administrative mutations write an append-only event to `administration.AdminAuditEvents` with actor, action, resource, time, IP address, and a concise reason. Avoid putting credentials, ID documents, or full payment secrets in notes.

## Endpoints

| Method and path | Permission | Purpose |
| --- | --- | --- |
| `GET /overview` | `admin.dashboard.read` | User, runner, vendor, errand, dispute, daily activity, and 30-day confirmed-payment-volume KPIs |
| `GET /settings` | `admin.security.read` | Read-only runtime/environment and operational defaults; secrets are never returned |
| `GET /users?search=&role=&page=1&pageSize=20` | `admin.users.read` | Paginated user directory including contact/verification/MFA metadata and roles |
| `GET /errands?status=&page=1&pageSize=20` | `admin.errands.read` | Paginated operations queue |
| `GET /errands/{errandId}` | `admin.errands.read` | Errand, customer/runner, ordered stops/timestamps, items, and latest payment summary |
| `POST /errands/{errandId}/cancel` | `admin.errands.cancel` | Cancel an errand for a documented policy reason; releases a busy runner |
| `GET /runner-verifications?page=1&pageSize=20` | `admin.runners.review` | Existing runner KYC review queue |
| `POST /runner-verifications/{runnerId}/review` | `admin.runners.review` | Mark verification under review |
| `POST /runner-verifications/{runnerId}/approve` | `admin.runners.review` | Approve submitted runner verification |
| `POST /runner-verifications/{runnerId}/reject` | `admin.runners.review` | Reject with a reason |
| `GET /vendors/pending?page=1&pageSize=20` | `admin.vendors.review` | Vendors awaiting approval |
| `POST /vendors/{vendorId}/review` | `admin.vendors.review` | Approve or reject a vendor |
| `POST /errands/{errandId}/disputes` | `admin.disputes.manage` | Place an eligible nonterminal errand on hold and open a case |
| `GET /disputes?status=Open&page=1&pageSize=20` | `admin.disputes.manage` | Paginated dispute queue/history |
| `POST /disputes/{disputeId}/resolve` | `admin.disputes.manage` | Resolve by resuming the previous errand state or cancelling it |
| `GET /staff?page=1&pageSize=20` | `admin.staff.manage` | List staff and scoped roles/MFA indicators |
| `GET /staff/roles` | `admin.staff.manage` | List assignable roles and permission scopes |
| `PUT /staff/{userId}/roles` | `admin.staff.manage` | Replace scoped staff roles; `{"roles":[]}` removes all scoped staff roles |
| `POST /staff/{userId}/sessions/revoke` | `admin.security.read` | Revoke all active sessions for a staff account |
| `GET /security/overview` | `admin.security.read` | Staff MFA coverage and active session counts |
| `GET /audit?page=1&pageSize=50` | `admin.audit.read` | Paginated privileged-action history |

All list endpoints use `{ items, page, pageSize, totalCount, totalPages }`; page size is clamped to 100.

## Request examples

Cancel an errand without a confirmed payment:

```http
POST /api/v1/admin/errands/6b437238-0d08-4062-b839-7d3fe84d68e8/cancel
Authorization: Bearer <admin-token>
Content-Type: application/json
```

```json
{"reason":"Errand violates the prohibited-items policy."}
```

For an errand with a confirmed payment, first complete the refund in the payment provider. Then include the provider refund reference so the local payment state and audit entry can be reconciled:

```json
{
  "reason":"Policy violation; customer refunded through provider.",
  "paymentDisposition":"ManualRefundCompleted",
  "refundReference":"provider-refund-reference"
}
```

Approve or reject a vendor:

```json
{"decision":"approve","reason":"Business documents reviewed."}
```

Open and resolve a dispute:

```json
{"reason":"Support escalated a delivery-policy complaint."}
```

```json
{"outcome":"ResumeErrand","resolution":"Evidence reviewed; execution may continue."}
```

Cancellation resolution of a paid errand requires the same `paymentDisposition` and `refundReference` fields as errand cancellation. `ResumeErrand` restores the state that was active before the dispute hold.

Assign least-privilege staff access (user must already have an account):

```http
PUT /api/v1/admin/staff/{userId}/roles
```

```json
{"roles":["SupportAdmin"]}
```

## Important behavior and rollout

- New vendor registrations start inactive and unapproved. Customer marketplace discovery excludes them until an admin approves them. Existing vendor rows are marked approved by migration default to avoid hiding current stores.
- Runner approvals continue through the existing KYC workflow; approve only after required documents/background checks are reviewed.
- A cancellation never claims a refund happened automatically. For confirmed payments, the provider refund is an operator action and the API requires the refund reference before setting the internal payment to `Refunded`.
- Dispute hold blocks ordinary errand-state operations by changing status to `Disputed`. Resolution either restores the prior state or cancels the errand. Cancellation of a confirmed paid errand requires refund reconciliation.
- `/settings` currently reports read-only configuration. Runtime secret rotation and editable commercial policies must remain in deployment configuration/secret management until persisted policy settings and their consumers are implemented.
- Apply migrations in the normal release/development migration process before starting the updated API. New migrations: `AddAdminAuditLog` and `AddAdminDashboard`.
- Run `dotnet test ErrandRuns.slnx --configuration Release` and sign in again with a provisioned admin/staff account to test authorization.
