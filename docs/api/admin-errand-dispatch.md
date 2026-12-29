# Admin errand dispatch API

From **Errands → Create errand**, an administrator selects a customer, creates the errand, opens hosted checkout, verifies payment, and offers the paid errand to a selected runner. The errand is held for manual assignment and stays out of automatic matching and the public nearby offer pool. The runner accepts or declines from the runner app.

## Base URLs and permissions

| Client | Base URL | Authentication |
| --- | --- | --- |
| Admin dashboard | `/api/admin` on the dashboard origin, e.g. `http://localhost:3000/api/admin` | Dashboard session cookie. Use the existing `adminApi` client, or send `X-ErrandRuns-CSRF: 1` on same-origin writes. |
| Direct admin API | `http://localhost:8080/api/v1/admin` with the default local API launch profile | `Authorization: Bearer <adminAccessToken>` |
| Direct runner API | `http://localhost:8080/api/v1/runners/me` with the default local API launch profile | `Authorization: Bearer <runnerAccessToken>` for the runner receiving the offer |

Use `Content-Type: application/json` for requests with a JSON body. The dashboard proxy forwards requests to the backend using the admin's server-side session.

The full `Admin` role receives `admin.errands.dispatch`. Sign out and sign back in after rollout to refresh the permission claims. Customer lookup also requires `admin.users.read`. The errands list and detail require `admin.errands.read`.

## Dashboard endpoints

The examples use the dashboard base. For a direct call, replace `/api/admin` with `/api/v1/admin` on the backend origin.

| Step | Method and path | Success response |
| --- | --- | --- |
| Look up a customer | `GET /api/admin/users?role=Customer&search=example&page=1&pageSize=20` | `200` customer page |
| Create the errand | `POST /api/admin/errands` | `201` errand summary with `status: "PendingPayment"` |
| Open checkout | `POST /api/admin/errands/{errandId}/payments/initialize` | `201` payment details with the checkout URL when available |
| Recover checkout | `GET /api/admin/errands/{errandId}/payments` | `200` current payment details |
| Verify payment | `POST /api/admin/errands/{errandId}/payments/{paymentId}/verify` | `200` payment details with the latest payment status |
| Find eligible runners | `GET /api/admin/errands/{errandId}/eligible-runners?page=1&pageSize=20` | `200` eligible runner page |
| Offer the errand | `POST /api/admin/errands/{errandId}/assign` | `200` errand summary with `status: "RunnerAssigned"` |
| Monitor the errand | `GET /api/admin/errands/{errandId}` | `200` errand detail with customer, runner, stops, items, and latest payment summary |
| Find errands waiting for a runner | `GET /api/admin/errands?status=PaymentConfirmed&page=1&pageSize=20` | `200` paid errands page. This status filter can include other paid errands. |

Paginated admin responses contain `items`, `page`, `pageSize`, `totalCount`, and `totalPages`. All six dispatch routes from create through assignment require `admin.errands.dispatch`.

## 1. Select a customer and create the errand

Search for customers with the users endpoint. Use the selected row's `id` as `customerId` and allow selection only when `isDisabled` is `false`. The backend checks that the account exists, is enabled, and holds the `Customer` role.

Send this JSON to `POST /api/admin/errands`. Replace the sample `customerId` with the selected customer's ID.

```json
{
  "customerId": "a5bcdbda-5893-44be-8b53-8247a43f6677",
  "errand": {
    "title": "Buy and deliver groceries",
    "category": "Grocery",
    "scheduledFor": null,
    "stops": [
      {
        "sequence": 1,
        "type": "Shopping",
        "address": "Example supermarket, Lagos",
        "latitude": 6.4501,
        "longitude": 3.4701,
        "instructions": "Buy one bag of rice"
      },
      {
        "sequence": 2,
        "type": "Delivery",
        "address": "Example delivery address, Lagos",
        "latitude": 6.4621,
        "longitude": 3.4812
      }
    ],
    "merchandiseEstimate": 5000,
    "currency": "NGN",
    "items": [{ "name": "Rice", "quantity": 1, "unit": "bag", "estimatedUnitPrice": 5000 }],
    "packageWeightKg": 0,
    "packageKind": "None"
  }
}
```

