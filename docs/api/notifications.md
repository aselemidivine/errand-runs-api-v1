# Notifications API

All endpoints require `Authorization: Bearer <access-token>`. Notifications are created by the backend from authenticated account activity and committed order/payment changes; clients should not submit arbitrary notification records.

## Read the notification inbox

`GET /api/v1/notifications?unreadOnly=false&page=1&pageSize=20`

This endpoint has **no request body**. Set `unreadOnly=true` to list unread items. Set it to `false` or omit it to list both read and unread items. `page` starts at 1 and `pageSize` is capped at 100. `totalCount` counts matching items and `unreadCount` counts unread items across the caller's inbox.

## Mark one notification read

`POST /api/v1/notifications/{notificationId}/read`

This endpoint also has **no request body** and returns `204 No Content`. Use an ID from the authenticated user's inbox. The server checks notification ownership.

### Why `invalid_json` can appear

The notification list and mark-read routes do not bind a JSON body. If `invalid_json` appears, check the actual request URL and method in the mobile/web network inspector. Common causes are sending an object body to the wrong route, using `POST` instead of `GET` to list notifications, or calling an order-status route without its required JSON body. For example, vendor status updates require `PUT /api/v1/vendors/me/orders/{id}/status` with:

```json
{ "status": "Preparing" }
```

For the notification calls above, do not send a body. Do not set `Content-Type: application/json` unless the request actually has a JSON body.

## Events published by the backend

| Recipient | Event | Notification |
|---|---|---|
| Customer/runner/vendor | Successful password or Google sign-in; successful 2FA completion | `System`: “New sign-in” |
| Vendor | New marketplace order | `System`: order placed, explicitly notes that payment may still be pending |
| Customer | Confirmed marketplace payment | `Payment`: payment confirmed (existing customer payment event) |
| Vendor | Confirmed marketplace payment | `Payment`: “Marketplace order paid”; begin preparation |
| Customer | Vendor accepts/prepares order, marks it ready, completes or cancels it | `ErrandUpdate` with the relevant next step |
| Assigned runner | Vendor marks order ready, completes or cancels it; other status changes | `ErrandUpdate` with pickup/fulfilment guidance |

The inbox is persisted and the realtime notification event is sent through the existing user notification channel. Clients should treat the order detail/tracking endpoint as authoritative and refresh it after opening a notification.

## Next.js vendor dashboard BFF

The dashboard consumes the same inbox through `GET /api/bff/notifications?unreadOnly=false&page=1&pageSize=20`. The BFF forwards `unreadOnly`, `page`, and `pageSize` to the API; it must not translate them to `offset`/`limit` because the backend endpoint binds page-based pagination. This BFF route uses the HttpOnly dashboard session and requires no JSON body.

The vendor dashboard marks an item read with `POST /api/bff/notifications/{notificationId}/read`, also with no body.

## Verification notifications

Submitting vendor or runner verification adds a `System` confirmation to the applicant's inbox. Vendor applicants also receive an inbox notification when an admin approves or rejects the submission. The vendor can open their verification page to see the rejection reason. Runner review notifications continue to appear in the runner's inbox.

The admin feed shows vendor verification submissions under `GET /api/admin/notifications?category=Vendor` and runner submissions under `GET /api/admin/notifications?category=RunnerVerification`. `resourceId` is the vendor profile ID or runner account ID. The feed exposes event titles and IDs and keeps the private inbox message and verification documents out of the response.

## Vendor account deletion

`DELETE /api/v1/vendors/me/account` requires a JSON body and current-password reauthentication:

```json
{ "currentPassword": "the-vendor's-current-password" }
```

The dashboard BFF equivalent is `DELETE /api/bff/vendors/me/account` with the same body. On success, the BFF clears the session and returns `204 No Content`. Deletion is blocked while protected errands, unsettled runner earnings/payouts, or vendor marketplace order history must be retained. If safe to delete, the vendor profile, promotions, and catalogue are removed transactionally with account deletion. The dashboard should display a confirmation warning and sign the vendor out after success.
