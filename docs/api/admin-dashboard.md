# ErrandRuns Admin Dashboard API

All routes are versioned under `/api/v1/admin` and require a valid JWT. Administrative access is IAM permission-based; an ordinary `Customer`, `Runner`, or `Vendor` role grants no admin access. New permission claims are embedded at sign-in, so staff must sign out/in after a role change.

## IAM roles and permissions

At startup, the API ensures these Identity roles and their permission claims:

| Role | Access scope |
| --- | --- |
| `Admin` | Full dashboard permissions |
| `OperationsAdmin` | Dashboard, errand tracking/cancellation, runner and vendor directories/review, disputes |
| `SupportAdmin` | Dashboard, user lookup, errand tracking, disputes |
| `ComplianceAdmin` | Dashboard, user lookup, runner and vendor directories/review, disputes, security, audit |
| `SecurityAdmin` | Dashboard, staff role management, security, audit |
| `AnalystAdmin` | Dashboard, user lookup, errand tracking |

Staff role assignment deliberately cannot grant the full `Admin` role. An initial full administrator must be provisioned by an authorized database/operator procedure. All administrative mutations write an append-only event to `administration.AdminAuditEvents` with actor, action, resource, time, IP address, and a concise reason. Avoid putting credentials, ID documents, or full payment secrets in notes.

## Endpoints