- `title`, `category`, and at least one stop are required. Stop sequences must be unique positive integers. Each stop needs an address and valid latitude and longitude.
- Categories are `Grocery`, `FoodDelivery`, `Laundry`, `Pharmacy`, `DocumentCollection`, `Custom`, and `Other`. Stop types are `Pickup`, `Shopping`, `Pharmacy`, `Laundry`, `Task`, and `Delivery`.
- Pass `scheduledFor: null` for immediate service, or a future ISO 8601 timestamp with an offset. `preferredProvider`, `specialInstructions`, `items`, and stop `instructions` are optional.
- Use `NGN` for the default pricing configuration. Money in the ErrandRuns responses is expressed in major currency units. Enter `merchandiseEstimate` for the goods and use the backend's calculated total for review and checkout.
- `packageWeightKg` defaults to `0`. `packageKind` defaults to `None` and also accepts `Document`, `SmallParcel`, `MediumParcel`, `LargeParcel`, `Fragile`, and `Perishable`.

Creation returns `{ id, title, category, status, stopCount, runnerId, totalEstimate, createdAt }`. `totalEstimate` has `amount` and `currency`. Save `id` as `errandId`. The initial `runnerId` is `null`. The admin list returns the total as a numeric `totalEstimate` with a separate `currency`. The detail endpoint returns numeric `merchandiseEstimate` and `serviceFee` and a nullable `payment` summary.

## 2. Initialize hosted checkout

```http
POST /api/admin/errands/{errandId}/payments/initialize
Content-Type: application/json
X-ErrandRuns-CSRF: 1
Idempotency-Key: 36fe3d3c-6c4a-4b28-b73a-bc684f2f05c1

{"paymentMethod":"card"}
```

The errand must be `PendingPayment`. The API supports `card` by default, plus `bank_transfer` and `ussd`. The backend uses the saved errand total and the selected customer's account email for checkout. The dashboard opens the returned hosted URL so card entry takes place at Paystack. [Paystack Transaction API](https://paystack.com/docs/api/transaction/)

`Idempotency-Key` is required and must contain 8–120 characters after trimming. Generate a UUID once per intended payment attempt, and reuse it if initialization times out. Initialization also reuses the errand's current payment. After a confirmed terminal failure, use a fresh key for a deliberate new attempt.

The response shape below also applies to the current-payment and verify endpoints. The IDs and URL are illustrative.

```json
{
  "id": "efa68cbf-3306-43ae-9d88-da7e6d336571",
  "errandId": "1411d81a-c3ec-46e6-a67d-56abaac3eb89",
  "status": "Pending",
  "provider": "paystack",
  "paymentMethod": "card",
  "reference": "example-provider-reference",
  "authorizationUrl": "https://checkout.paystack.com/example",
  "checkoutUrl": "https://checkout.paystack.com/example",
  "accessCode": "example",
  "amount": { "amount": 7200, "currency": "NGN" },
  "developmentMode": false,
  "createdAt": "2026-12-26T09:30:00Z",
  "updatedAt": "2026-12-26T09:30:01Z"
}
```

Use the response's `id` as `paymentId` in the verify route. `reference` is the separate provider transaction reference. `checkoutUrl` and `authorizationUrl` expose the same URL. When the development gateway is configured, `developmentMode` is `true`, `checkoutUrl` can be `null`, and verification can simulate success without a live charge.

## 3. Verify payment and resume after a reload

Send `POST /api/admin/errands/{errandId}/payments/{paymentId}/verify` with no body. The backend verifies the transaction with the provider and checks the reference, amount, and currency. Enable assignment after verification yields `status: "Confirmed"` and the refreshed errand detail shows `PaymentConfirmed` with `runnerId: null`.

| Payment result | Dashboard behavior |
| --- | --- |
| `Pending` or `Authorized` | Keep the errand in the payment step. Let the admin recheck the same payment. |
| `Confirmed` | Refresh errand detail and show the runner picker when the errand is paid and unassigned. |
| `Failed` | Show the failure. If the errand is still `PendingPayment`, allow a new intentional payment attempt. |
| `Refunded` | Show the latest status and refresh the errand before offering further actions. |

Keep the errand ID in the dashboard URL. On reload, fetch errand detail and, when needed, `GET /api/admin/errands/{errandId}/payments` to recover the current payment ID and checkout URL. The current-payment route returns `404` if there is no active payment. The `payment` field on errand detail can still contain the latest failed attempt. Treat checkout completion and redirects as cues to recheck server state.

The integration also defines `GET /api/v1/payments/paystack/callback` and `POST /api/v1/payments/webhooks/paystack` for provider-side reconciliation. The existing callback redirects to the configured mobile target. Keep the dashboard errand page available while checkout is open and use the authenticated admin verify route when the admin returns to it. Paystack API credentials stay on the server.

## 4. Select a runner and send the offer

