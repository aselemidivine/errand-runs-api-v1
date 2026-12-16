# Build prompt: ErrandRuns vendor admin dashboard in Next.js

Use the following implementation brief to build the browser-based ErrandRuns Vendor Dashboard. Treat the API contracts and business rules in this document as authoritative. Do not invent mock production endpoints, bypass role authorization, calculate revenue on the client, or expose access/refresh tokens to browser JavaScript unnecessarily.

## Product goal

Build a responsive, accessible Next.js dashboard for ErrandRuns grocery stores and restaurants. A Vendor must be able to register/sign in, create and maintain one vendor profile, publish products or meals with images, control stock and availability, receive and progress customer orders, and review business performance. Customers consume the published catalog in the ErrandRuns app.

Use Next.js App Router, TypeScript with strict mode, server components for initial reads where practical, client components only for interactive tables/forms, React Hook Form plus Zod for forms, and TanStack Query for client-side mutations and cache invalidation. Put the ErrandRuns API base URL in a server-only environment variable such as `ERRANDRUNS_API_BASE_URL`; never hardcode localhost in components.

## ErrandRuns visual system

Follow the supplied ErrandRuns mobile screens and Figma design. If a shared token package is not yet available, define these semantic CSS variables once and replace their raw values when official exported Figma tokens become available:

```css
:root {
  --er-navy-950: #06152b;  /* sidebar and strongest text */
  --er-navy-800: #082f6b;  /* primary actions */
  --er-orange-500: #ff6b00; /* transactional accent and focus highlights */
  --er-orange-100: #fff0e5;
  --er-canvas: #f7f8fc;
  --er-surface: #ffffff;
  --er-border: #e4e8f0;
  --er-text: #10213d;
  --er-muted: #667085;
  --er-success: #14804a;
  --er-warning: #b54708;
  --er-danger: #d92d20;
}
```

- Use deep navy for navigation, headings, and primary controls; orange for active navigation, Add product, and important commerce highlights.
- Use white cards on the pale canvas, 12–16 px corner radii, subtle borders, restrained shadows, and generous spacing.
- Use the font exported by the ErrandRuns Figma library; until it is available, use Inter with a system sans-serif fallback.
- Use tabular numerals for currency and metrics. Format money as `NGN` with `en-NG`, but keep API values numeric.
- Meet WCAG AA contrast, show visible keyboard focus, give icon-only buttons accessible labels, and never rely on color alone for order status.
- Desktop navigation: Overview, Products, Orders, Analytics, Store settings. On smaller screens collapse it into an accessible drawer; tables must become readable cards rather than horizontal overflow where possible.

## Authentication and authorization

Vendor registration:

```http
POST /api/v1/auth/vendors/register
Content-Type: application/json

{
  "displayName": "Ada Foods",
  "email": "owner@example.com",
  "password": "StrongPass123",
  "phoneNumber": "+2348012345678"
}
```

Existing vendor login:

```http
POST /api/v1/auth/login
Content-Type: application/json

{ "emailOrPhone": "owner@example.com", "password": "StrongPass123" }
```

Only accept an authenticated account whose JWT role is `Vendor`. Use a Next.js server-side session/BFF layer with secure, `HttpOnly`, `SameSite=Lax` cookies. Proxy API calls through Route Handlers or Server Actions so browser code does not persist tokens in `localStorage`. Implement refresh-token rotation using the existing `/api/v1/auth/refresh` flow. Redirect `401` to sign-in after refresh fails; show a permission page for `403`.

## Onboarding and store profile

After first sign-in, call `GET /api/v1/vendors/me/profile`. A `404` means onboarding is incomplete; take the vendor to `/onboarding/store`.

Create the single vendor profile:

```http
POST /api/v1/vendors/me/profile

{
  "name": "Ada Foods",
  "type": "Restaurant",
  "address": "12 Admiralty Way, Lekki, Lagos",
  "latitude": 6.4474,
  "longitude": 3.4721
}
```

Supported types are `Restaurant` and `Grocery`. Use an address autocomplete/map picker and submit validated coordinates. A vendor account may own only one profile.

Read and update settings:

```http
GET /api/v1/vendors/me/profile
PUT /api/v1/vendors/me/profile
```

The update payload also contains `isActive`. Present it as “Accepting orders.” Warn before switching it off because inactive stores disappear from customer discovery.

### Branding and password security

Upload vendor branding as `multipart/form-data` using the field name `image` (JPEG, PNG, or WebP; maximum 5 MB):

```http
PUT    /api/v1/vendors/me/profile/logo
DELETE /api/v1/vendors/me/profile/logo
PUT    /api/v1/vendors/me/profile/banner
DELETE /api/v1/vendors/me/profile/banner
```