| Method and path | Permission | Purpose |
| --- | --- | --- |
| `GET /overview` | `admin.dashboard.read` | User, runner, vendor, errand, dispute, daily activity, and 30-day confirmed-payment-volume KPIs |
| `GET /settings` | `admin.security.read` | Read-only runtime/environment and operational defaults; secrets are never returned |
| `GET /users?search=&role=&page=1&pageSize=20` | `admin.users.read` | User directory, newest accounts first, with join dates, profile picture links, contact/verification/MFA metadata, and roles |
| `GET /users/{userId}/profile-picture` | `admin.users.read` | Read the user's profile photo, store logo, or default avatar |
| `PUT /users/{userId}/profile-picture` | `admin.users.manage` | Upload the user's current profile picture, including your own using your account ID |
| `DELETE /users/{userId}/profile-picture` | `admin.users.manage` | Remove the user's current profile picture |
| `PUT /users/{userId}` | `admin.users.manage` | Update profile details or disable and re-enable account access using `isDisabled` |
| `DELETE /users/{userId}` | `admin.users.manage` | Delete a platform account with a documented reason, subject to account deletion safeguards |
| `GET /errands?status=&page=1&pageSize=20` | `admin.errands.read` | Paginated operations queue with `title` and `customerName` |
| `GET /errands/{errandId}` | `admin.errands.read` | Errand, customer/runner, ordered stops, items, latest payment, and image URLs |
| `GET /errands/{errandId}/images/{imageId}` | `admin.errands.read` | Read an image uploaded to the errand |
| `GET /errands/{errandId}/images/products/{productId}` | `admin.errands.read` | Read a stored catalog photo for a product from the errand's marketplace order |
| `PUT /errands/{errandId}` | `admin.errands.manage` | Update an eligible unpaid errand using the same JSON as errand creation and recalculate the estimate |
| `DELETE /errands/{errandId}` | `admin.errands.manage` | Delete an eligible unpaid or cancelled errand with a documented reason |
| `POST /errands/{errandId}/cancel` | `admin.errands.cancel` | Cancel an errand for a documented policy reason; releases a busy runner |
| `GET /runners?status=&page=1&pageSize=20` | `admin.runners.read` | Runners newest first, with join dates, verification status, profile picture links, and specialties |
| `GET /runners/{runnerId}/profile-picture` | `admin.runners.read` | Read a runner's current profile picture |
| `GET /runner-verifications?page=1&pageSize=20` | `admin.runners.review` | Existing runner KYC review queue |
| `GET /runner-verifications/{runnerId}/documents/{kind}` | `admin.runners.review` | Retrieve an uploaded private document. `kind` is `identity` or `ownership` |
| `POST /runner-verifications/{runnerId}/review` | `admin.runners.review` | Mark verification under review |
| `POST /runner-verifications/{runnerId}/approve` | `admin.runners.review` | Approve submitted runner verification |
| `POST /runner-verifications/{runnerId}/reject` | `admin.runners.review` | Reject with a reason |
| `GET /vendors?approved=&active=&page=1&pageSize=20` | `admin.vendors.read` | Vendor profiles newest first, with join dates, verification status, logo, and banner links |
| `GET /vendors/pending?page=1&pageSize=20` | `admin.vendors.review` | Directory of unapproved vendors, with logo and banner links |
| `GET /vendor-verifications?status=Pending&page=1&pageSize=20` | `admin.vendors.review` | Verification queue with legal business name, registration number, and document URL |
| `GET /vendor-verifications/{vendorId}` | `admin.vendors.review` | Current submission and review details |
| `GET /vendor-verifications/{vendorId}/document/{submissionId}` | `admin.vendors.review` | Download the private registration document |
| `GET /vendors/{vendorId}/logo` and `GET /vendors/{vendorId}/banner` | `admin.vendors.read` | Read each vendor branding image |
| `PUT /vendors/{vendorId}/logo` and `PUT /vendors/{vendorId}/banner` | `admin.vendors.manage` | Upload or replace each vendor branding image |
| `DELETE /vendors/{vendorId}/logo` and `DELETE /vendors/{vendorId}/banner` | `admin.vendors.manage` | Remove each vendor branding image |
| `PUT /vendors/{vendorId}` | `admin.vendors.manage` | Update `name`, `type`, `address`, `latitude`, `longitude`, and `isActive`. Activation requires approval |
| `DELETE /vendors/{vendorId}` | `admin.vendors.manage` | Delete a vendor profile and its catalog with a documented reason when the store has no order history |
| `POST /vendors/{vendorId}/review` | `admin.vendors.review` | Approve or reject the vendor's pending verification submission |
| `POST /errands/{errandId}/disputes` | `admin.disputes.manage` | Place an eligible nonterminal errand on hold and open a case |
| `GET /disputes?status=Open&page=1&pageSize=20` | `admin.disputes.manage` | Paginated dispute queue and history with `errandTitle` |
| `POST /disputes/{disputeId}/resolve` | `admin.disputes.manage` | Resolve by resuming the previous errand state or cancelling it |
| `GET /staff?page=1&pageSize=20` | `admin.staff.manage` | List staff and scoped roles/MFA indicators |
| `GET /staff/roles` | `admin.staff.manage` | List assignable roles and permission scopes |
| `PUT /staff/{userId}/roles` | `admin.staff.manage` | Replace scoped staff roles; `{"roles":[]}` removes all scoped staff roles |
| `POST /staff/{userId}/sessions/revoke` | `admin.security.read` | Revoke all active sessions for a staff account |
| `GET /security/overview` | `admin.security.read` | Staff MFA coverage and active session counts |
| `GET /audit?page=1&pageSize=50` | `admin.audit.read` | Paginated privileged-action history |
| `GET /notifications?page=1&pageSize=20` | `admin.notifications.read` | Platform-wide operational notification feed with an optional `category` filter |
| `GET /notifications/{notificationId}` | `admin.notifications.read` | One item from the operational feed |
| `POST /communications/emails` | `admin.communications.send` | Send a plain-text email to selected platform accounts |
| `POST /communications/announcements` | `admin.communications.send` | Publish a message to selected users’ in-app notification inboxes |
| `GET /communications?channel=&status=&page=1&pageSize=20` | `admin.communications.send` | List manual email and announcement history, newest first |
| `GET /communications/{dispatchId}` | `admin.communications.send` | Read one record, including the text and selected account IDs when recorded |
| `POST /errands` | `admin.errands.dispatch` | Create an errand for a customer and reserve it for manual assignment |
| `GET /errands/{errandId}/eligible-runners?page=1&pageSize=20` | `admin.errands.dispatch` | List available runners for an unassigned errand |
| `POST /errands/{errandId}/payments/initialize` | `admin.errands.dispatch` | Prepare hosted checkout using `Idempotency-Key` and `{"paymentMethod":"card"}` |
| `GET /errands/{errandId}/payments` | `admin.errands.dispatch` | Read the current payment |
| `POST /errands/{errandId}/payments/{paymentId}/verify` | `admin.errands.dispatch` | Verify the payment with the provider |
| `POST /errands/{errandId}/assign` | `admin.errands.dispatch` | Offer a paid errand to the selected `runnerId` |

All list endpoints use `{ items, page, pageSize, totalCount, totalPages }`; page size is clamped to 100.

