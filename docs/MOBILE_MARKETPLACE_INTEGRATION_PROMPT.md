# Mobile implementation prompt: ErrandRuns vendor stores, products, meals, and checkout

Use this prompt when implementing the customer vendor-store experience in the ErrandRuns mobile app.

## Objective

Build a production-quality marketplace flow using the existing ErrandRuns API. A signed-in Customer must be able to browse Grocery and Restaurant vendors, view available products or meals, discover top-ranked products, maintain a local cart for one vendor, place an order, pay through Paystack, and follow the resulting delivery errand.

Do not invent endpoints or calculate authoritative prices on the device. Display client-side cart estimates for convenience, but treat the order response and payment response as authoritative. All authenticated calls use `Authorization: Bearer <accessToken>` and the configured `EXPO_PUBLIC_API_BASE_URL`.

## API conventions

- Base URL: `${EXPO_PUBLIC_API_BASE_URL}`; examples below show only the path.
- Send `Authorization: Bearer <accessToken>` on every JSON marketplace request.
- Send `Accept: application/json` and `Content-Type: application/json` when a request has a JSON body.
- API image fields are normally relative paths. Resolve them with `new URL(imageUrl, EXPO_PUBLIC_API_BASE_URL)`; never prepend the base URL twice.
- Pagination is one-based. Respect `page`, `pageSize`, `totalCount`, and `totalPages`; do not infer that an empty page means the whole catalog is empty.
- Money values are numeric decimals in NGN. Format with `Intl.NumberFormat("en-NG", { style: "currency", currency: "NGN" })` only for display.
- Treat the server's order totals, status, availability, and ranking as authoritative.

## Screens and API flow

### 1. Store discovery

Call:

```http
GET /api/v1/marketplace/vendors?type=Grocery&page=1&pageSize=20
GET /api/v1/marketplace/vendors?type=Restaurant&page=1&pageSize=20
```

`type` is optional and accepts `Grocery` or `Restaurant`. Render `items`, support pagination, pull-to-refresh, loading/empty/error states, and do not show inactive vendors. A store contains:

```json
{
  "id": "vendor-guid",
  "name": "SPAR Market",
  "type": "Grocery",
  "address": "Lekki, Lagos",
  "latitude": 6.4474,
  "longitude": 3.4721,
  "isActive": true,
  "logoUrl": "/api/v1/marketplace/vendors/vendor-guid/logo",
  "bannerUrl": "/api/v1/marketplace/vendors/vendor-guid/banner"
}
```

Use the logo in store cards and the banner on the store-detail header. Both URLs are nullable; render branded placeholders when absent. The public image endpoints are:

```http
GET /api/v1/marketplace/vendors/{vendorId}/logo
GET /api/v1/marketplace/vendors/{vendorId}/banner
```

### 2. Departments and product discovery

Load the server-supported filters:

```http
GET /api/v1/marketplace/departments
```

The response is a string array containing values such as `Fruits & Veggies`, `Meat, Poultry, and Fish`, `Milk & Dairy`, `Bakery`, `Meals`, and `Fast Food`. Use these exact strings in filters.

For a home-screen or discovery carousel, call:

```http
GET /api/v1/marketplace/products/top-ranked?type=Grocery&department=Fruits%20%26%20Veggies&limit=10
```

`type` and `department` are optional. Each result already contains customer-ready fields including `rank`, `id`, `storeId`, `store`, `item`, `price`, `currency`, `eta`, `location`, `imageUrl`, `department`, `packageDescription`, `rankingScore`, `unitsSold`, `completedOrders`, and `revenue`. Display the returned order and rank; never recalculate ranking on the device.

Ranking is based on the previous 30 days of completed orders: 45% unit sales, 30% completed-order count, 20% gross revenue, and 5% catalog recency, with logarithmic scaling to reduce domination by a single high-volume product.

### 3. Store catalog

When a restaurant is selected, call:

```http
GET /api/v1/marketplace/vendors/{vendorId}/products?page=1&pageSize=20
```

Each item contains:

```json
{
  "id": "product-guid",
  "vendorId": "vendor-guid",
  "name": "Fresh Vine Tomatoes",
  "description": "Fresh locally sourced tomatoes",
  "price": 1850,
  "currency": "NGN",
  "imageUrl": "/api/v1/marketplace/products/product-guid/image",
  "stockQuantity": 30,
  "isAvailable": true,
  "updatedAt": "2026-12-08T09:00:00Z",
  "department": "Fruits & Veggies",
  "packageDescription": "500g",
  "etaMinMinutes": 15,
  "etaMaxMinutes": 30
}
```