The updated profile returns `logoUrl` and `bannerUrl`. Customer clients render the same files without authentication through `GET /api/v1/marketplace/vendors/{vendorId}/logo` and `GET /api/v1/marketplace/vendors/{vendorId}/banner`. Use a square logo preview and a wide banner preview. Upload binary multipart data, never base64 JSON.

Change the signed-in vendor's password from Security settings:

```http
POST /api/v1/auth/change-password

{ "currentPassword": "OldPassword123", "newPassword": "NewPassword456" }
```

Success is `204 No Content` and other sessions are revoked. Never log password fields; clear them after submission.

## Dashboard overview

Load server-calculated metrics:

```http
GET /api/v1/vendors/me/analytics
```

Show cards for product count, available products, all orders, completed orders, and gross revenue. Render the returned `topProducts` as a compact ranked table or bar chart using product name, units sold, and revenue. Label revenue as gross product revenue; do not imply settlement or net profit.

Also load the newest orders from `GET /api/v1/vendors/me/orders?page=1&pageSize=5`. Include skeletons, empty states, and a retry action. Never derive authoritative totals by downloading every order.

## Product and meal management

List all of the signed-in vendor's products, including unavailable products:

```http
GET /api/v1/vendors/me/products?page=1&pageSize=20
```

Build search/filter UI locally only for the currently loaded page unless a server search parameter is later added. Respect `totalCount` and `totalPages`. Each row/card should show image, name, price, stock, availability, and last update time, with Edit, Replace image, Unpublish, and Delete actions.

### Create a product

Use a two-step transaction in the UI: create product metadata, then upload its image using the returned product ID.

```http
POST /api/v1/vendors/me/products
Content-Type: application/json

{
  "name": "Jollof Rice and Chicken",
  "description": "Smoky Nigerian jollof rice served with grilled chicken.",
  "price": 6500,
  "imageUrl": null,
  "stockQuantity": 25,
  "isAvailable": true,
  "department": "Meals",
  "packageDescription": "One serving",
  "etaMinMinutes": 15,
  "etaMaxMinutes": 35
}
```

Business validation:

- Name is required and at most 160 characters.
- Description is optional and at most 2,000 characters.
- Price must be greater than zero and is denominated in NGN.
- Stock cannot be negative.
- `isAvailable` can be true only when stock is greater than zero; the server automatically makes zero-stock products unavailable.
- `department` is required. Load supported values from `GET /api/v1/marketplace/departments`.
- `packageDescription` is optional, at most 100 characters, and describes values such as `500g`, `1L`, or `Pack of 4`.
- ETA values are whole minutes from 5 through 240; the maximum cannot be less than the minimum.
- Do not let the vendor type commas or currency symbols into the numeric API value.

### Upload the product image

After product creation, send `multipart/form-data`:

```http
PUT /api/v1/vendors/me/products/{productId}/image
Content-Type: multipart/form-data

image=<binary file>
```

Requirements: field name `image`; real JPEG, PNG, or WebP signature; 8 bytes to 5 MB. The backend validates file bytes rather than trusting the extension and returns the updated product with a stable `imageUrl` such as `/api/v1/marketplace/products/{productId}/image`.

Provide drag-and-drop and file-picker input, preview with an object URL, file type/size validation before upload, progress/loading state, retry, replace, and remove. Revoke local object URLs after use. Do not upload base64 inside JSON. If metadata creation succeeds but image upload fails, keep the created product and show “Product saved; image upload needs retry” rather than creating a duplicate.

Public image read and vendor removal:

```http
GET    /api/v1/marketplace/products/{productId}/image
DELETE /api/v1/vendors/me/products/{productId}/image
```

### Edit, publish, and delete

```http
PUT    /api/v1/vendors/me/products/{productId}
DELETE /api/v1/vendors/me/products/{productId}
```

The PUT request uses the same metadata body as creation. Require confirmation before permanent deletion. Prefer setting `isAvailable=false` for temporarily unavailable meals. Disable repeated submission, use optimistic UI only for reversible availability changes, and invalidate product and analytics queries after successful mutations.

## Order management

Customer marketplace orders use the same dynamic pricing engine as other ErrandRuns errands. The service fee is calculated from the vendor-to-delivery route, distance beyond the included threshold, number of stops, package weight, perishable handling, grocery/food category, Lagos traffic period, surge, and applicable discount. Vendors must display the order's server-snapshotted `deliveryFee` and `total`; they must not recalculate either value in the dashboard.

```http
GET /api/v1/vendors/me/orders?page=1&pageSize=20
PUT /api/v1/vendors/me/orders/{orderId}/status

{ "status": "Accepted" }
```

Display order ID, created time, item snapshots, quantities, subtotal, delivery fee, total, delivery address, notes, and current status. Product names and prices in an order are snapshots and must not change when the catalog changes.

