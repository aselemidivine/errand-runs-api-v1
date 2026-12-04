# Mobile implementation prompt: ErrandRuns restaurants, meals, and checkout

Use this prompt when implementing the customer restaurant experience in the ErrandRuns mobile app.

## Objective

Build a production-quality restaurant and food-ordering flow using the existing ErrandRuns API. A signed-in Customer must be able to browse restaurants, view available meals, maintain a local cart for one restaurant, place an order, pay through Paystack, and follow the resulting delivery errand.

Do not invent endpoints or calculate authoritative prices on the device. Display client-side cart estimates for convenience, but treat the order response and payment response as authoritative. All authenticated calls use `Authorization: Bearer <accessToken>` and the configured `EXPO_PUBLIC_API_BASE_URL`.

## Screens and API flow

### 1. Restaurant list

Call:

```http
GET /api/v1/marketplace/vendors?type=Restaurant&page=1&pageSize=20
```

Render `items`, support pagination, pull-to-refresh, loading/empty/error states, and do not show inactive vendors. Important fields are `id`, `name`, `type`, `address`, `latitude`, and `longitude`.

### 2. Restaurant menu

When a restaurant is selected, call:

```http
GET /api/v1/marketplace/vendors/{vendorId}/products?page=1&pageSize=20
```

Each item contains `id`, `vendorId`, `name`, `description`, `price`, `currency`, `imageUrl`, `stockQuantity`, and `isAvailable`. Disable Add to cart when unavailable or out of stock. Paginate using `totalCount` and `totalPages`.

### 3. Cart behavior

Keep the cart locally until order placement. A cart may contain products from only one vendor. If the customer selects a product from another restaurant, ask whether to clear the existing cart. Enforce quantity `1..100` and never exceed the last known `stockQuantity`.

Collect a delivery address, latitude, longitude, and optional delivery notes. Prefer an existing saved location from `/api/v1/users/me/locations`, while allowing the customer to choose another geocoded address.

### 4. Place the order

Call once when the customer confirms the cart:

```http
POST /api/v1/marketplace/orders
Content-Type: application/json

{
  "vendorId": "<vendor-guid>",
  "items": [
    { "productId": "<product-guid>", "quantity": 2 }
  ],
  "deliveryAddress": "12 Admiralty Way, Lekki, Lagos",
  "latitude": 6.4474,
  "longitude": 3.4721,
  "notes": "Call when you arrive"
}
```

The API revalidates availability, reserves stock, snapshots product names/prices, calculates delivery fees, and returns `id` (the marketplace order ID) plus `errandId`. Persist both IDs. Use `subtotal`, `deliveryFee`, `total`, and `currency` from this response on the checkout screen.

Prevent double submission while this request is running. A validation or conflict response should keep the cart and show the API problem message. If stock changed, refresh the menu and let the customer revise the cart.

### 5. Initialize Paystack checkout

Use the returned `errandId`:

```http
POST /api/v1/errands/{errandId}/payments
Idempotency-Key: food-order-{orderId}-{stable-attempt-id}
Content-Type: application/json

{ "paymentMethod": "card" }
```

Keep the same idempotency key when retrying the same checkout attempt. Do not generate a new key because of a timeout unless the customer intentionally starts a new attempt. The response contains `id` (payment ID), `authorizationUrl`/`checkoutUrl`, provider reference, amount, and status.

Open the hosted Paystack URL in the app's secure browser/web authentication session. Never collect card details directly in the mobile app and never consider a redirect alone proof of payment.

### 6. Verify payment

After Paystack redirects back to the configured ErrandRuns deep link, close the browser and call:

```http
POST /api/v1/errands/{errandId}/payments/{paymentId}/verify
```

The backend verifies the reference, amount, currency, and Paystack status server-to-server. Only show payment success when the returned status is `Confirmed`. If the app resumes without a callback, query:

```http
GET /api/v1/errands/{errandId}/payments/{paymentId}
```

Offer a Retry verification action for pending network failures. Do not create a second order merely because verification is temporarily unavailable.

### 7. Orders and delivery tracking

List the customer's marketplace orders with:

```http
GET /api/v1/marketplace/orders?page=1&pageSize=20
```

Use the associated `errandId` for delivery status and route progress:

```http
GET /api/v1/errands/{errandId}
GET /api/v1/errands/{errandId}/tracking
```

Map errand states into customer-friendly labels: PendingPayment → Awaiting payment; PaymentConfirmed/SearchingForRunner → Finding a runner; RunnerAssigned/RunnerAccepted → Runner assigned; RunnerEnRoute/AtStop/TaskInProgress/Delivering → In delivery; AwaitingConfirmation → Confirm delivery; Completed → Delivered; Cancelled/Failed → Cancelled or failed.

When the delivery reaches `AwaitingConfirmation`, show the customer's completion-code notification and only give the code to the runner after the food is received.

## Required client behavior

- Use access-token refresh through the existing authentication layer after `401`; do not silently retry `403`.
- Parse RFC problem responses and validation errors instead of replacing them with “Couldn't reach server.”
- Distinguish offline/timeouts from API validation and conflict responses.
- Format NGN with the Nigerian locale, but retain decimal numbers internally.
- Use image placeholders when `imageUrl` is null or fails to load.
- Cancel stale menu requests when navigating between vendors.
- Add test coverage for pagination, single-vendor carts, out-of-stock responses, duplicate taps, Paystack cancellation, verification retry, and restored order state after app restart.

## Related non-marketplace unpaid errand editing

For a normal customer-created errand that has not been paid, load it with `GET /api/v1/errands/{id}` and replace its editable contents with:

```http
PUT /api/v1/errands/{id}
Content-Type: application/json

{
  "title": "Updated errand title",
  "category": "Custom",
  "scheduledFor": null,
  "stops": [
    {
      "sequence": 1,
      "type": "Pickup",
      "address": "Victoria Island, Lagos",
      "latitude": 6.4281,
      "longitude": 3.4219,
      "instructions": "Call on arrival"
    }
  ],
  "merchandiseEstimate": 5000,
  "currency": "NGN",
  "preferredProvider": null,
  "specialInstructions": null,
  "items": [],
  "packageWeightKg": 0,
  "packageKind": "None"
}
```

This endpoint is allowed only for `Draft`, `PendingEstimate`, or `PendingPayment`. It recalculates the service fee and invalidates a previous pending payment checkout. It intentionally rejects marketplace food orders because changing those outside the cart would desynchronize reserved stock and vendor order totals.