Image uploads use `multipart/form-data` with `profilePicture` for user photos and `image` for vendor logos and banners. Uploads accept JPEG, PNG, and WebP up to 5 MB. Each `/users` row has a relative `profilePictureUrl`. That URL serves the saved profile picture, the user's store logo when available, or a default avatar. `profilePictureUpdatedAt` refers to the saved profile picture and can be `null` when a fallback image is shown. The runner directory's `profilePictureUrl` and vendor `logoUrl` and `bannerUrl` can be `null`. Request these URLs with the admin JWT to retrieve image bytes.

The `users.manage`, `vendors.manage`, and `errands.manage` permissions are granted to the full `Admin` role. Admins can update their own profile and picture through these routes. Other staff profiles and the signed-in administrator are excluded from administrative account deletion. Account deletion applies the same active-errand, payout, and balance safeguards as self-service. Marketplace order history blocks account deletion. Vendor profile deletion leaves the owner's login account in place. To remove a store with order history from marketplace discovery, update it with `isActive: false`.

Edits require an unpaid errand without payment attempts or marketplace orders. Deletion also accepts cancelled errands. If a cancelled errand has payment, marketplace order, dispute, or runner earnings history, the API archives it from the admin errands list and detail views and keeps the linked records. Account, vendor, and errand `DELETE` requests require a JSON body such as `{"reason":"Requested by the account owner."}` and return `204` on success.

The full `Admin` role has access to the read-only notification feed. Use `category=Errand`, `Marketplace`, `Payment`, `RunnerVerification`, `Vendor`, or `Dispute` to filter the list. Each item returns `id`, `category`, `title`, `createdAt`, `resourceType`, `resourceId`, and `errandId`. The feed includes significant errand and marketplace milestones, payment outcomes, runner verification updates, vendor submissions and reviews, and the latest status of each dispute. Private message bodies, calls, sign-ins, delivery codes, and account inbox read states are excluded. Sign in again to obtain the new permission in the access token.

## Request examples

### Directories and errand images

The user, runner, and vendor directories sort by `joinedAt` descending before pagination. The vendor date reflects the owner account. `createdAt` on a vendor remains the storefront creation date. `joinedAtIsEstimated` identifies older dates recovered from the first recorded account activity. Accounts with no available date return `null` and sort last.

Runner and vendor directory rows include `isApproved`, `verificationStatus`, and a nullable `verification` object. Runner verification includes identity type, vehicle details, submission and review dates, and `identityDocumentUrl` or `ownershipDocumentUrl` when those documents exist. Vendor verification includes `legalBusinessName`, `registrationNumber`, submission and review dates, and `documentUrl`. The `verification` object requires the corresponding `admin.runners.review` or `admin.vendors.review` permission.

Errand detail returns `images` with `id`, `kind`, `url`, `caption`, and `createdAt`. `Attachment` identifies a photo uploaded directly to the errand. `Product` identifies a photo from a linked marketplace order. An errand with neither returns `images: []`. For an admin-dashboard browser request, replace `/api/v1/admin/` on a relative document or image URL with `/api/admin/`. External catalog URLs can be used as returned.

The errand customer or assigned runner can upload a JPEG, PNG, or WebP up to 5 MB with `POST /api/v1/errands/{errandId}/images`. Send a multipart field named `image`. The API returns `201` with `id`, `errandId`, and `createdAt`.

The runner verification list returns `identityDocumentUrl` and `ownershipDocumentUrl` when the respective files were uploaded. Request those URLs with a runner-review token to get the JPEG, PNG, or PDF bytes. Use `/api/admin` in place of `/api/v1/admin` when calling through the dashboard proxy. The runner and user directories include `specialties`, an array of runner categories. Non-runners and runners without selections have an empty array.

The full `Admin` role receives `admin.errands.dispatch` after signing in again. The [admin errand dispatch guide](admin-errand-dispatch.md) covers customer lookup, errand creation, hosted checkout, payment verification, eligible runners, assignment, and the runner's response.

Customer runner search uses locations updated within 15 minutes. Nearby offer results include the runner’s own pending assignments and omit errands they declined. The runner app refreshes its published location when it obtains coordinates from the nearby search screen.

Send a manual email with `POST /api/v1/admin/communications/emails`. The same-origin dashboard route is `POST /api/admin/communications/emails`.

```json
{
  "dispatchId": "bfb1cd4e-3308-4f49-b7d8-b65b2ad88773",
  "recipientUserIds": ["752a140d-7c4f-446a-b268-7a991f3ecb21"],
  "subject": "Order support update",
  "body": "Your order is being reviewed. We will contact you with an update."
}
```

