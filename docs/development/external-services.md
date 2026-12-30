# External service configuration

Copy `.env.example` to `.env` for local development. Docker Compose translates the short names in that file to ASP.NET Core configuration names. A direct `dotnet run` also loads the Google Maps and IP-geolocation entries from the repository-root `.env`. The `.env` file is ignored by Git. In hosted environments, inject settings from a managed secret store instead of deploying an `.env` file.

| Capability | Initial provider | Configuration section | Intended use |
|---|---|---|---|
| Location discovery | Google Maps Platform | `GoogleMaps` | Places Autocomplete (New), Place Details (New), reverse geocoding |
| Approximate IP location | ipapi.co | `IpGeolocation` | optional city-level onboarding hint |
| Payments and payouts | Paystack | `ExternalServices:Paystack` | checkout, server verification, bank list/transfers, signed webhooks |
| User authentication | Google OpenID Connect | `GoogleAuthentication` | customer/runner registration and sign-in with a verified Google ID token |
| Email | Brevo | `ExternalServices:Brevo` | welcome emails, account security, password recovery and admin communications |
| SMS/OTP | Termii | `ExternalServices:Termii` | Nigerian SMS OTP and time-sensitive notifications |
| KYC | Smile Identity | `ExternalServices:SmileIdentity` | runner identity checks and signed callbacks |
| Private files | Azure Blob Storage | `ExternalServices:AzureBlobStorage` | KYC, prescriptions, receipts and delivery proof |
| Push | Firebase Cloud Messaging | `ExternalServices:Firebase` | runner/customer mobile notifications |
| Telemetry | OTLP-compatible collector | `ExternalServices:OpenTelemetry` | traces and metrics export |

### Firebase service account for local setup

In Firebase Console, open **Project settings → Service accounts** and choose **Generate new private key**. Save the JSON privately and use its `project_id` for `FIREBASE_PROJECT_ID`. This PowerShell command reads the downloaded file and assigns its Base64 value to the current server shell without printing it.

```powershell
$env:FIREBASE_SERVICE_ACCOUNT_JSON_BASE64 = [Convert]::ToBase64String(
    [IO.File]::ReadAllBytes('C:\private\firebase-adminsdk.json'))
```

