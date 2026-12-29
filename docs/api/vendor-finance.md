# Vendor bank details and wallet

These routes require a signed-in vendor. The dashboard uses `/api/bff/vendors/me` with its session cookie. A direct API client uses `/api/v1/vendors/me` with `Authorization: Bearer <vendorAccessToken>`. For same-origin dashboard writes send `X-ErrandRuns-CSRF: 1`.

| Method and path relative to the base | Response |
| --- | --- |
| `GET /payout-banks` | `200` array of Nigerian payout banks with `name`, `code`, `type`, `country`, and `currency` |
| `GET /payout-account` | `200` saved bank code, bank name, account name, masked account number, and `updatedAt`. Returns `204` before an account is saved. |
| `PUT /payout-account` | `200` verified and masked account details |
| `GET /wallet?page=1&pageSize=20` | `200` with `availableBalance`, wallet `transactions`, `page`, `pageSize`, `totalCount`, and `totalPages` |
| `POST /wallet/credits/{orderId}/verify` | Recheck a previously credited order whose Paystack payment environment is missing |
| `POST /payouts` | Reserve funds and request a bank withdrawal. Returns `202` with the withdrawal status. |
| `GET /payouts?page=1&pageSize=20` | List withdrawals for the signed-in vendor |
| `GET /payouts/{id}` | Read a withdrawal and its latest status |

Send a JSON body to `PUT /payout-account` using the selected bank `code`. Keep the account number as a string so leading zeroes are preserved.

```json
{ "bankCode": "044", "accountNumber": "0123456789" }
```

In live mode Paystack resolves the bank account and creates a transfer recipient. The API stores a recipient reference and the last four digits. The vendor response exposes the masked number. Local development with Paystack disabled uses a sample bank list and simulated verification. [Paystack bank directory](https://paystack.com/docs/api/miscellaneous/#list-banks) · [Paystack transfer recipients](https://paystack.com/docs/v2/disbursements/transfers/recipients)

A marketplace wallet credit is recorded once when the linked delivery errand is completed by the customer or confirmed by the runner with the completion code. The errand must have a matching confirmed payment. `grossAmount` is the customer total, `serviceFee` is the existing delivery and service charge, and `netAmount` is the vendor merchandise subtotal. Amounts use naira. `totalCredited` reports all recorded credits. `availableBalance` reports eligible funds in the current payment environment after reservations and paid withdrawals. Use the bodyless credit verification endpoint for an older credited Paystack order with an unrecorded payment environment. Paystack must confirm the matching payment before that credit can fund a withdrawal.

## Request a withdrawal

The vendor must be approved and have a verified payout account in the current payment environment. Save the account again if it predates withdrawal support. Send `Content-Type: application/json` and an `Idempotency-Key` of 8–120 characters.

```json
{ "amount": 3000.00 }
```

The amount is in NGN. Keep the same key and amount for retries. The API reserves funds before calling Paystack, and an unconfirmed request keeps its original transfer reference and reservation. `Pending` or `Submitted` describes a transfer still being processed or verified. `Paid` confirms payout. A verified `Failed` or `Reversed` outcome releases the reserved funds. A retry with the same key can recheck a submitted transfer. Set up the existing signed Paystack webhook at `/api/v1/payments/webhooks/paystack` for automatic reconciliation. Live, test and local simulated balances are separate. [Paystack transfer lifecycle](https://paystack.com/docs/transfers/how-transfers-work/) · [Single transfers](https://paystack.com/docs/transfers/single-transfers/)