Disable Add to cart when `isAvailable` is false or `stockQuantity` is zero. Display `packageDescription` beside the name and show ETA as `etaMinMinutes–etaMaxMinutes min`. Paginate using `totalCount` and `totalPages`. Load a product image through `GET /api/v1/marketplace/products/{productId}/image`; use a placeholder when `imageUrl` is null or the request returns `404`.

### 4. Cart behavior

Keep the cart locally until order placement. A cart may contain products from only one vendor. If the customer selects a product from another store, ask whether to clear the existing cart. Enforce quantity `1..100` and never exceed the last known `stockQuantity`. Store product IDs and quantities as the checkout payload; names, images, and displayed prices are only cached UI data.

### Promotions and price slashes

Load the selected store's currently active offers:

```http
GET /api/v1/marketplace/vendors/{vendorId}/promotions?page=1&pageSize=20
```

Each promotion includes `productId`, `originalPrice`, `promotionalPrice`, `savings`, `discountPercentage`, `startsAt`, `endsAt`, `isCurrentlyAvailable`, and product image/name fields. Join promotions to catalog cards by `productId`; show the original price with a strikethrough and emphasize `promotionalPrice`. Do not submit a promotion ID during checkout. Submit the normal product ID and quantity—the backend rechecks the promotion window and writes the correct effective unit price into the order snapshot. If an offer expires between cart and checkout, accept the order response as authoritative and require the customer to review changed totals before payment.

### Customer wishlist

```http
POST   /api/v1/marketplace/wishlist/{productId}
GET    /api/v1/marketplace/wishlist?page=1&pageSize=20
DELETE /api/v1/marketplace/wishlist/{productId}
```

POST is idempotent: tapping the heart repeatedly does not create duplicates. The paged wishlist response includes vendor and product details, availability, stock, original/effective prices, savings, image, department, package description, ETA, and current promotion fields. DELETE returns `204`; remove the item optimistically but restore it if the request fails. A wishlisted product may later become unavailable or its vendor may close, so use `isAvailable` to disable Add to cart without silently deleting the saved item.

Collect a delivery address, latitude, longitude, and optional delivery notes. Prefer an existing saved location from `/api/v1/users/me/locations`, while allowing the customer to choose another geocoded address.

### 5. Place the order

Before creating the order, request the authoritative cart and platform-delivery estimate:

```http
POST /api/v1/marketplace/orders/estimate
Content-Type: application/json
```

Send the same body documented below for order creation. This endpoint does not reserve stock. It returns `merchandise`, `serviceFee`, `total`, `items`, and a `breakdown` containing base fee, route distance, distance fee, stop fee, weight fee, perishable handling fee, category multiplier, Lagos traffic multiplier, surge multiplier, discount, and final total. Display the merchandise subtotal, platform/delivery fee, and grand total as separate rows. Treat the result as an estimate until order creation because stock, promotions, traffic period, or prices may change.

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

All line items must belong to the same selected vendor, product IDs must be unique, an order may contain 1–50 distinct products, and each quantity must be 1–100. The API revalidates the vendor and products, reserves stock, snapshots product names/prices, calculates delivery fees, creates the delivery errand, and returns `201 Created` with:

```json
{
  "id": "marketplace-order-guid",
  "vendorId": "vendor-guid",
  "customerId": "customer-guid",
  "errandId": "delivery-errand-guid",
  "deliveryAddress": "12 Admiralty Way, Lekki, Lagos",
  "subtotal": 3700,
  "deliveryFee": 1500,
  "total": 5200,
  "currency": "NGN",
  "notes": "Call when you arrive",
  "status": "Placed",
  "items": [
    {
      "productId": "product-guid",
      "productName": "Fresh Vine Tomatoes",
      "quantity": 2,
      "unitPrice": 1850,
      "total": 3700
    }
  ],
  "createdAt": "2026-12-08T09:05:00Z"
}
```

Persist both `id` and `errandId`. Replace all locally estimated totals with `subtotal`, `deliveryFee`, `total`, and `currency` from this response.

### Update an unpaid marketplace order

Customers may replace the cart, delivery address/coordinates, and notes while the vendor order is still `Placed` and its linked errand is still `PendingPayment`:

```http
PUT /api/v1/marketplace/orders/{orderId}
Content-Type: application/json

{
  "vendorId": "vendor-guid",
  "items": [
    { "productId": "product-guid", "quantity": 3 }
  ],
  "deliveryAddress": "20 Admiralty Way, Lekki, Lagos",
  "latitude": 6.4432,
  "longitude": 3.4701,
  "notes": "Use the side entrance"
}
```