Base64 preserves the private key in a single line. Treat it as a server secret. `FIREBASE_ENABLED`, `FIREBASE_PROJECT_ID`, and `FIREBASE_SERVICE_ACCOUNT_JSON_BASE64` are bound to the API configuration. The FCM sender and mobile device registration still need to be wired up before this results in push delivery. [Firebase Admin setup](https://firebase.google.com/docs/admin/setup)

### Brevo email delivery

Set `BREVO_ENABLED=true` and `BREVO_FROM_EMAIL` to a sender approved in your Brevo account. `BREVO_FROM_NAME` controls the display name. Choose one transport and restart the API after changing settings.

- `BREVO_TRANSPORT=api` uses `BREVO_API_KEY` to send through the Brevo transactional email API. [Brevo API setup](https://developers.brevo.com/docs/send-a-transactional-email)
- `BREVO_TRANSPORT=smtp` uses the SMTP login in `BREVO_SMTP_USERNAME` and the SMTP password from `BREVO_SMTP_KEY`. Keep `BREVO_SMTP_HOST=smtp-relay.brevo.com` and start with `BREVO_SMTP_PORT=587`. This implementation requires STARTTLS and also supports port `2525`. [Brevo SMTP credentials](https://help.brevo.com/hc/en-us/articles/7924908994450-Send-transactional-emails-using-Brevo-SMTP)

The email headers use the bundled transparent logo beside the ErrandRuns wordmark. Set `BREVO_LOGO_URL` to a public HTTPS URL to use a hosted logo instead. The API serves the same logo at `/api/v1/branding/email-logo.png`. Both transports send the branded HTML and plain-text versions.

The admin communications endpoint sends to the selected accounts. With Brevo enabled, `POST /api/v1/auth/forgot-password` sends the reset token to the account email and returns `202`. A dispatch uses one transport throughout.

#### Account email verification

Use a signed-in account's bearer token for these endpoints. The API sends codes to the address on that account.

| Endpoint | Request | Success |
| --- | --- | --- |
| `POST /api/v1/auth/email-verification/request` | No body | `202` with `status: "sent"`, `message`, `maskedEmail`, `retryAfterSeconds`, and `expiresAt` |
| `POST /api/v1/auth/email-verification/resend` | No body | `202` with the same fields and `status: "resent"` |
| `POST /api/v1/auth/email-verification/verify` | `{"code":"012345"}` | `204` and the account's email is verified |

Display the response's `message` as written and enable resend when `retryAfterSeconds` reaches zero. An early resend returns `429` with `code: "email_verification_cooldown"`, user-facing `detail`, `retryAfterSeconds`, and a matching `Retry-After` header. Codes expire in 10 minutes and are invalidated by a successful resend. Invalid or expired codes return `400`. An already verified account receives `204` without another email. Read `GET /api/v1/auth/me` to refresh the `emailConfirmed` field.
All integrations are disabled by default. Set the provider's `Enabled` value to `true` only after supplying its required credentials. Startup validation rejects enabled but incomplete configurations.

For Google sign-in, create a separate OAuth client in Google Cloud for every platform you ship. Configure the consent screen and request only `openid`, `email`, and `profile`. Put the resulting client IDs—not client secrets—in the backend configuration:

```text
GOOGLE_AUTH_ENABLED=true
GOOGLE_OAUTH_CLIENT_IDS=android-client.apps.googleusercontent.com,ios-client.apps.googleusercontent.com,web-client.apps.googleusercontent.com
```

The mobile client obtains an ID token from Google and posts it with the intended immutable ErrandRuns role to `/api/v1/auth/google`. Production traffic must use HTTPS.

ASP.NET Core maps double underscores in environment variable names to nested configuration. For example:

```text
ExternalServices__Paystack__SecretKey
```

maps to:

```text
ExternalServices:Paystack:SecretKey
```

The shorter names in `.env.example` are translated to these ASP.NET Core names by `docker-compose.yml`. For direct local execution, the API maps `GOOGLE_MAPS_SERVER_API_KEY` to `GoogleMaps:ServerApiKey`; the legacy `GOOGLE_MAPS_API_KEY` name is accepted temporarily for compatibility. Real process environment variables using double underscores take precedence over `.env` values.

## Secret-handling rules

- Paystack secret keys, webhook secrets, Brevo API and SMTP keys, Termii/Google/KYC keys, storage connection strings, Firebase service accounts, OTLP authorization headers and JWT signing keys are server-only.
- A Paystack public key may be shared with an approved client, but it must still be environment-specific.
- Restrict Google credentials to the required APIs, server identity/IP and separate development/staging/production projects.
- Never log configuration objects, provider request authorization headers, OTPs, webhook signatures or service-account JSON.
- Rotate a secret immediately if it is committed, pasted into logs or shared outside the authorized team.
- Production should use Azure Key Vault, AWS Secrets Manager, Google Secret Manager or the deployment platform's equivalent.

The phone-verification slice implements Termii SMS delivery through the transactional `dnd` route. In Development with Termii disabled, the request endpoint returns `developmentCode` so the complete OTP flow can be exercised without sending SMS. Paystack runner payouts and Google-powered location discovery are also implemented. The remaining provider sections currently bind and validate configuration but do not by themselves claim a complete email, KYC, storage, or push workflow.

Set `TERMII_BASE_URL` to the regulatory base URL displayed in the Termii dashboard. Production OTP delivery also requires an approved sender ID and an activated DND/transactional route.

## Google-powered location discovery

Enable these APIs in the server's Google Cloud project and attach billing:

- Places API (New), for Autocomplete (New) and Place Details (New).
- Geocoding API, for reverse geocoding through the current v4 endpoint.

Configure a server-only key through secrets or environment variables:

```text
GoogleMaps__Enabled=true
GoogleMaps__ServerApiKey=replace-with-a-restricted-server-key
```

For a repository-root `.env` used with `dotnet run`, use the short equivalents:

```text
GOOGLE_MAPS_ENABLED=true
GOOGLE_MAPS_SERVER_API_KEY=replace-with-a-restricted-server-key
```

Restart the API after changing either form; configuration is read at startup.

Restrict the key to those two APIs and to the production server identity or egress IP. Do not put it in a mobile build, response, query string, source-controlled settings file, or client-side Google SDK configuration. The backend transmits it to Google in `X-Goog-Api-Key` headers and uses field masks to limit returned and billable Place fields.

The client should create a URL-safe session token (a UUID without braces is suitable), reuse it for a sequence of autocomplete calls, then send the same token once to the selected place-details request. Start a new token after selection or abandonment.

Autocomplete is restricted to Nigeria and biased toward a 50 km circle around Lagos. A bias improves ranking but does not further restrict the already Nigerian result set. All location-search endpoints require a JWT; the group permits 60 calls per authenticated user or resolved client IP each minute.

Reverse geocoding ranks street addresses above premises, routes, and broad administrative results. The mobile app must still show the returned address to the user for confirmation before saving it.

## Approximate IP location and trusted proxies

IP lookup is disabled by default. Enable the configured provider with:

```text
IpGeolocation__Enabled=true
IpGeolocation__Provider=IpApiCo
```

The API returns only latitude, longitude, city, region, country, and `approximate: true`; it never returns the request IP and must never be used as a confirmed delivery address.

When deployed behind a reverse proxy, list only that proxy's IP addresses under `ForwardedHeaders:KnownProxies`. `X-Forwarded-For` from any other sender is ignored. Keep `ForwardLimit` equal to the number of trusted proxy hops (the default is one):

```json
{
  "ForwardedHeaders": {
    "ForwardLimit": 1,
    "KnownProxies": ["10.0.0.10"]
  }
}
```