Enforce the backend state machine in the UI:

```text
Placed → Accepted → Preparing → ReadyForPickup → Completed
Placed/Accepted → Cancelled

```

Show only the valid next actions. Use confirmation for Cancelled and Completed. Refresh the order after mutation and show a conflict message if another operator changed it first. The delivery itself is linked through `errandId`; do not create a second delivery from the dashboard.

### Delivery tracking

Use `GET /api/v1/vendors/me/orders/{orderId}/tracking` to combine the vendor order state with the linked errand, runner, route stops, current stop, and timestamps. Poll only while the tracking screen is visible (for example every 15â€“30 seconds), stop for terminal `Completed`/`Cancelled` orders, and show "delivery not assigned yet" when `errandId` is null. Customers use `GET /api/v1/marketplace/orders/{orderId}/tracking`.

## Top-ranked products

```http
GET /api/v1/marketplace/products/top-ranked?type=Grocery&department=Fruits%20%26%20Veggies&limit=10
```

The optional filters are `type` and `department`; `limit` is server-bounded. Ranking uses completed orders from the last 30 days: 45% unit sales, 30% completed-order count, 20% gross revenue, and 5% catalog recency. Sales inputs use logarithmic scaling so one high-volume item cannot permanently dominate. The response contains `rank`, `rankingScore`, `unitsSold`, `completedOrders`, and `revenue`, plus customer-ready store, item, price, ETA, location, image, department, and package fields. Display the returned rank; do not recalculate it on the client.

## Product promotions and price slashes

Vendors can create a scheduled price slash for any product they own:

```http
POST /api/v1/vendors/me/promotions
Content-Type: application/json

{
  "productId": "product-guid",
  "title": "Weekend price slash",
  "description": "Save on fresh tomatoes this weekend.",
  "promotionalPrice": 1500,
  "startsAt": "2026-12-11T00:00:00+01:00",
  "endsAt": "2026-12-14T00:00:00+01:00",
  "isActive": true
}
```

The promotional price must be positive and lower than the product's current regular price. The end time must be after the start time and in the future. The API returns `originalPrice`, `promotionalPrice`, `savings`, `discountPercentage`, scheduling fields, and `isCurrentlyAvailable`.

```http
GET    /api/v1/vendors/me/promotions?page=1&pageSize=20
PUT    /api/v1/vendors/me/promotions/{promotionId}
DELETE /api/v1/vendors/me/promotions/{promotionId}
```

The vendor list includes active, inactive, scheduled, and expired promotions. Editing cannot move an existing promotion to another product; create a new promotion instead. Checkout validates the active time window again and snapshots the discounted price server-side, so the dashboard or mobile client must never calculate the authoritative order discount.

## Customer-facing verification

After publishing a product, the customer app sees it through:

```http
GET /api/v1/marketplace/vendors?type=Restaurant&page=1&pageSize=20
GET /api/v1/marketplace/vendors/{vendorId}/products?page=1&pageSize=20
GET /api/v1/marketplace/products/{productId}/image
```

The dashboard should offer “Preview customer menu,” using the same public catalog response rather than rendering unsaved form state.

## API client and error rules

- Create one typed API client. Parse JSON success bodies and RFC problem/validation responses.
- Never replace a `400`, `403`, `404`, or `409` with a generic network message. Show field errors or the API's safe `title/detail`.
- Treat only fetch failures/timeouts as connectivity problems.
- Use `AbortController` for stale requests and a bounded timeout.
- Do not log tokens, uploaded image bytes, customer addresses, or full API responses containing personal data.
- Add CSRF protection to cookie-backed dashboard mutations and enforce same-origin requests in the BFF.
- Show destructive confirmations, toast success messages, and inline errors that remain visible until resolved.

## Required routes

```text
/sign-in
/register
/onboarding/store
/dashboard
/dashboard/products
/dashboard/products/new
/dashboard/products/[id]/edit
/dashboard/orders
/dashboard/orders/[id]
/dashboard/analytics
/dashboard/settings
```

## Definition of done

- A new Vendor can register, create a Restaurant or Grocery profile, add metadata, upload a valid product image, and publish stock.
- The uploaded product appears in the customer marketplace API with a working image URL.
- Vendors can edit price/stock/availability, replace/remove images, and safely delete products.
- Vendors can paginate and progress orders only through valid transitions.
- Analytics uses server responses and refreshes after relevant mutations.
- The dashboard is keyboard accessible, responsive from mobile to desktop, and follows the ErrandRuns semantic color system.
- Automated tests cover role guards, onboarding redirect, form validation, image type/size rejection, partial image-upload recovery, pagination, zero-stock behavior, order transitions, `401` refresh, `403`, `409`, and offline errors.