The vendor cannot be changed. The backend atomically returns previously reserved quantities to stock, validates and reserves the replacement cart, reapplies active promotions, recalculates the route-based platform fee, replaces the linked errand route/items, and invalidates any previous pending checkout. After a successful update, discard the old `paymentId`, checkout URL, provider reference, and idempotency key. Show the returned totals and require the customer to start a fresh checkout. Updates are rejected after payment confirmation or vendor acceptance.

Prevent double submission while this request is running. A validation or conflict response should keep the cart and show the API problem message. If stock changed, refresh the menu and let the customer revise the cart.

### 6. Initialize Paystack checkout

Use the returned `errandId`:

```http
POST /api/v1/errands/{errandId}/payments
Idempotency-Key: food-order-{orderId}-{stable-attempt-id}
Content-Type: application/json

{ "paymentMethod": "card" }
```

Keep the same idempotency key when retrying the same checkout attempt. Do not generate a new key because of a timeout unless the customer intentionally starts a new attempt. The response contains `id` (payment ID), `authorizationUrl`/`checkoutUrl`, provider reference, amount, and status.

Open the hosted Paystack URL in the app's secure browser/web authentication session. Never collect card details directly in the mobile app and never consider a redirect alone proof of payment.

### 7. Verify payment

After Paystack redirects back to the configured ErrandRuns deep link, close the browser and call:

```http
POST /api/v1/errands/{errandId}/payments/{paymentId}/verify
```

The backend verifies the reference, amount, currency, and Paystack status server-to-server. Only show payment success when the returned status is `Confirmed`. If the app resumes without a callback, query:

```http
GET /api/v1/errands/{errandId}/payments/{paymentId}
```

Offer a Retry verification action for pending network failures. Do not create a second order merely because verification is temporarily unavailable.

### 8. Orders and delivery tracking

List the customer's marketplace orders with:

```http
GET /api/v1/marketplace/orders?page=1&pageSize=20
```

For the combined marketplace and delivery state, call:

```http
GET /api/v1/marketplace/orders/{orderId}/tracking
```

The response contains `orderId`, `orderStatus`, `errandId`, `errandStatus`, `completedStops`, `totalStops`, `currentStop`, `runnerId`, and `updatedAt`. Use it as the primary order-tracking response. Poll only while the tracking screen is visible, approximately every 15–30 seconds, and stop polling terminal completed or cancelled orders. The detailed errand endpoints remain available when the full route model is needed:

```http
GET /api/v1/errands/{errandId}
GET /api/v1/errands/{errandId}/tracking
```

Vendor order statuses are `Placed`, `Accepted`, `Preparing`, `ReadyForPickup`, `Completed`, and `Cancelled`. Present these separately from the delivery errand status so the customer can distinguish food preparation from runner delivery.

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

## Error mapping

- `400`: invalid address, coordinates, quantities, mixed-vendor cart, or unavailable business operation. Keep the cart and show the API `title`/`detail` plus field validation errors.
- `401`: refresh the access token once; if refresh fails, return to sign-in without deleting the local cart.
- `403`: the account is not authorized as a Customer. Do not retry automatically.
- `404`: the store, product, order, or image no longer exists. Refresh the affected catalog/order.
- `409`: stock, status, payment, or another concurrent business state changed. Refresh server state and let the customer review before retrying.
- `429`: respect `Retry-After` and temporarily disable repeated checkout attempts.
- `5xx`: show a retryable server message and preserve cart/order IDs.
- Fetch timeout, DNS failure, or offline state: show a connection message. Never label an HTTP validation response as “Couldn't reach the server.”

## Recommended mobile route structure

```text
/marketplace                         Store discovery and top products
/marketplace/stores/[vendorId]       Vendor header, departments, catalog
/marketplace/cart                    Single-vendor cart
/marketplace/checkout                Address, server order creation, totals
/marketplace/payment                 Paystack browser and verification state
/marketplace/orders                  Paginated customer orders
/marketplace/orders/[orderId]        Preparation and delivery tracking
```

## Acceptance criteria

- Customers can browse Grocery and Restaurant vendors with working logo/banner fallbacks.
- Catalog cards show the correct department, package size, price, availability, stock, image, and ETA.
- The cart cannot mix vendors or submit duplicate product IDs.
- Checkout uses the server-created marketplace order and its linked `errandId`; it does not create a separate delivery.
- Payment success appears only after backend verification returns `Confirmed`.
- Restarting the app restores pending payment/order identifiers and resumes status checks without creating a duplicate order.
- Customers can distinguish vendor preparation status from runner delivery status and see terminal completion correctly.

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