Use `POST /api/admin/communications/announcements` for an in-app message and replace `subject` with `title`. The direct API route uses `/api/v1/admin`. Both endpoints use JSON and accept 1–50 account IDs. The title or subject can contain up to 160 characters. Email text can contain up to 5,000 characters and an announcement up to 1,000. Announcements appear in the user's inbox as `Announcement`.

Generate a new `dispatchId` for each intentional send and reuse it for a retry of the same request. A previously used ID returns `409`. Check the audit log by dispatch ID before sending again after an error. Successful responses include `dispatchId`, `recipientCount`, and `status`. Email returns `202 Accepted` after SendGrid accepts the request. An announcement returns `200` with status `Published` after saving the inbox items. The full `Admin` role receives the send permission, so sign in again after rollout.

List manual sends with `GET /api/admin/communications`. Filter by `channel=Email` or `Announcement` and by `status=Requested`, `Accepted`, `Unconfirmed`, or `Published`. Both list and detail return `title` and `body`. Open `GET /api/admin/communications/{dispatchId}` for recipient account IDs. The direct API routes use `/api/v1/admin`. The vendor verification migration recovers older announcements when their stored notification copies identify a complete batch. Legacy sends whose content was never stored or cannot be matched reliably continue to return `null` for that content.

### Vendor verification

1. The vendor creates a store profile with `POST /api/v1/vendors/me/profile`. The vendor dashboard proxy exposes this as `POST /api/bff/vendors/me/profile`.
2. The vendor sends `POST /api/v1/vendors/me/verification` or `POST /api/bff/vendors/me/verification` as `multipart/form-data`. Send `legalBusinessName` (1–160 characters), `registrationNumber` (1–80 characters), and `document` (a business registration certificate in PDF, JPEG, or PNG, up to 10 MB). The browser sets the multipart boundary when sending `FormData`. The response is `201` with `vendorId`, `submissionId`, `status: "Pending"`, and other submission details.
3. The vendor uses `GET` on the same verification path to see the current submission and `reviewReason`. `404` means there is no submission. The vendor can download their own certificate with `GET /api/bff/vendors/me/verification/document/{submissionId}`. After rejection the vendor can submit again and receives a new `submissionId`.
4. The admin loads `GET /api/admin/vendor-verifications?status=Pending&page=1&pageSize=20`, opens a submission with `GET /api/admin/vendor-verifications/{vendorId}`, and downloads the certificate with `GET /api/admin/vendor-verifications/{vendorId}/document/{submissionId}`. Direct backend paths use `/api/v1/admin`. These routes require `admin.vendors.review` and the files are private.
5. The admin submits `POST /api/admin/vendors/{vendorId}/review` with `{"submissionId":"<submission UUID>","decision":"approve","reason":"Checked the registration certificate"}`. Use `reject` and a reason the vendor can act on when returning a submission. The reason must contain 1–500 characters. Approval sets the storefront's `isApproved` and `isActive` to `true`. Rejection sets both to `false`. A stale or already reviewed submission returns `409`.

Email requires `SENDGRID_ENABLED=true`, `SENDGRID_API_KEY`, and `SENDGRID_FROM_EMAIL` configured on the API server. The sender must be verified with SendGrid. An unconfigured email provider returns `503`. [SendGrid Mail Send documentation](https://www.twilio.com/docs/sendgrid/api-reference/mail-send/mail-send)

Disable an account with `PUT /api/v1/admin/users/{userId}`. From the admin dashboard, use `PUT /api/admin/users/{userId}`.

```json
{"isDisabled":true,"reason":"Support investigation"}
```

Send `isDisabled: false` to enable access again. `reason` is optional. A status-only request preserves the profile fields. Disabling blocks sign-in and revokes existing sessions and pending two-factor login challenges. The account holder must sign in again after access is restored. The directory and update response return `isDisabled`. Admins can change access for non-staff accounts through this route.

Session and audit responses display loopback traffic as `127.0.0.1`, including records previously saved as `::1`. Public IPv6 addresses retain their IPv6 form. When the dashboard and API communicate over localhost, the recorded address is the loopback connection.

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
- Apply `AddAccountDisableStatus`, `AddAdminCommunicationHistory`, and `AddAdminErrandManualAssignment` for account access, communication history, and manual dispatch.
- Apply `AddVendorVerification` for business registration submissions and recovery of matching legacy announcement content.
- Apply `AddAccountJoinDatesAndErrandImages` for join dates and errand image uploads.
- Run `dotnet test ErrandRuns.slnx --configuration Release` and sign in again with a provisioned admin/staff account to test authorization.