The eligible-runners route works for an unassigned errand in `PendingPayment` or `PaymentConfirmed`. The dashboard can load the picker after confirmation. `pageSize` is capped at 100. Each item contains `runnerId`, `displayName`, `status`, `rating`, `completedErrands`, nullable `locationUpdatedAt`, and `specialties`.

Candidates are available, enabled runners who have yet to decline this errand and hold no outstanding assignment or disputed errand. The picker sorts by rating and then completed errands. It has no distance or location freshness filter. An empty `items` array means there are currently no eligible runners on that page.

Send the selected candidate's `runnerId` in the body of `POST /api/admin/errands/{errandId}/assign`.

```json
{ "runnerId": "b00c11db-f839-4a87-90cb-88626febdde7" }
```

The API rechecks eligibility and payment state at assignment time. A successful response returns the same errand summary shape as creation, with `status: "RunnerAssigned"` and the selected `runnerId`. The runner receives an offer and can still decline. The runner's availability stays `Available` while the offer is pending, with that pending offer reserving the runner from another assignment through the admin picker.

## 5. Handle runner acceptance or decline

These direct routes use the runner's access token. The dashboard observes the result through the admin errand detail endpoint.

| Runner action | Direct API | Success result |
| --- | --- | --- |
| List active jobs and offers | `GET /api/v1/runners/me/jobs?active=true&page=1&pageSize=20` | `200` paginated runner jobs |
| Open the offer | `GET /api/v1/runners/me/jobs/{errandId}` | `200` job details |
| Accept | `POST /api/v1/runners/me/jobs/{errandId}/accept` | `200` errand summary with `RunnerAccepted`. The runner becomes `Busy`. |
| Decline | `POST /api/v1/runners/me/jobs/{errandId}/decline` | `200` errand summary with `PaymentConfirmed` and `runnerId: null`. The runner remains available. |

Accept and decline take no body. After a decline, the errand is still paid and reserved for manual assignment. Refresh the candidate list and let the admin offer it to a different runner using the same assignment endpoint. The runner who declined is excluded for this errand.

| Errand status | Dashboard action |
| --- | --- |
| `PendingPayment` | Open, resume, or verify checkout. |
| `PaymentConfirmed` with `runnerId: null` | Load eligible runners and offer the errand. |
| `RunnerAssigned` | Show the selected runner and indicate that a response is pending. Refresh detail to observe the response. |
| `RunnerAccepted` | Show that the runner accepted and continue to track normal errand progress. |

## Error handling and audit

| Response | What to check |
| --- | --- |
| `400` | Check the JSON shape, fields, and enum values. |
| `401` | Sign back in or renew the authorized session. |
| `403` | Check the route's permission and the dashboard write's same-origin CSRF header. Direct verification also checks that the payment belongs to the errand. |
| `404` | Check the origin, route prefix, and IDs. For customer lookup during creation, check the selected account's role and enabled status. A missing current payment is expected before initialization. |
| `409` | Read the error and refresh the errand or candidate list. Common causes include a changed status, a runner becoming ineligible, or a missing, invalid, or conflicting `Idempotency-Key`. |
| `502` or `503` | The provider request failed or the provider is unavailable. Reload the current payment before retrying. For an initialization retry, reuse the attempt's key. |

Display the API's `detail` or `title` when available. On an ambiguous create timeout, check the errands list before submitting again. On an ambiguous payment initialization, reload the current payment or retry using the original key. On an ambiguous assignment, check errand detail for the current runner before retrying.

`GET /api/admin/audit?page=1&pageSize=50` requires `admin.audit.read` and exposes dispatch actions `errand.create`, `errand.payment.initialize`, `errand.payment.verify`, and `errand.assign`.

## Copyable dashboard implementation prompt

> Use this guide as the API contract for **Errands → Create errand**. Use the existing `adminApi` client and gate dispatch actions on `admin.errands.dispatch`. Search enabled customers, submit the errand form, and navigate to the returned errand ID. Show the server-calculated total. Initialize checkout with one `Idempotency-Key` per payment attempt and open the returned `checkoutUrl` in another tab. Provide a **Verify payment** action and recover the current payment on reload. Show the eligible runner picker when the errand is `PaymentConfirmed` and unassigned. Submit the selected runner's ID and display **Awaiting runner response** while the errand is `RunnerAssigned`. Refresh errand detail to detect acceptance or decline. After a decline, refresh the picker and let the admin offer the same paid errand to someone else. Handle empty runner results, expired sessions, stale assignment conflicts, and payment retries using the rules in this guide.
