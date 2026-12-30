using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

using ErrandRuns.Application;
using ErrandRuns.Api;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Domain.Security;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using ErrandRuns.Infrastructure.Configuration;
using ErrandRuns.Infrastructure.Identity;
using ErrandRuns.Infrastructure.Payments;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

using Serilog;

// Create the application builder and configure Serilog for structured logging.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddScoped<AccountEmailNotifications>();
if (!builder.Environment.IsEnvironment("Testing"))
    builder.Configuration.LoadLocalDotEnv(builder.Environment.ContentRootPath);

builder.Host.UseSerilog(
    (context, logger) =>
        logger
            .ReadFrom.Configuration(context.Configuration)
            .Enrich.FromLogContext()
            .WriteTo.Console());

// Test hosts must never inherit a developer's local SQL/.env configuration.
var databaseProvider = builder.Environment.IsEnvironment("Testing")
    ? "InMemory"
    : builder.Configuration["Database:Provider"] ?? "SqlServer";

// Read JWT configuration and ensure a sufficiently strong signing key exists.
var jwt = builder.Configuration.GetSection("Jwt");

var signingKey =
    jwt["SigningKey"]
    ?? throw new InvalidOperationException("Jwt:SigningKey is required.");

if (Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    throw new InvalidOperationException(
        "JWT key must contain at least 32 bytes.");
}

if (databaseProvider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
{
    // This provider is only for local API exploration. It has no persistence,
    // does not run migrations, and must never be selected outside Development.
    if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
        throw new InvalidOperationException("The in-memory database is only allowed in Development.");

    builder.Services.AddDbContext<ErrandRunsDbContext>(options => options.UseInMemoryDatabase("ErrandRuns"));
}
else
{
    var connection = builder.Configuration.GetConnectionString("SqlServer")
        ?? throw new InvalidOperationException("ConnectionStrings:SqlServer is required.");
    builder.Services.AddDbContext<ErrandRunsDbContext>(options => options.UseSqlServer(connection));
}

// Register external service configuration.
builder.Services.AddExternalServiceConfiguration(builder.Configuration);

// Configure ASP.NET Core Identity.
// Identity handles password hashing, credentials, and roles.
// Runner operational state remains in the domain RunnerProfile.
builder.Services
    .AddIdentityCore<ApplicationUser>(options =>
    {
        options.User.RequireUniqueEmail = true;

        options.Password.RequiredLength = 8;
        options.Password.RequireDigit = true;
        options.Password.RequireLowercase = true;
        options.Password.RequireUppercase = true;
        options.Password.RequireNonAlphanumeric = false;
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<ErrandRunsDbContext>()
    .AddDefaultTokenProviders();

// Register application and domain services using dependency injection.
builder.Services.AddScoped<IErrandRepository, ErrandRepository>();
builder.Services.AddScoped<IRunnerRepository, RunnerRepository>();
builder.Services.AddScoped<IRunnerVerificationRepository, RunnerVerificationRepository>();
builder.Services.AddScoped<IPrivateDocumentStorage, LocalPrivateDocumentStorage>();
builder.Services.AddScoped<IRunnerFinanceRepository, RunnerFinanceRepository>();
builder.Services.AddScoped<IPaymentRepository, PaymentRepository>();
builder.Services.AddScoped<IUserPreferenceRepository, UserPreferenceRepository>();
builder.Services.AddScoped<ICommunicationRepository, CommunicationRepository>();
builder.Services.AddScoped<IReviewRepository, ReviewRepository>();
builder.Services.AddScoped<IVendorMarketplaceRepository, VendorMarketplaceRepository>();
builder.Services.AddScoped<IMarketplaceEngagementRepository, MarketplaceEngagementRepository>();
builder.Services.AddScoped<IdentityAuthenticationService>();
builder.Services.AddScoped<IAuthenticationService>(services => services.GetRequiredService<IdentityAuthenticationService>());
builder.Services.AddSingleton<IGoogleIdentityVerifier, GoogleIdentityVerifier>();
builder.Services.AddScoped<ErrandService>();
builder.Services.AddScoped<RunnerService>();
builder.Services.AddScoped<RunnerVerificationService>();
builder.Services.AddScoped<RunnerOfferService>();
builder.Services.AddScoped<CustomerRunnerDiscoveryService>();
builder.Services.AddScoped<RunnerFinanceService>();
builder.Services.AddScoped<VendorWithdrawalService>();
builder.Services.AddScoped<CustomerPaymentService>();
builder.Services.AddScoped<NotificationService>();
builder.Services.AddScoped<INotificationPublisher>(provider=>provider.GetRequiredService<NotificationService>());
builder.Services.AddScoped<MessagingService>();
builder.Services.AddScoped<VoiceCallService>();
builder.Services.AddScoped<UserPreferenceService>();
builder.Services.AddScoped<ReviewService>();
builder.Services.AddScoped<LocationDiscoveryService>();
builder.Services.AddScoped<VendorMarketplaceService>();
builder.Services.AddScoped<MarketplaceEngagementService>();
builder.Services.AddSingleton<IRealtimeCommunications, SignalRCommunications>();
builder.Services.AddScoped<IRunnerMatchingService, RunnerMatchingService>();
builder.Services.AddSingleton(new RunnerCompensationPolicy(
    builder.Configuration.GetValue<decimal?>("RunnerPayments:RunnerPercent") ?? 80m,
    builder.Configuration.GetValue<decimal?>("RunnerPayments:PayoutFee") ?? 50m));

var paystackEnabled = builder.Configuration.GetValue<bool>("ExternalServices:Paystack:Enabled");
if (paystackEnabled)
{
    builder.Services.AddScoped<IPaymentGateway, PaystackPaymentGateway>();
    builder.Services.AddScoped<IPayoutGateway, PaystackPayoutGateway>();
    builder.Services.AddScoped<IVendorTransferGateway, PaystackPayoutGateway>();
}
else if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddScoped<IPaymentGateway, DevelopmentPaymentGateway>();
    builder.Services.AddScoped<IPayoutGateway, DevelopmentPayoutGateway>();
    builder.Services.AddScoped<IVendorTransferGateway, DevelopmentPayoutGateway>();
}
else
{
    builder.Services.AddScoped<IPaymentGateway, UnavailablePaymentGateway>();
    builder.Services.AddScoped<IPayoutGateway, UnavailablePayoutGateway>();
    builder.Services.AddScoped<IVendorTransferGateway, UnavailablePayoutGateway>();
}

var termiiEnabled = builder.Configuration.GetValue<bool>("ExternalServices:Termii:Enabled");
if (termiiEnabled) builder.Services.AddScoped<IPhoneOtpSender, TermiiPhoneOtpSender>();
else if (builder.Environment.IsDevelopment() || builder.Environment.IsEnvironment("Testing")) builder.Services.AddScoped<IPhoneOtpSender, DevelopmentPhoneOtpSender>();
else builder.Services.AddScoped<IPhoneOtpSender, UnavailablePhoneOtpSender>();

// Pricing and clock services are stateless, so they can be registered as singletons.
builder.Services.AddSingleton<IPricingService, PricingService>();
builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton<ICompletionCodeProtector, CompletionCodeProtector>();

// Register JWT token generation and access to the current HTTP request.
builder.Services.AddScoped<JwtTokenIssuer>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();

// Configure JWT bearer authentication.
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Keep claim names predictable across framework versions.
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new()
        {
            ValidateIssuer = true,
            ValidIssuer = jwt["Issuer"],

            ValidateAudience = true,
            ValidAudience = jwt["Audience"],

            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(signingKey)),

            ValidateLifetime = true,

            NameClaimType = JwtRegisteredClaimNames.Name,
            RoleClaimType = "role",

            // Allow a small amount of clock difference between systems.
            ClockSkew = TimeSpan.FromSeconds(30)
        };
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var subject = context.Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub);
                var session = context.Principal?.FindFirstValue("sid");
                if (!Guid.TryParse(subject, out var userId) || !Guid.TryParse(session, out var sessionId))
                {
                    context.Fail("Account or session claim is missing.");
                    return;
                }

                var db = context.HttpContext.RequestServices.GetRequiredService<ErrandRunsDbContext>();
                var now = DateTimeOffset.UtcNow;
                var active = await db.AccountSessions.AnyAsync(x => x.Id == sessionId && x.UserId == userId &&
                    x.RevokedAt == null && x.ExpiresAt > now && db.Users.Any(user => user.Id == userId && !user.IsDisabled &&
                        (user.LastDisabledAt == null || x.CreatedAt > user.LastDisabledAt)),
                    context.HttpContext.RequestAborted);
                if (!active) context.Fail("Account or session is inactive.");
            },
            OnMessageReceived = context =>
            {
                var token = context.Request.Query["access_token"];
                if (!string.IsNullOrEmpty(token) && context.HttpContext.Request.Path.StartsWithSegments("/hubs/communications"))
                    context.Token = token;
                return Task.CompletedTask;
            }
        };
    });

// Enable authorization policies and common API infrastructure.
builder.Services.AddAuthorization(options =>
{
    foreach (var permission in AdminPermissions.All)
        options.AddPolicy(permission, policy => policy.RequireClaim("permission", permission));
});
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR();
builder.Services.Configure<FormOptions>(options =>
    options.MultipartBodyLengthLimit = VerificationDocumentValidator.MaximumFileBytes + 64 * 1024);

// Register OpenAPI and Swagger services.
builder.Services.AddOpenApi();
builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc(
        "v1",
        new OpenApiInfo
        {
            Title = "ErrandRuns API",
            Version = "v1",
            Description =
                "Customer and runner accounts, authentication, and multi-stop errand execution."
        });

    options.AddSecurityDefinition(
        "Bearer",
        new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description =
                "Paste only the accessToken returned by login or registration. " +
                "Do not include the 'Bearer ' prefix; Swagger adds it automatically."
        });

    options.AddSecurityRequirement(
        document =>
            new OpenApiSecurityRequirement
            {
                [
                    new OpenApiSecuritySchemeReference(
                        "Bearer",
                        document,
                        string.Empty)
                ] = []
            });
});

// Configure health checks for application and database availability.
builder.Services
    .AddHealthChecks()
    .AddDbContextCheck<ErrandRunsDbContext>();

// Protect sensitive endpoints with a fixed-window rate limiter.
builder.Services.AddRateLimiter(
    options =>
    {
        options.OnRejected = async (context, cancellationToken) =>
        {
            context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                context.HttpContext.Response.Headers.RetryAfter =
                    Math.Ceiling(retryAfter.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture);

            await Results.Problem(
                    statusCode: StatusCodes.Status429TooManyRequests,
                    title: "Too many requests",
                    detail: "The request rate limit was exceeded. Try again later.",
                    extensions: new Dictionary<string, object?>
                    {
                        ["traceId"] = context.HttpContext.TraceIdentifier
                    })
                .ExecuteAsync(context.HttpContext);
        };

        options.AddFixedWindowLimiter(
            "sensitive",
            limiter =>
            {
                limiter.PermitLimit = 10;
                limiter.Window = TimeSpan.FromMinutes(1);
                limiter.QueueLimit = 0;
            });

        foreach (var name in new[] { "email-verification-send", "email-verification-verify" })
            options.AddPolicy(name, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 10,
                    Window = TimeSpan.FromMinutes(10),
                    QueueLimit = 0
                }));

        // Dashboard page and thumbnail requests each validate the caller's session.
        // Keep those authenticated reads out of the shared sign-in and mutation budget.
        options.AddPolicy("account-read", context =>
        {
            var subject = context.User.FindFirstValue(JwtRegisteredClaimNames.Sub);
            var key = subject is null
                ? $"ip:{context.Connection.RemoteIpAddress}"
                : $"user:{subject}";
            return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = subject is null ? 10 : 600,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
        });

        options.AddPolicy(
            "location-search",
            context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirstValue(JwtRegisteredClaimNames.Sub)
                ?? context.Connection.RemoteIpAddress?.ToString()
                ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 60,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                    AutoReplenishment = true
                }));
    });

// Forwarded headers are honored only from explicitly configured proxies. This
// lets RemoteIpAddress represent the client without trusting spoofed headers.
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = Math.Clamp(
        builder.Configuration.GetValue<int?>("ForwardedHeaders:ForwardLimit") ?? 1,
        1,
        5);

    foreach (var configuredProxy in builder.Configuration
                 .GetSection("ForwardedHeaders:KnownProxies")
                 .Get<string[]>() ?? [])
    {
        if (IPAddress.TryParse(configuredProxy, out var proxy))
            options.KnownProxies.Add(proxy);
    }
});

// Configure CORS using origins defined in application configuration.
var origins =
    builder.Configuration
        .GetSection("Cors:AllowedOrigins")
        .Get<string[]>()
    ?? [];

builder.Services.AddCors(
    options =>
        options.AddDefaultPolicy(
            policy =>
                policy
                    .WithOrigins(origins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()));

// Build the application.
var app = builder.Build();

app.UseForwardedHeaders();

// Convert unhandled exceptions into consistent HTTP ProblemDetails responses.
app.UseExceptionHandler(
    errors =>
        errors.Run(
            async context =>
            {
                var error =
                    context.Features
                        .Get<IExceptionHandlerFeature>()
                        ?.Error;

                var problem = ApiErrorMapper.Map(error);
                var status = problem.Status;

                if (status == 500)
                    Log.Error(error, "Unhandled API exception. TraceId: {TraceId}", context.TraceIdentifier);

                context.Response.StatusCode = status;

                await Results
                    .Problem(
                        statusCode: status,
                        title: problem.Title,
                        detail: status == 500
                            ? (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing") ? error?.Message : null)
                            : problem.Detail,
                        extensions: new Dictionary<string, object?>
                        {
                            ["code"] = problem.Code,
                            ["errors"] = problem.Errors,
                            ["traceId"] = context.TraceIdentifier
                        })
                    .ExecuteAsync(context);
            }));

// Add security-related HTTP response headers.
app.Use(
    async (context, next) =>
    {
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Frame-Options"] = "DENY";

        await next();
    });

// Configure the HTTP request middleware pipeline.
// Local development uses the HTTP-only launch profile. Production should
// terminate TLS at the host or reverse proxy and redirect HTTP requests.
if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
    app.UseHttpsRedirection();
app.UseCors();
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

AdminEndpoints.Map(app);
app.MapHub<CommunicationsHub>("/hubs/communications");

// Configure development-only features.
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    // Docker enables this development-only switch after SQL Server is healthy.
    // Production deployments should apply reviewed migrations through the release pipeline.
    if (databaseProvider.Equals("SqlServer", StringComparison.OrdinalIgnoreCase)
        && builder.Configuration.GetValue<bool>("Database:ApplyMigrations"))
    {
        await using var scope = app.Services.CreateAsyncScope();

        await scope
            .ServiceProvider
            .GetRequiredService<ErrandRunsDbContext>()
            .Database
            .MigrateAsync();
    }

    if (app.Environment.IsDevelopment() &&
        !databaseProvider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
    {
        await DevelopmentTestRunnerSeeder.VerifyConfiguredRunners(
            app.Services, builder.Configuration, Log.Logger);
    }

    // Enable OpenAPI and Swagger documentation during development.
    app.MapOpenApi();
    app.UseSwagger();

    app.UseSwaggerUI(
        options =>
        {
            options.SwaggerEndpoint(
                "/swagger/v1/swagger.json",
                "ErrandRuns API v1");

            options.DocumentTitle = "ErrandRuns API documentation";
        });
}

if (!databaseProvider.Equals("InMemory", StringComparison.OrdinalIgnoreCase))
{
    await using var roleScope = app.Services.CreateAsyncScope();
    await AdminPermissions.SeedRoles(roleScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
}

// Health endpoint used to determine whether the API process is alive.
app.MapHealthChecks(
        "/health/live",
        new()
        {
            Predicate = _ => false
        })
    .WithTags("Health")
    .WithSummary("Liveness probe")
    .WithDescription(
        "Returns success when the API process is running.")
    .AllowAnonymous();

// Health endpoint used to determine whether the API and database are ready.
app.MapHealthChecks("/health/ready")
    .WithTags("Health")
    .WithSummary("Readiness probe")
    .WithDescription(
        "Returns success only when the API and SQL Server are ready.")
    .AllowAnonymous();

// Reconcile asynchronous Paystack transfer outcomes using the signed raw payload.
app.MapGet("/api/v1/payments/paystack/callback",async(string? reference,string? trxref,IConfiguration configuration,CustomerPaymentService payments,CancellationToken ct)=>
{
    var paymentReference=reference??trxref??string.Empty;var target=configuration["MobileApp:PaymentRedirectUrl"];
    if(string.IsNullOrWhiteSpace(target)||!Uri.TryCreate(target,UriKind.Absolute,out var redirect)||redirect.Scheme is not ("https" or "errandruns"))throw new InvalidOperationException("MobileApp:PaymentRedirectUrl must be an HTTPS or errandruns deep link.");
    try{var result=await payments.ReconcileCallback(paymentReference,ct);var url=QueryHelpers.AddQueryString(target,new Dictionary<string,string?>{{"status",result.Status.ToString().ToLowerInvariant()},{"reference",result.ProviderReference},{"paymentId",result.PaymentId.ToString()},{"errandId",result.ErrandId.ToString()}});return Results.Redirect(url,false);}
    catch(Exception error) when(error is ArgumentException or KeyNotFoundException or DomainException or ExternalServiceException){var url=QueryHelpers.AddQueryString(target,new Dictionary<string,string?>{{"status","failed"},{"reference",paymentReference}});return Results.Redirect(url,false);}
}).WithTags("Payments").WithSummary("Verify Paystack checkout and redirect into the ErrandRuns app").WithDescription("The reference is verified server-to-server. Visiting this URL alone never confirms payment.").AllowAnonymous();

app.MapPost("/api/v1/payments/webhooks/paystack", async (
        HttpRequest request,
        IConfiguration configuration,
        RunnerFinanceService finance,
        VendorWithdrawalService vendorWithdrawals,
        CustomerPaymentService customerPayments,
        CancellationToken ct) =>
    {
        var secret = configuration["ExternalServices:Paystack:WebhookSecret"];
        var signature = request.Headers["Paystack-Signature"].ToString();
        if(string.IsNullOrWhiteSpace(signature))
        {
            signature=request.Headers["x-paystack-signature"].ToString();
            if(string.IsNullOrWhiteSpace(secret))secret=configuration["ExternalServices:Paystack:SecretKey"];
        }
        if (string.IsNullOrWhiteSpace(secret) || string.IsNullOrWhiteSpace(signature))
            return Results.Unauthorized();
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(ct);
        byte[] supplied;
        try { supplied = Convert.FromHexString(signature); }
        catch (FormatException) { return Results.Unauthorized(); }
        var expected = HMACSHA512.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body));
        if (!CryptographicOperations.FixedTimeEquals(expected, supplied)) return Results.Unauthorized();
        using var document = JsonDocument.Parse(body);
        var eventName = document.RootElement.GetProperty("event").GetString();
        var data = document.RootElement.GetProperty("data");
        var reference = data.GetProperty("reference").GetString();
        if (!string.IsNullOrWhiteSpace(reference))
        {
            if (eventName == "charge.success")
                await customerPayments.ReconcileSuccessfulCharge(reference, ct);
            else if (eventName is "transfer.success" or "transfer.failed" or "transfer.reversed")
            {
                if (reference.StartsWith("vendor-payout-", StringComparison.Ordinal))
                {
                    if (data.TryGetProperty("amount", out var amount) && amount.TryGetDecimal(out var subunits) &&
                        data.TryGetProperty("domain", out var mode) && mode.ValueKind == JsonValueKind.String &&
                        data.TryGetProperty("currency", out var currency) && currency.ValueKind == JsonValueKind.String)
                        await vendorWithdrawals.ReconcileWebhook(reference, eventName[9..], mode.GetString(), subunits / 100m, currency.GetString(), ct);
                }
                else await finance.ReconcilePayout(reference, eventName[9..], ct);
            }
        }
        return Results.Ok();
    })
    .WithTags("Payments")
    .WithSummary("Receive signed Paystack transfer status webhooks")
    .AllowAnonymous();

app.MapGet("/api/v1/branding/email-logo.png", (HttpContext context) =>
{
    context.Response.Headers.CacheControl = "public, max-age=86400";
    return Results.File(EmailBrandAssets.OpenLogo(), "image/png");
}).AllowAnonymous().WithSummary("Get the ErrandRuns email logo");

// Authentication and authorization endpoints.
var auth = app
    .MapGroup("/api/v1/auth")
    .WithTags("Authentication and authorization")
    .RequireRateLimiting("sensitive");

EmailVerificationEndpoints.Map(auth);

// Register a new customer account.
auth.MapPost(
        "/customers/register",
        async (
            RegisterAccount request,
            IAuthenticationService accounts,
            JwtTokenIssuer tokens,
            INotificationPublisher notifications,
            AccountEmailNotifications email,
            HttpContext httpContext,CancellationToken ct) =>
        {
            var result =
                await accounts.RegisterCustomer(request, ct);
            if (!result.Succeeded) return Results.ValidationProblem(result.Errors);
            var account = result.Account!;
            await notifications.Publish(account.Id, NotificationType.System,
                "Welcome to ErrandRuns", "Your customer account is ready. Create your first errand when you are ready.",
                null, ct);
            await email.Send(account.Email, ErrandEmailTemplates.Welcome(account), ct);
            return Results.Created("/api/v1/auth/me", await tokens.Issue(account, httpContext));
        })
    .WithSummary("Register a customer account")
    .WithDescription(
        "Creates a Customer account and returns a JWT access token. " +
        "Passwords need at least 8 characters including uppercase, " +
        "lowercase, and numeric characters.")
    .Produces<AuthenticationResponse>(StatusCodes.Status201Created)
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .AllowAnonymous();

// Register a new runner account.
auth.MapPost(
        "/runners/register",
        async (
            RegisterAccount request,
            IAuthenticationService accounts,
            JwtTokenIssuer tokens,
            INotificationPublisher notifications,
            AccountEmailNotifications email,
            HttpContext httpContext,CancellationToken ct) =>
        {
            var result =
                await accounts.RegisterRunner(request, ct);
            if (!result.Succeeded) return Results.ValidationProblem(result.Errors);
            var account = result.Account!;
            await notifications.Publish(account.Id, NotificationType.System,
                "Welcome to ErrandRuns", "Submit your runner profile for verification before accepting errands.",
                null, ct);
            await email.Send(account.Email, ErrandEmailTemplates.Welcome(account), ct);
            return Results.Created("/api/v1/auth/me", await tokens.Issue(account, httpContext));
        })
    .WithSummary("Register a runner account")
    .WithDescription(
        "Creates a Runner account and Applicant runner profile, " +
        "then returns a JWT. A runner cannot receive errands until " +
        "operational verification approves their profile.")
    .Produces<AuthenticationResponse>(StatusCodes.Status201Created)
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .AllowAnonymous();

auth.MapPost("/vendors/register",async(RegisterAccount request,IAuthenticationService accounts,
    JwtTokenIssuer tokens, AccountEmailNotifications email, HttpContext context,CancellationToken ct)=>
{
    var result=await accounts.RegisterVendor(request,ct);
    if (!result.Succeeded) return Results.ValidationProblem(result.Errors);
    var account = result.Account!;
    await email.Send(account.Email, ErrandEmailTemplates.Welcome(account), ct);
    return Results.Created("/api/v1/vendors/me", await tokens.Issue(account, context));
}).WithSummary("Register a grocery or restaurant vendor account")
  .Produces<AuthenticationResponse>(StatusCodes.Status201Created).ProducesValidationProblem().AllowAnonymous();

// Authenticate an existing customer or runner.
auth.MapPost(
        "/login",
        async (
            Login request,
            IAuthenticationService accounts,
            JwtTokenIssuer tokens,
            INotificationPublisher notifications,
            UserManager<ApplicationUser> users,
            ErrandRunsDbContext db,
            IPhoneOtpSender otp,
            IClock clock,
            IConfiguration configuration,
            HttpContext httpContext,CancellationToken ct) =>
        {
            var result =
                await accounts.ValidateCredentials(request, ct);

            if (result.Succeeded)
            {
                var user=await users.FindByIdAsync(result.Account!.Id.ToString())??throw new UnauthorizedAccessException();
                if(user.TwoFactorEnabled||user.SmsTwoFactorEnabled)
                {
                    var method=request.TwoFactorMethod?.Trim().ToLowerInvariant();
                    method=method=="sms"&&user.SmsTwoFactorEnabled?"sms":user.TwoFactorEnabled?"authenticator":"sms";
                    var challengeId=Guid.NewGuid();string? developmentCode=null;string? hash=null;
                    if(method=="sms")
                    {
                        if(!user.PhoneNumberConfirmed||string.IsNullOrWhiteSpace(user.PhoneNumber))throw new DomainException("SMS authentication requires a verified phone number.");
                        var code=RandomNumberGenerator.GetInt32(100000,1000000).ToString();hash=SecurityCode.Hash(configuration,challengeId,code);await otp.Send(user.PhoneNumber,code,ct);if(app.Environment.IsDevelopment())developmentCode=code;
                    }
                    var challenge=new LoginChallenge(challengeId,user.Id,method,hash,clock.UtcNow,clock.UtcNow.AddMinutes(5));db.LoginChallenges.Add(challenge);await db.SaveChangesAsync(ct);
                    return Results.Accepted(value:new TwoFactorRequired(challenge.Id,method,challenge.ExpiresAt,developmentCode));
                }
                await notifications.Publish(result.Account!.Id, NotificationType.System,
                    "New sign-in", $"You just logged into your ErrandRuns account from {LoginDeviceName(httpContext)}.", null, ct);
                return Results.Ok(await tokens.Issue(result.Account,httpContext));
            }
            return Results.Problem(
                    statusCode: StatusCodes.Status401Unauthorized,
                    title: "Invalid credentials");
        })
    .WithSummary("Sign in as a customer or runner")
    .WithDescription(
        "Verifies the account email and password, then returns a JWT " +
        "containing its Customer or Runner role.")
    .Produces<AuthenticationResponse>()
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .AllowAnonymous();

auth.MapPost("/login/2fa",async(VerifyLoginTwoFactor request,HttpContext context,ErrandRunsDbContext db,UserManager<ApplicationUser> users,IAuthenticationService accounts,JwtTokenIssuer tokens,IClock clock,IConfiguration configuration,INotificationPublisher notifications,CancellationToken ct)=>
{
    var challenge=await db.LoginChallenges.SingleOrDefaultAsync(x=>x.Id==request.ChallengeId,ct)??throw new UnauthorizedAccessException("Login challenge is invalid.");
    if(!challenge.CanUse(clock.UtcNow))throw new UnauthorizedAccessException("Login challenge is expired or locked.");
    var user=await users.FindByIdAsync(challenge.UserId.ToString())??throw new UnauthorizedAccessException();
    if (user.IsDisabled || challenge.CreatedAt <= user.LastDisabledAt) return Results.Unauthorized();
    var valid=challenge.Method=="authenticator"?await users.VerifyTwoFactorTokenAsync(user,TokenOptions.DefaultAuthenticatorProvider,request.Code):SecurityCode.Verify(configuration,challenge.Id,request.Code,challenge.CodeHash);
    if(!valid){challenge.Fail();await db.SaveChangesAsync(ct);throw new UnauthorizedAccessException("Two-factor code is incorrect.");}
    challenge.Use(clock.UtcNow);await db.SaveChangesAsync(ct);var account=await accounts.GetAccount(user.Id,ct)??throw new UnauthorizedAccessException();
    await notifications.Publish(account.Id,NotificationType.System,"New sign-in",$"You just logged into your ErrandRuns account from {LoginDeviceName(context)} after two-factor verification.",null,ct);
    return Results.Ok(await tokens.Issue(account, context, ct, challenge.CreatedAt));
}).WithSummary("Complete a password login with SMS or authenticator code").Produces<AuthenticationResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).AllowAnonymous();

auth.MapGet("/security",async(ICurrentUser current,UserManager<ApplicationUser> users,CancellationToken ct)=>
{
    var user=await users.FindByIdAsync(current.UserId.ToString())??throw new KeyNotFoundException();return Results.Ok(new SecuritySettings(user.SmsTwoFactorEnabled,user.TwoFactorEnabled,user.PasswordChangedAt));
}).WithSummary("Get login and two-factor security settings").Produces<SecuritySettings>().RequireAuthorization();

auth.MapPost("/security/authenticator/setup",async(ICurrentUser current,UserManager<ApplicationUser> users,CancellationToken ct)=>
{
    var user=await users.FindByIdAsync(current.UserId.ToString())??throw new KeyNotFoundException();await users.ResetAuthenticatorKeyAsync(user);var key=await users.GetAuthenticatorKeyAsync(user)??throw new InvalidOperationException();var issuer=Uri.EscapeDataString("ErrandRuns");var account=Uri.EscapeDataString(user.Email??user.Id.ToString());return Results.Ok(new AuthenticatorSetup(key,$"otpauth://totp/{issuer}:{account}?secret={key}&issuer={issuer}&digits=6"));
}).WithSummary("Create a new authenticator-app secret").Produces<AuthenticatorSetup>().RequireAuthorization();

auth.MapPost("/security/authenticator/enable",async(EnableAuthenticator request,ICurrentUser current,UserManager<ApplicationUser> users,CancellationToken ct)=>
{
    var user=await users.FindByIdAsync(current.UserId.ToString())??throw new KeyNotFoundException();if(!await users.VerifyTwoFactorTokenAsync(user,TokenOptions.DefaultAuthenticatorProvider,request.Code))throw new DomainException("Authenticator code is incorrect.");await users.SetTwoFactorEnabledAsync(user,true);var codes=await users.GenerateNewTwoFactorRecoveryCodesAsync(user,10);return Results.Ok(new RecoveryCodes(codes?.ToArray()??[]));
}).WithSummary("Verify and enable authenticator-app 2FA").Produces<RecoveryCodes>().RequireAuthorization();

auth.MapPut("/security/sms",async(SetSmsTwoFactor request,ICurrentUser current,UserManager<ApplicationUser> users,CancellationToken ct)=>
{
    var user=await users.FindByIdAsync(current.UserId.ToString())??throw new KeyNotFoundException();if(!await users.CheckPasswordAsync(user,request.CurrentPassword))throw new UnauthorizedAccessException("Current password is incorrect.");if(request.Enabled&&!user.PhoneNumberConfirmed)throw new DomainException("Verify your phone number before enabling SMS authentication.");user.SetSmsTwoFactor(request.Enabled);await users.UpdateAsync(user);return Results.NoContent();
}).WithSummary("Enable or disable SMS two-factor authentication").Produces(StatusCodes.Status204NoContent).RequireAuthorization();

auth.MapDelete("/security/authenticator",async([FromBody] DisableAuthenticator request,ICurrentUser current,UserManager<ApplicationUser> users,CancellationToken ct)=>
{
    var user=await users.FindByIdAsync(current.UserId.ToString())??throw new KeyNotFoundException();if(!await users.CheckPasswordAsync(user,request.CurrentPassword))throw new UnauthorizedAccessException("Current password is incorrect.");await users.SetTwoFactorEnabledAsync(user,false);await users.ResetAuthenticatorKeyAsync(user);return Results.NoContent();
}).WithSummary("Disable authenticator-app 2FA and invalidate its secret").Produces(StatusCodes.Status204NoContent).RequireAuthorization();

auth.MapPost(
        "/google",
        async (GoogleSignIn request, IGoogleIdentityVerifier google,
            IAuthenticationService accounts, JwtTokenIssuer tokens,
            INotificationPublisher notifications, AccountEmailNotifications email, HttpContext httpContext, CancellationToken ct) =>
        {
            var identity = await google.Verify(request.IdToken, ct);
            if (identity is null)
                return Results.Problem(statusCode: StatusCodes.Status401Unauthorized,
                    title: "Invalid Google identity token");
            var result = await accounts.AuthenticateGoogle(identity, request.Role, ct);
            if (!result.Succeeded) return Results.ValidationProblem(result.Errors);
            var account = result.Account!;
            await notifications.Publish(account.Id, NotificationType.System,
                "New sign-in", $"You just logged into your ErrandRuns account from {LoginDeviceName(httpContext)} with Google.", null, ct);
            if (result.AccountCreated)
                await email.Send(account.Email, ErrandEmailTemplates.Welcome(account), ct);
            return Results.Ok(await tokens.Issue(account, httpContext));
        })
    .WithSummary("Register or sign in with Google")
    .WithDescription("Validates a Google OpenID Connect ID token, links or creates the requested Customer/Runner account, and returns an ErrandRuns JWT.")
    .Produces<AuthenticationResponse>()
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
    .AllowAnonymous();

auth.MapPost("/refresh", async (RefreshAccessToken request, HttpContext context, JwtTokenIssuer tokens,
    IAuthenticationService accounts, CancellationToken ct) =>
{
    try { return Results.Ok(await tokens.Refresh(request.RefreshToken, context, accounts, ct)); }
    catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
})
    .WithSummary("Rotate a refresh token and issue a new device session")
    .WithDescription("Refresh tokens are single-use, stored only as SHA-256 hashes, and rotated on every call.")
    .Produces<AuthenticationResponse>().ProducesProblem(StatusCodes.Status401Unauthorized).AllowAnonymous();

auth.MapGet("/sessions",async(ICurrentUser current,HttpContext context,ErrandRunsDbContext db,CancellationToken ct)=>
{
    Guid.TryParse(context.User.FindFirstValue("sid"),out var currentSession);
    var values=await db.AccountSessions.AsNoTracking().Where(x=>x.UserId==current.UserId&&x.RevokedAt==null&&x.ExpiresAt>DateTimeOffset.UtcNow).OrderByDescending(x=>x.LastSeenAt).Select(x=>new SessionDetails(x.Id,x.DeviceName,x.Platform,x.IpAddress,x.CreatedAt,x.LastSeenAt,x.ExpiresAt,x.Id==currentSession)).ToListAsync(ct);
    return Results.Ok(values.Select(value => value with
    {
        IpAddress = ClientIpAddressResolver.FormatStored(value.IpAddress) ?? "Unknown"
    }));
}).WithSummary("List active account sessions and devices").Produces<IReadOnlyList<SessionDetails>>()
    .RequireRateLimiting("account-read").RequireAuthorization();

auth.MapDelete("/sessions/{sessionId:guid}",async(Guid sessionId,ICurrentUser current,HttpContext context,ErrandRunsDbContext db,IClock clock,CancellationToken ct)=>
{
    var session=await db.AccountSessions.SingleOrDefaultAsync(x=>x.Id==sessionId&&x.UserId==current.UserId,ct)??throw new KeyNotFoundException("Session not found.");session.Revoke(clock.UtcNow);await db.SaveChangesAsync(ct);return Results.NoContent();
}).WithSummary("Revoke one device session").Produces(StatusCodes.Status204NoContent).RequireAuthorization();

auth.MapPost("/sessions/revoke-others",async(ICurrentUser current,HttpContext context,ErrandRunsDbContext db,IClock clock,CancellationToken ct)=>
{
    Guid.TryParse(context.User.FindFirstValue("sid"),out var currentSession);var sessions=await db.AccountSessions.Where(x=>x.UserId==current.UserId&&x.Id!=currentSession&&x.RevokedAt==null).ToListAsync(ct);foreach(var session in sessions)session.Revoke(clock.UtcNow);await db.SaveChangesAsync(ct);return Results.NoContent();
}).WithSummary("Log out all other devices").Produces(StatusCodes.Status204NoContent).RequireAuthorization();

// Return information about the currently authenticated account.
auth.MapGet(
        "/me",
        async (
            ICurrentUser current,
            IAuthenticationService accounts,
            CancellationToken ct) =>
        {
            var account =
                await accounts.GetAccount(current.UserId, ct);

            return account is null
                ? Results.NotFound()
                : Results.Ok(account);
        })
    .WithSummary("Get the signed-in account")
    .WithDescription(
        "Returns the authenticated customer or runner and, for runners, " +
        "their operational runner status.")
    .Produces<AccountDetails>()
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .RequireRateLimiting("account-read")
    .RequireAuthorization();

// Update the shared customer or runner account profile.
auth.MapPut(
        "/me",
        async (
            UpdateAccount request,
            ICurrentUser current,
            IAuthenticationService accounts,
            CancellationToken ct) =>
        {
            var result = await accounts.UpdateAccount(current.UserId, request, ct);
            return result.Succeeded
                ? Results.Ok(result.Account)
                : Results.ValidationProblem(result.Errors);
        })
    .WithSummary("Update the signed-in account")
    .WithDescription(
        "Updates the display name, phone number, and profile bio. " +
        "Changing the phone number clears its verified status.")
    .Produces<AccountDetails>()
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .RequireAuthorization();

auth.MapDelete(
        "/me",
        async ([FromBody] DeleteAccountRequest request, ICurrentUser current,
            IAuthenticationService accounts, CancellationToken ct) =>
        {
            await accounts.DeleteAccount(current.UserId, request, ct);
            return Results.NoContent();
        })
    .WithSummary("Delete the signed-in account")
    .WithDescription(
        "Requires the current password in a JSON body. Rejects deletion while an errand is paid, assigned, en route, in progress, awaiting confirmation, or disputed, " +
        "runner payouts are unsettled, or runner earnings remain. Removes login, profile, saved locations " +
        "and notifications; historical errand and payment records remain for reconciliation. Existing tokens are invalidated.")
    .Produces(StatusCodes.Status204NoContent)
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireRateLimiting("sensitive")
    .RequireAuthorization();

auth.MapPut(
        "/me/profile",
        async (
            HttpRequest httpRequest,
            ICurrentUser current,
            IAuthenticationService accounts,
            CancellationToken ct) =>
        {
            if (!httpRequest.HasFormContentType)
                throw new BadHttpRequestException("Profile updates with a picture require multipart/form-data.");

            var form = await httpRequest.ReadFormAsync(ct);
            var file = form.Files.GetFile("profilePicture")
                ?? throw new ArgumentException("A profilePicture file is required.");
            var picture = await ProfilePictureValidator.Read(file, ct);
            var phoneNumber = form["phoneNumber"].ToString();
            var bio = form["bio"].ToString();
            var request = new UpdateAccount(
                form["displayName"].ToString(),
                string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber,
                string.IsNullOrWhiteSpace(bio) ? null : bio);
            var result = await accounts.UpdateAccountProfile(
                current.UserId, request, picture, ct);
            return result.Succeeded
                ? Results.Ok(result.Account)
                : Results.ValidationProblem(result.Errors);
        })
    .WithSummary("Update profile details and profile picture")
    .WithDescription(
        "Accepts multipart/form-data fields displayName, optional phoneNumber and bio, and a required " +
        "profilePicture JPEG, PNG, or WebP file up to 5 MB. The file signature is validated.")
    .Accepts<UpdateProfileForm>("multipart/form-data")
    .Produces<AccountDetails>()
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .RequireAuthorization();

auth.MapDelete(
        "/me/profile-picture",
        async (ICurrentUser current, IAuthenticationService accounts, CancellationToken ct) =>
        {
            var result = await accounts.RemoveProfilePicture(current.UserId, ct);
            return result.Succeeded
                ? Results.Ok(result.Account)
                : Results.ValidationProblem(result.Errors);
        })
    .WithSummary("Remove the signed-in user's profile picture")
    .Produces<AccountDetails>()
    .RequireAuthorization();

app.MapGet(
        "/api/v1/users/{userId:guid}/profile-picture",
        async (Guid userId, HttpContext context, IAuthenticationService accounts, CancellationToken ct) =>
        {
            var picture = await accounts.GetProfilePicture(userId, ct);
            if (picture is null) return Results.NotFound();
            context.Response.Headers.CacheControl = "private, max-age=300";
            context.Response.Headers.LastModified = picture.UpdatedAt.ToString("R");
            return Results.File(picture.Data, picture.ContentType);
        })
    .WithTags("Identity")
    .WithSummary("Get an authenticated user's profile picture")
    .Produces(StatusCodes.Status200OK)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .RequireAuthorization();

// Allow the authenticated user to change their password.
auth.MapPost(
        "/change-password",
        async (
            ChangePassword request,
            ICurrentUser current,
            IAuthenticationService accounts,
            AccountEmailNotifications email,
            HttpContext context,
            ErrandRunsDbContext db,
            IClock clock,
            CancellationToken ct) =>
        {
            var result =
                await accounts.ChangePassword(
                    current.UserId,
                    request,
                    ct);

            if(!result.Succeeded)return Results.ValidationProblem(result.Errors);
            Guid.TryParse(context.User.FindFirstValue("sid"),out var currentSession);
            var sessions=await db.AccountSessions.Where(x=>x.UserId==current.UserId&&x.Id!=currentSession&&x.RevokedAt==null).ToListAsync(ct);
            foreach(var session in sessions)session.Revoke(clock.UtcNow);
            await db.SaveChangesAsync(ct);
            await email.Send(result.Account!.Email, ErrandEmailTemplates.PasswordChanged(result.Account.DisplayName), ct);
            return Results.NoContent();
        })
    .WithSummary("Change the signed-in account password")
    .WithDescription(
        "Requires the current password and revokes every other device session. The current device remains signed in.")
    .Produces(StatusCodes.Status204NoContent)
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .RequireAuthorization();

VendorPasswordRecoveryEndpoints.Map(auth);

// Start password recovery using the configured email provider.
auth.MapPost(
        "/forgot-password",
        async (
            ForgotPassword request,
            IAuthenticationService accounts,
            AccountEmailNotifications email,
            IOptions<DataProtectionTokenProviderOptions> tokenOptions,
            IHostEnvironment environment,
            CancellationToken ct) =>
        {
            var ticket = await accounts.CreatePasswordReset(request, ct);
            if (ticket is null) return Results.Accepted();
            if (!email.IsEnabled) return environment.IsDevelopment() ? Results.Ok(ticket) : Results.Accepted();

            var validityMinutes = (int)tokenOptions.Value.TokenLifespan.TotalMinutes;
            await email.Send(ticket.Email, ErrandEmailTemplates.PasswordReset(ticket.Token, validityMinutes, ticket.DisplayName), ct);
            return Results.Accepted();
        })
    .WithSummary("Request a password reset")
    .WithDescription(
        "Sends the reset token to the account email when email delivery is enabled. In Development with email disabled, " +
        "an existing account's reset token is returned for local API testing.")
    .Produces<PasswordResetTicket>()
    .Produces(StatusCodes.Status202Accepted)
    .AllowAnonymous()
    .RequireRateLimiting("sensitive");

// Complete password recovery using the one-time Identity token.
auth.MapPost(
        "/reset-password",
        async (
            ResetPassword request,
            IAuthenticationService accounts,
            AccountEmailNotifications email,
            CancellationToken ct) =>
        {
            var result = await accounts.ResetPassword(request, ct);
            if (!result.Succeeded) return Results.ValidationProblem(result.Errors);
            await email.Send(result.Account!.Email, ErrandEmailTemplates.PasswordChanged(result.Account.DisplayName), ct);
            return Results.NoContent();
        })
    .WithSummary("Reset a forgotten password")
    .Produces(StatusCodes.Status204NoContent)
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .AllowAnonymous();

// Send or resend the six-digit verification code to the phone on the account.
auth.MapPost(
        "/phone-verification/request",
        async (
            ICurrentUser current,
            IAuthenticationService accounts,
            IHostEnvironment environment,
            CancellationToken ct) =>
            Results.Accepted(
                "/api/v1/auth/phone-verification/verify",
                await accounts.RequestPhoneVerification(current.UserId, environment.IsDevelopment(), ct)))
    .WithSummary("Send a phone verification OTP")
    .WithDescription(
        "Sends a six-digit code to the phone number on the signed-in account. " +
        "The same route handles resend requests after the 60-second cooldown. " +
        "The code expires after 10 minutes and is returned only in Development.")
    .Produces<PhoneVerificationChallengeDetails>(StatusCodes.Status202Accepted)
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization();

auth.MapPost(
        "/phone-verification/verify",
        async (
            VerifyPhoneNumber request,
            ICurrentUser current,
            IAuthenticationService accounts,
            CancellationToken ct) =>
        {
            var result = await accounts.VerifyPhoneNumber(current.UserId, request, ct);
            return result.Succeeded
                ? Results.Ok(result.Account)
                : Results.ValidationProblem(result.Errors);
        })
    .WithSummary("Verify the signed-in user's phone number")
    .WithDescription(
        "Consumes a six-digit code for its challenge. Five incorrect attempts " +
        "invalidate the challenge and require a new code.")
    .Produces<AccountDetails>()
    .ProducesValidationProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .RequireAuthorization();

// Saved home/work/favorite locations and their delivery preferences.
var locationsApi = app.MapGroup("/api/v1/users/me/locations")
    .WithTags("Saved locations")
    .RequireAuthorization();

locationsApi.MapGet("/", async (int? offset,int? limit,UserPreferenceService service, CancellationToken ct) =>
        Results.Ok(await service.List(offset??0,limit??20,ct)))
    .WithSummary("List the signed-in user's saved locations")
    .Produces<PagedSavedLocations>();

locationsApi.MapGet("/{id:guid}", async (Guid id, UserPreferenceService service, CancellationToken ct) =>
        Results.Ok(await service.Get(id, ct)))
    .WithSummary("Get a saved location")
    .Produces<SavedLocationDetails>()
    .ProducesProblem(StatusCodes.Status404NotFound);

locationsApi.MapPost("/", async (SaveLocation request, UserPreferenceService service, CancellationToken ct) =>
    {
        var created = await service.Create(request, ct);
        return Results.Created($"/api/v1/users/me/locations/{created.Id}", created);
    })
    .WithSummary("Save a home, work, or favorite delivery location")
    .WithDescription(
        "Stores the map pin, address, landmark, estate/gate instructions, favorite/default " +
        "flags, and the errand categories preferred at this location.")
    .Produces<SavedLocationDetails>(StatusCodes.Status201Created)
    .ProducesProblem(StatusCodes.Status409Conflict);

locationsApi.MapPut("/{id:guid}", async (Guid id, SaveLocation request, UserPreferenceService service, CancellationToken ct) =>
        Results.Ok(await service.Update(id, request, ct)))
    .WithSummary("Update a saved location and delivery preferences")
    .Produces<SavedLocationDetails>();

locationsApi.MapPost("/{id:guid}/default", async (Guid id, UserPreferenceService service, CancellationToken ct) =>
        Results.Ok(await service.SetDefault(id, ct)))
    .WithSummary("Make a saved location the default home base")
    .Produces<SavedLocationDetails>();

locationsApi.MapDelete("/{id:guid}", async (Guid id, UserPreferenceService service, CancellationToken ct) =>
    {
        await service.Delete(id, ct);
        return Results.NoContent();
    })
    .WithSummary("Delete a saved location")
    .Produces(StatusCodes.Status204NoContent);

// Server-side Google discovery keeps provider credentials away from mobile clients.
var locationSearchApi = app.MapGroup("/api/v1/location-search")
    .WithTags("Location discovery")
    .RequireAuthorization()
    .RequireRateLimiting("location-search");

locationSearchApi.MapGet(
        "/autocomplete",
        async (string? query, string? sessionToken, LocationDiscoveryService service, CancellationToken ct) =>
            Results.Ok(await service.Autocomplete(query, sessionToken, ct)))
    .WithSummary("Find Nigerian delivery locations")
    .WithDescription(
        "Uses Google Places Autocomplete (New), restricted to Nigeria and biased toward Lagos. " +
        "Reuse one session token until a suggestion is resolved with place details.")
    .Produces<IReadOnlyList<LocationAutocompleteSuggestion>>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status429TooManyRequests)
    .ProducesProblem(StatusCodes.Status502BadGateway)
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

locationSearchApi.MapGet(
        "/places/{placeId}",
        async (string placeId, string? sessionToken, LocationDiscoveryService service, CancellationToken ct) =>
            Results.Ok(await service.Details(placeId, sessionToken, ct)))
    .WithSummary("Resolve a Google place")
    .WithDescription("Requests only the place fields needed to save and display a delivery address.")
    .Produces<GooglePlaceDetails>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status502BadGateway)
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

locationSearchApi.MapGet(
        "/reverse-geocode",
        async (decimal? latitude, decimal? longitude, LocationDiscoveryService service, CancellationToken ct) =>
        {
            if (latitude is null || longitude is null)
                throw new ArgumentException("Latitude and longitude are required.");

            return Results.Ok(await service.Reverse(latitude.Value, longitude.Value, ct));
        })
    .WithSummary("Resolve a map pin to a deliverable street address")
    .Produces<ReverseGeocodeDetails>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status502BadGateway)
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

locationSearchApi.MapGet(
        "/ip",
        async (HttpContext context, LocationDiscoveryService service, CancellationToken ct) =>
            Results.Ok(await service.Locate(ClientIpAddressResolver.Resolve(context), ct)))
    .WithSummary("Estimate the user's location from their public IP")
    .WithDescription(
        "Returns an approximate city-level hint only. It is never a confirmed delivery address.")
    .Produces<ApproximateIpLocation>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status502BadGateway)
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

// Notifications shared by customers and runners.
var notificationsApi=app.MapGroup("/api/v1/notifications").WithTags("Notifications").RequireAuthorization();
notificationsApi.MapGet("/",async(bool? unreadOnly,int page,int pageSize,NotificationService service,CancellationToken ct)=>Results.Ok(await service.List(unreadOnly,page,pageSize,ct))).WithSummary("List notifications").Produces<PagedNotifications>();
notificationsApi.MapPost("/{id:guid}/read",async(Guid id,NotificationService service,CancellationToken ct)=>{await service.MarkRead(id,ct);return Results.NoContent();}).WithSummary("Mark a notification as read").Produces(StatusCodes.Status204NoContent);

// Participant-scoped conversations and messages.
var conversationsApi=app.MapGroup("/api/v1/conversations").WithTags("Messaging").RequireAuthorization();
conversationsApi.MapGet("/",async(int page,int pageSize,MessagingService service,CancellationToken ct)=>Results.Ok(await service.List(page,pageSize,ct))).WithSummary("List conversations").Produces<PagedConversations>();
conversationsApi.MapPost("/errands/{errandId:guid}",async(Guid errandId,MessagingService service,CancellationToken ct)=>Results.Ok(await service.GetOrCreateForErrand(errandId,ct))).WithSummary("Open the conversation for an assigned errand").Produces<ConversationDetails>();
conversationsApi.MapGet("/{id:guid}",async(Guid id,int? offset,int? limit,MessagingService service,CancellationToken ct)=>Results.Ok(await service.Get(id,offset??0,limit??50,ct))).WithSummary("Get paginated messages in a conversation").Produces<ConversationDetails>();
conversationsApi.MapPost("/{id:guid}/messages",async(Guid id,SendMessage request,MessagingService service,CancellationToken ct)=>Results.Created($"/api/v1/conversations/{id}",await service.Send(id,request,ct))).WithSummary("Send a message").Produces<MessageDetails>(StatusCodes.Status201Created);
conversationsApi.MapPost("/{id:guid}/messages/{messageId:guid}/read",async(Guid id,Guid messageId,MessagingService service,CancellationToken ct)=>{await service.MarkRead(id,messageId,ct);return Results.NoContent();}).WithSummary("Mark a message as read").Produces(StatusCodes.Status204NoContent);

// Voice call lifecycle; WebRTC offers, answers, and ICE candidates travel through the SignalR hub.
var callsApi=app.MapGroup("/api/v1/calls").WithTags("Voice calls").RequireAuthorization();
callsApi.MapPost("/",async(StartCall request,VoiceCallService service,CancellationToken ct)=>Results.Created("",await service.Start(request,ct))).WithSummary("Start a participant-to-participant voice call").Produces<VoiceCallDetails>(StatusCodes.Status201Created);
callsApi.MapPost("/{id:guid}/answer",async(Guid id,VoiceCallService service,CancellationToken ct)=>Results.Ok(await service.Answer(id,ct))).WithSummary("Answer an incoming call").Produces<VoiceCallDetails>();
callsApi.MapPost("/{id:guid}/decline",async(Guid id,VoiceCallService service,CancellationToken ct)=>Results.Ok(await service.Decline(id,ct))).WithSummary("Decline an incoming call").Produces<VoiceCallDetails>();
callsApi.MapPost("/{id:guid}/end",async(Guid id,EndCall request,VoiceCallService service,CancellationToken ct)=>Results.Ok(await service.End(id,request,ct))).WithSummary("End an active or ringing call").Produces<VoiceCallDetails>();

// Runner job execution, earnings, and payout endpoints.
var runnerApi = app.MapGroup("/api/v1/runners/me")
    .WithTags("Runner operations")
    .RequireAuthorization(policy => policy.RequireRole("Runner"));

runnerApi.MapGet("/dashboard", async (RunnerService service, CancellationToken ct) =>
        Results.Ok(await service.Dashboard(ct)))
    .WithSummary("Get runner dashboard")
    .Produces<RunnerDashboard>();

runnerApi.MapGet("/specialties",async(RunnerService service,CancellationToken ct)=>Results.Ok(await service.GetSpecialties(ct)))
    .WithSummary("Get runner onboarding specialties and current selections")
    .Produces<RunnerSpecialties>();

runnerApi.MapPut("/specialties",async(SetRunnerSpecialties request,RunnerService service,CancellationToken ct)=>Results.Ok(await service.SetSpecialties(request,ct)))
    .WithSummary("Save one or more runner specialties")
    .WithDescription("Supported values are GroceryShopping, DoorToDoorDelivery, MarketRuns, CustomErrands, and MultiStopErrands. At least one selection is required before verification submission.")
    .Produces<RunnerSpecialties>().ProducesProblem(StatusCodes.Status400BadRequest);

runnerApi.MapPut("/availability", async (SetRunnerAvailability request, RunnerService service, CancellationToken ct) =>
        Results.Ok(await service.SetAvailability(request.Available, ct)))
    .WithSummary("Go online or offline")
    .Produces<RunnerDashboard>()
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapPut("/location", async (UpdateRunnerLocation request, RunnerService service, CancellationToken ct) =>
        Results.Ok(await service.UpdateLocation(request, ct)))
    .WithSummary("Publish the verified runner's current location")
    .WithDescription("Call while online and when the runner moves materially. Customer discovery ignores locations older than five minutes.")
    .Produces<RunnerDashboard>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapPost("/verification/submit", async (RunnerService service, ICurrentUser runner,
    INotificationPublisher notifications, CancellationToken ct) =>
    {
        var dashboard = await service.SubmitVerification(ct);
        await notifications.Publish(runner.UserId, NotificationType.System, "Verification submitted",
            "We received your runner verification request.", null, ct);
        return Results.Ok(dashboard);
    })
    .WithSummary("Legacy runner verification submission")
    .WithDescription("Compatibility endpoint. New clients should complete /verifications/identity and /verifications/vehicle, then call /verifications/submit.")
    .Produces<RunnerDashboard>()
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapGet("/verifications", async (RunnerVerificationService service, CancellationToken ct) =>
        Results.Ok(await service.Get(ct)))
    .WithSummary("Get runner verification progress")
    .WithDescription("Returns identity, vehicle, background-review, rejection, and completion progress without exposing private document object keys.")
    .Produces<RunnerVerificationDetails>();

runnerApi.MapPost("/verifications/identity", async (
        HttpRequest httpRequest, RunnerVerificationService service, CancellationToken ct) =>
    {
        if (!httpRequest.HasFormContentType)
            throw new BadHttpRequestException("Identity verification requires multipart/form-data.");
        var form = await httpRequest.ReadFormAsync(ct);
        if (!Enum.TryParse<GovernmentIdType>(form["documentType"].ToString(), true, out var documentType))
            throw new ArgumentException("documentType must be NinSlip, NationalIdCard, DriversLicense, or InternationalPassport.");
        var file = form.Files.GetFile("document")
            ?? throw new ArgumentException("A document file is required.");
        return Results.Ok(await service.SetIdentity(
            new(documentType, await VerificationDocumentValidator.Read(file, ct)), ct));
    })
    .WithSummary("Upload government-issued identity document")
    .WithDescription("Accepts documentType and a private JPEG, PNG, or PDF document up to 10 MB. File signatures are validated; object keys are never returned.")
    .Produces<RunnerVerificationDetails>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapPost("/verifications/vehicle", async (
        HttpRequest httpRequest, RunnerVerificationService service, CancellationToken ct) =>
    {
        if (!httpRequest.HasFormContentType)
            throw new BadHttpRequestException("Vehicle verification requires multipart/form-data.");
        var form = await httpRequest.ReadFormAsync(ct);
        if (!Enum.TryParse<RunnerVehicleType>(form["vehicleType"].ToString(), true, out var vehicleType))
            throw new ArgumentException("vehicleType must be Motorbike, Car, Bicycle, or Walking.");
        DocumentUpload? ownership = null;
        var file = form.Files.GetFile("ownershipDocument");
        if (file is not null) ownership = await VerificationDocumentValidator.Read(file, ct);
        return Results.Ok(await service.SetVehicle(new(vehicleType,
            form["plateNumber"].ToString(), form["makeModel"].ToString(), ownership), ct));
    })
    .WithSummary("Submit runner vehicle and ownership information")
    .WithDescription("Motorbike and Car require plateNumber, makeModel, and ownershipDocument. Bicycle and Walking require no ownership document.")
    .Produces<RunnerVerificationDetails>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapPost("/verifications/submit", async (
        RunnerVerificationService service, CancellationToken ct) =>
        Results.Ok(await service.Submit(ct)))
    .WithSummary("Submit completed verification for background review")
    .Produces<RunnerVerificationDetails>()
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapGet("/offers", async (decimal? latitude, decimal? longitude,
        decimal? radiusKm, ErrandCategory? category, int? page, int? pageSize,
        RunnerOfferService service, CancellationToken ct) =>
        Results.Ok(await service.Nearby(latitude, longitude, radiusKm ?? 15m,
            category, page ?? 1, pageSize ?? 20, ct)))
    .WithSummary("List paid errands near an available runner")
    .WithDescription("Returns privacy-scoped list/map cards ordered by straight-line distance. Coordinates are optional when the runner published a location in the last 15 minutes. Runner must be verified and online. radiusKm defaults to 15 and is capped at 50.")
    .Produces<PagedRunnerOffers>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapGet("/offers/{id:guid}", async (Guid id, decimal? latitude,
        decimal? longitude, RunnerOfferService service, CancellationToken ct) =>
        Results.Ok(await service.Get(id, latitude, longitude, ct)))
    .WithSummary("Get nearby errand offer route and item details")
    .Produces<RunnerOfferDetails>()
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapPost("/offers/{id:guid}/accept", async (Guid id,
        RunnerOfferService service, CancellationToken ct) =>
        Results.Ok(await service.Accept(id, ct)))
    .WithSummary("Atomically accept an available errand")
    .WithDescription("First verified online runner wins. Row-version concurrency prevents two runners from accepting the same errand.")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapPost("/offers/{id:guid}/decline", async (Guid id,
        RunnerOfferService service, CancellationToken ct) =>
    {
        await service.Decline(id, ct);
        return Results.NoContent();
    })
    .WithSummary("Dismiss an available errand for the current runner")
    .WithDescription("The decision is persisted for this runner and errand. Matching can offer the errand to other runners.")
    .Produces(StatusCodes.Status204NoContent)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapGet("/jobs", async (bool? active, int page, int pageSize, RunnerService service, CancellationToken ct) =>
        Results.Ok(await service.Jobs(active, page, pageSize, ct)))
    .WithSummary("List assigned runner jobs")
    .Produces<PagedRunnerJobs>();

runnerApi.MapGet("/jobs/{id:guid}", async (Guid id, RunnerService service, CancellationToken ct) =>
        Results.Ok(await service.Job(id, ct)))
    .WithSummary("Get assigned job details and expected earnings")
    .Produces<RunnerJobDetails>();

runnerApi.MapPost("/jobs/{id:guid}/accept", async (Guid id, ErrandService service, CancellationToken ct) =>
        Results.Ok(await service.Accept(id, ct)))
    .WithSummary("Accept an assigned job")
    .Produces<ErrandSummary>();

runnerApi.MapPost("/jobs/{id:guid}/decline", async (Guid id, ErrandService service, CancellationToken ct) =>
        Results.Ok(await service.Decline(id, ct)))
    .WithSummary("Decline a pending assignment and keep the runner available")
    .Produces<ErrandSummary>();

runnerApi.MapPost("/jobs/{id:guid}/start-journey", async (Guid id, ErrandService service, CancellationToken ct) =>
        Results.Ok(await service.StartJourney(id, ct)))
    .WithSummary("Start travelling to the first stop")
    .Produces<ErrandSummary>();

runnerApi.MapPost("/jobs/{id:guid}/stops/{stopId:guid}/start", async (Guid id, Guid stopId, ErrandService service, CancellationToken ct) =>
        Results.Ok(await service.StartStop(id, stopId, ct)))
    .WithSummary("Start the next route stop")
    .Produces<ErrandSummary>();

runnerApi.MapPost("/jobs/{id:guid}/stops/{stopId:guid}/complete", async (Guid id, Guid stopId, ErrandService service, CancellationToken ct) =>
        Results.Ok(await service.CompleteStop(id, stopId, ct)))
    .WithSummary("Complete the active route stop")
    .Produces<ErrandSummary>();

runnerApi.MapPost("/jobs/{id:guid}/confirm-completion", async (Guid id,
        ConfirmErrandCompletion request, ErrandService service, CancellationToken ct) =>
        Results.Ok(await service.ConfirmCompletionWithCode(id, request, ct)))
    .WithSummary("Complete a delivered errand using the customer's six-digit code")
    .WithDescription("Five incorrect attempts lock code confirmation; customer confirmation remains available as a fallback. Successful completion credits runner earnings exactly once.")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status409Conflict);

runnerApi.MapGet("/earnings", async (int page, int pageSize, RunnerFinanceService service, CancellationToken ct) =>
        Results.Ok(await service.Earnings(page, pageSize, ct)))
    .WithSummary("Get available balance and transaction history")
    .Produces<EarningsDashboard>();

runnerApi.MapGet("/payout-account", async (RunnerFinanceService service, CancellationToken ct) =>
    {
        var account = await service.GetAccount(ct);
        return account is null ? Results.NotFound() : Results.Ok(account);
    })
    .WithSummary("Get masked payout account")
    .Produces<PayoutAccountDetails>()
    .ProducesProblem(StatusCodes.Status404NotFound);

runnerApi.MapGet("/payout-banks", async (RunnerFinanceService service, CancellationToken ct) =>
        Results.Ok(await service.Banks(ct)))
    .WithSummary("List Nigerian banks available for runner payouts")
    .WithDescription("Returns Paystack's active NGN NUBAN banks. Use the selected bank code when saving the payout account.")
    .Produces<IReadOnlyList<PayoutBank>>();

runnerApi.MapPut("/payout-account", async (SetPayoutAccount request, RunnerFinanceService service, CancellationToken ct) =>
        Results.Ok(await service.SetAccount(request, ct)))
    .WithSummary("Verify and save a tokenized payout account")
    .WithDescription("The raw account number is sent to Paystack and is never stored by ErrandRuns.")
    .Produces<PayoutAccountDetails>();

runnerApi.MapPost("/payouts", async (RequestPayout request, HttpContext context, RunnerFinanceService service, CancellationToken ct) =>
        Results.Accepted(value: await service.RequestPayout(request, context.Request.Headers["Idempotency-Key"].ToString(), ct)))
    .WithSummary("Withdraw available runner earnings")
    .WithDescription("Requires an Idempotency-Key header. Paystack receives the transfer request in kobo.")
    .Produces<PayoutDetails>(StatusCodes.Status202Accepted)
    .ProducesProblem(StatusCodes.Status409Conflict);

var runnerVerificationAdmin = app.MapGroup("/api/v1/admin/runner-verifications")
    .WithTags("Runner verification administration")
    .RequireAuthorization(policy => policy.RequireClaim("permission", AdminPermissions.RunnerReview));

runnerVerificationAdmin.MapGet("/", async (int? page, int? pageSize,
    RunnerVerificationService service, CancellationToken ct) =>
    {
        var pending = await service.Pending(page ?? 1, pageSize ?? 20, ct);
        return Results.Ok(pending with { Items = pending.Items.Select(item => item with
        {
            IdentityDocumentUrl = item.HasIdentityDocument ? $"/api/v1/admin/runner-verifications/{item.RunnerId:D}/documents/identity" : null,
            OwnershipDocumentUrl = item.HasOwnershipDocument ? $"/api/v1/admin/runner-verifications/{item.RunnerId:D}/documents/ownership" : null
        }).ToArray() });
    })
    .WithSummary("List submitted runner verifications")
    .Produces<PagedRunnerVerifications>();

runnerVerificationAdmin.MapGet("/{runnerId:guid}/documents/{kind}", async (Guid runnerId, string kind,
    HttpContext http, RunnerVerificationService service, CancellationToken ct) =>
{
    if (kind is not ("identity" or "ownership")) return Results.NotFound();
    var document = await service.ReadDocument(runnerId, kind == "identity", ct);
    if (document is null) return Results.NotFound();
    http.Response.Headers.CacheControl = "private, no-store";
    return Results.File(document.Data, document.ContentType);
}).WithSummary("Read a private verification document");

runnerVerificationAdmin.MapPost("/{runnerId:guid}/review", async (Guid runnerId,
        ClaimsPrincipal principal, HttpContext http, ErrandRunsDbContext db,
        RunnerVerificationService service, CancellationToken ct) =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await service.BeginReview(runnerId, ct);
        AdminEndpoints.RecordAudit(db, Guid.Parse(principal.FindFirstValue("sub")!),
            "runner.review.begin", "runner", runnerId.ToString("D"), "Runner verification moved to review.", http);
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return Results.Ok(result);
    })
    .WithSummary("Mark a verification as under review")
    .Produces<RunnerVerificationDetails>();

runnerVerificationAdmin.MapPost("/{runnerId:guid}/approve", async (Guid runnerId,
        ClaimsPrincipal principal, HttpContext http, ErrandRunsDbContext db,
        RunnerVerificationService service, CancellationToken ct) =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await service.Approve(runnerId, ct);
        AdminEndpoints.RecordAudit(db, Guid.Parse(principal.FindFirstValue("sub")!),
            "runner.approve", "runner", runnerId.ToString("D"), "Runner verification approved.", http);
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return Results.Ok(result);
    })
    .WithSummary("Approve runner identity, vehicle, and background verification")
    .Produces<RunnerVerificationDetails>();

runnerVerificationAdmin.MapPost("/{runnerId:guid}/reject", async (Guid runnerId,
        ReviewRunnerVerification request, ClaimsPrincipal principal, HttpContext http, ErrandRunsDbContext db,
        RunnerVerificationService service, CancellationToken ct) =>
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var result = await service.Reject(runnerId, request.Reason, ct);
        AdminEndpoints.RecordAudit(db, Guid.Parse(principal.FindFirstValue("sub")!),
            "runner.reject", "runner", runnerId.ToString("D"), $"Runner verification rejected: {request.Reason}", http);
        await db.SaveChangesAsync(ct); await transaction.CommitAsync(ct);
        return Results.Ok(result);
    })
    .WithSummary("Reject runner verification with a reason")
    .Produces<RunnerVerificationDetails>();

app.MapGet("/api/v1/errands/{id:guid}/participants", async (Guid id, ErrandService service, IAuthenticationService accounts, CancellationToken ct) =>
    Results.Ok(await service.GetParticipants(id, accounts, ct)))
    .RequireAuthorization(policy => policy.RequireRole("Customer", "Runner"))
    .WithSummary("Get the customer and assigned runner for your errand")
    .Produces<ErrandParticipants>();

var reviewsApi=app.MapGroup("/api/v1").WithTags("Ratings and reviews").RequireAuthorization();
reviewsApi.MapPost("/errands/{errandId:guid}/reviews",async(Guid errandId,SubmitReview request,ReviewService service,CancellationToken ct)=>Results.Created($"/api/v1/users/me/reviews",await service.Submit(errandId,request,ct)))
    .WithSummary("Rate and review the other participant after a completed errand")
    .WithDescription("Customers review their runner; runners review their customer. Each participant may submit one review per completed errand.")
    .Produces<ReviewDetails>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status409Conflict);
reviewsApi.MapGet("/users/{userId:guid}/rating",async(Guid userId,ReviewService service,CancellationToken ct)=>Results.Ok(await service.Rating(userId,ct)))
    .WithSummary("Get a customer's or runner's aggregate rating").Produces<RatingSummary>();
reviewsApi.MapGet("/users/{userId:guid}/reviews",async(Guid userId,int? offset,int? limit,ReviewService service,CancellationToken ct)=>Results.Ok(await service.List(userId,offset??0,limit??20,ct)))
    .WithSummary("List paginated reviews received by a customer or runner").Produces<PagedReviews>();

// Customer-owned errand endpoints.
ErrandImageEndpoints.MapUpload(app);

var errands = app
    .MapGroup("/api/v1/errands")
    .RequireAuthorization();

var customerRunnerDiscovery = app.MapGroup("/api/v1/customers/runners")
    .WithTags("Customer runner discovery")
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

// Grocery and restaurant marketplace. Orders create a normal ErrandRuns errand,
// so checkout, runner assignment, tracking, confirmation, and payouts remain one flow.
var marketplace=app.MapGroup("/api/v1/marketplace").WithTags("Grocery and food marketplace");
marketplace.MapGet("/vendors",async(VendorType? type,int? page,int? pageSize,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.Vendors(type,page??1,pageSize??20,ct)))
    .WithSummary("Browse active grocery stores and restaurants").Produces<PagedVendors>().RequireAuthorization();
marketplace.MapGet("/vendors/{vendorId:guid}/products",async(Guid vendorId,int? page,int? pageSize,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.Products(vendorId,page??1,pageSize??20,ct)))
    .WithSummary("Browse available products or meals for a vendor").Produces<PagedVendorProducts>().RequireAuthorization();
marketplace.MapGet("/departments",()=>Results.Ok(ProductDepartmentCatalog.All)).WithSummary("List suggested grocery and food departments").Produces<IReadOnlyList<string>>().RequireAuthorization();
marketplace.MapGet("/products/top-ranked",async(VendorType? type,string? department,int? limit,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.TopProducts(type,department,limit??10,ct)))
    .WithSummary("List top-ranked available products")
    .WithDescription("Ranks the last 30 days of completed orders using units sold (45%), completed-order frequency (30%), revenue (20%), and product recency (5%). Log scaling prevents one expensive item from dominating. Unsold products fall back to recency for discovery.")
    .Produces<IReadOnlyList<TopRankedProduct>>().RequireAuthorization();
marketplace.MapGet("/vendors/{vendorId:guid}/logo",async(Guid vendorId,VendorMarketplaceService service,CancellationToken ct)=>{var image=await service.BrandImage(vendorId,false,ct);return Results.File(image.Data,image.ContentType,enableRangeProcessing:true);})
    .WithSummary("Get a vendor company logo").Produces(StatusCodes.Status200OK).AllowAnonymous();
marketplace.MapGet("/vendors/{vendorId:guid}/banner",async(Guid vendorId,VendorMarketplaceService service,CancellationToken ct)=>{var image=await service.BrandImage(vendorId,true,ct);return Results.File(image.Data,image.ContentType,enableRangeProcessing:true);})
    .WithSummary("Get a vendor storefront banner").Produces(StatusCodes.Status200OK).AllowAnonymous();
marketplace.MapGet("/products/{productId:guid}/image",async(Guid productId,VendorMarketplaceService service,CancellationToken ct)=>
{
    var image=await service.ProductImage(productId,ct);return Results.File(image.Data,image.ContentType,enableRangeProcessing:true);
}).WithSummary("Get a product image").Produces(StatusCodes.Status200OK).ProducesProblem(StatusCodes.Status404NotFound).AllowAnonymous();
marketplace.MapPost("/orders",async(PlaceVendorOrder request,VendorMarketplaceService service,CancellationToken ct)=>
{
    var value=await service.PlaceOrder(request,ct);return Results.Created($"/api/v1/marketplace/orders/{value.Id}",value);
}).WithSummary("Place a grocery or meal order")
  .WithDescription("Creates an order and a PendingPayment errand. Use the returned errandId with the existing payment checkout endpoint; after payment it becomes available to nearby runners.")
  .Produces<VendorOrderDetails>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest)
  .RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapPost("/orders/estimate",async(PlaceVendorOrder request,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.EstimateOrder(request,ct)))
    .WithSummary("Estimate marketplace merchandise, platform delivery fee, and total before creating an order")
    .WithDescription("Uses the vendor-to-customer route, Lagos time/traffic, grocery or food category, perishable handling, active promotions, and current product prices. The estimate does not reserve stock.")
    .Produces<MarketplaceEstimate>().RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapGet("/orders",async(int? page,int? pageSize,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.MyOrders(false,page??1,pageSize??20,ct)))
    .WithSummary("List the signed-in customer's grocery and meal orders").Produces<PagedVendorOrders>()
    .RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapGet("/orders/{id:guid}/tracking",async(Guid id,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.TrackOrder(id,false,ct)))
    .WithSummary("Track a customer's vendor order and linked delivery errand").Produces<MarketplaceOrderTracking>()
    .RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapPut("/orders/{id:guid}",async(Guid id,PlaceVendorOrder request,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.UpdateCustomerOrder(id,request,ct)))
    .WithSummary("Replace an unpaid marketplace order's cart and delivery address")
    .WithDescription("Only Placed orders whose linked errand is PendingPayment can be changed. Atomically releases old stock, reserves replacement stock, recalculates promotions and platform fee, updates the linked errand, and invalidates the previous pending checkout.")
    .Produces<VendorOrderDetails>().RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapGet("/vendors/{vendorId:guid}/promotions",async(Guid vendorId,int? page,int? pageSize,MarketplaceEngagementService service,CancellationToken ct)=>Results.Ok(await service.Promotions(vendorId,false,page??1,pageSize??20,ct)))
    .WithSummary("List a vendor's currently active product promotions").Produces<PagedVendorPromotions>()
    .RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapGet("/wishlist",async(int? page,int? pageSize,MarketplaceEngagementService service,CancellationToken ct)=>Results.Ok(await service.Wishlist(page??1,pageSize??20,ct)))
    .WithSummary("List the signed-in customer's wishlisted products").Produces<PagedWishlist>()
    .RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapPost("/wishlist/{productId:guid}",async(Guid productId,MarketplaceEngagementService service,CancellationToken ct)=>Results.Ok(await service.AddWishlist(productId,ct)))
    .WithSummary("Add a product to the customer wishlist; repeated calls are idempotent").Produces<WishlistProductDetails>()
    .RequireAuthorization(policy=>policy.RequireRole("Customer"));
marketplace.MapDelete("/wishlist/{productId:guid}",async(Guid productId,MarketplaceEngagementService service,CancellationToken ct)=>{await service.RemoveWishlist(productId,ct);return Results.NoContent();})
    .WithSummary("Remove a product from the customer wishlist").Produces(StatusCodes.Status204NoContent)
    .RequireAuthorization(policy=>policy.RequireRole("Customer"));

var vendorDashboard=app.MapGroup("/api/v1/vendors/me").WithTags("Vendor dashboard")
    .RequireAuthorization(policy=>policy.RequireRole("Vendor"));
VendorVerificationEndpoints.MapVendor(vendorDashboard);
VendorFinanceEndpoints.Map(vendorDashboard);
vendorDashboard.MapDelete("/account",async([FromBody] DeleteAccountRequest request,ICurrentUser current,IAuthenticationService accounts,CancellationToken ct)=>
    {await accounts.DeleteAccount(current.UserId,request,ct);return Results.NoContent();})
    .WithSummary("Delete the signed-in vendor account")
    .WithDescription("Requires the current password. Rejects deletion when open errands, unsettled payouts/earnings, or marketplace order history must be retained. When safe, removes the vendor profile/catalogue, invalidates login, and retains required financial/audit records.")
    .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status409Conflict)
    .RequireRateLimiting("sensitive");
vendorDashboard.MapPost("/profile",async(CreateVendor request,VendorMarketplaceService service,CancellationToken ct)=>Results.Created("/api/v1/vendors/me",await service.CreateVendor(request,ct)))
    .WithSummary("Create the vendor's grocery store or restaurant profile").Produces<VendorDetails>(StatusCodes.Status201Created);
vendorDashboard.MapGet("/profile",async(VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.GetMine(ct)))
    .WithSummary("Get the vendor profile").Produces<VendorDetails>();
vendorDashboard.MapPut("/profile",async(UpdateVendor request,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.UpdateMine(request,ct)))
    .WithSummary("Update vendor profile, location, type, or availability").Produces<VendorDetails>();
vendorDashboard.MapPut("/profile/logo",async(HttpRequest request,VendorMarketplaceService service,CancellationToken ct)=>{if(!request.HasFormContentType)throw new BadHttpRequestException("Logo upload requires multipart/form-data.");var file=(await request.ReadFormAsync(ct)).Files.GetFile("image")??throw new ArgumentException("An image file is required.");var upload=await ProfilePictureValidator.Read(file,ct);return Results.Ok(await service.UploadBrandImage(false,upload.Data,upload.ContentType,ct));})
    .WithSummary("Upload or replace the vendor company logo").WithDescription("Accepts multipart/form-data field image containing JPEG, PNG, or WebP up to 5 MB.").Produces<VendorDetails>();
vendorDashboard.MapDelete("/profile/logo",async(VendorMarketplaceService service,CancellationToken ct)=>{await service.RemoveBrandImage(false,ct);return Results.NoContent();}).WithSummary("Remove the vendor logo").Produces(StatusCodes.Status204NoContent);
vendorDashboard.MapPut("/profile/banner",async(HttpRequest request,VendorMarketplaceService service,CancellationToken ct)=>{if(!request.HasFormContentType)throw new BadHttpRequestException("Banner upload requires multipart/form-data.");var file=(await request.ReadFormAsync(ct)).Files.GetFile("image")??throw new ArgumentException("An image file is required.");var upload=await ProfilePictureValidator.Read(file,ct);return Results.Ok(await service.UploadBrandImage(true,upload.Data,upload.ContentType,ct));})
    .WithSummary("Upload or replace the vendor storefront banner").WithDescription("Accepts multipart/form-data field image containing JPEG, PNG, or WebP up to 5 MB.").Produces<VendorDetails>();
vendorDashboard.MapDelete("/profile/banner",async(VendorMarketplaceService service,CancellationToken ct)=>{await service.RemoveBrandImage(true,ct);return Results.NoContent();}).WithSummary("Remove the vendor banner").Produces(StatusCodes.Status204NoContent);
vendorDashboard.MapGet("/products",async(int? page,int? pageSize,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.MyProducts(page??1,pageSize??20,ct)))
    .WithSummary("List all products including unavailable products").Produces<PagedVendorProducts>();
vendorDashboard.MapPost("/products",async(SaveVendorProduct request,VendorMarketplaceService service,CancellationToken ct)=>Results.Created("",await service.AddProduct(request,ct)))
    .WithSummary("Add a grocery product or meal").Produces<VendorProductDetails>(StatusCodes.Status201Created);
vendorDashboard.MapPut("/products/{id:guid}",async(Guid id,SaveVendorProduct request,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.UpdateProduct(id,request,ct)))
    .WithSummary("Update price, stock, details, image, or availability").Produces<VendorProductDetails>();
vendorDashboard.MapPut("/products/{id:guid}/image",async(Guid id,HttpRequest request,VendorMarketplaceService service,CancellationToken ct)=>
{
    if(!request.HasFormContentType)throw new BadHttpRequestException("Product image upload requires multipart/form-data.");
    var form=await request.ReadFormAsync(ct);var file=form.Files.GetFile("image")??throw new ArgumentException("An image file is required.");
    var upload=await ProfilePictureValidator.Read(file,ct);return Results.Ok(await service.UploadProductImage(id,upload.Data,upload.ContentType,ct));
}).WithSummary("Upload or replace a product image").WithDescription("Accepts multipart/form-data field image containing a signature-validated JPEG, PNG, or WebP file up to 5 MB.")
  .Produces<VendorProductDetails>().ProducesProblem(StatusCodes.Status400BadRequest);
vendorDashboard.MapDelete("/products/{id:guid}/image",async(Guid id,VendorMarketplaceService service,CancellationToken ct)=>{await service.RemoveProductImage(id,ct);return Results.NoContent();})
    .WithSummary("Remove a product image").Produces(StatusCodes.Status204NoContent);
vendorDashboard.MapDelete("/products/{id:guid}",async(Guid id,VendorMarketplaceService service,CancellationToken ct)=>{await service.DeleteProduct(id,ct);return Results.NoContent();})
    .WithSummary("Delete a product").Produces(StatusCodes.Status204NoContent);
vendorDashboard.MapGet("/promotions",async(int? page,int? pageSize,MarketplaceEngagementService service,CancellationToken ct)=>Results.Ok(await service.MyPromotions(page??1,pageSize??20,ct)))
    .WithSummary("List all vendor promotions including scheduled, inactive, and expired offers").Produces<PagedVendorPromotions>();
vendorDashboard.MapPost("/promotions",async(SaveVendorPromotion request,MarketplaceEngagementService service,CancellationToken ct)=>Results.Created("",await service.CreatePromotion(request,ct)))
    .WithSummary("Create a time-bounded promotional price for a store product").Produces<VendorPromotionDetails>(StatusCodes.Status201Created);
vendorDashboard.MapPut("/promotions/{id:guid}",async(Guid id,SaveVendorPromotion request,MarketplaceEngagementService service,CancellationToken ct)=>Results.Ok(await service.UpdatePromotion(id,request,ct)))
    .WithSummary("Update a product promotion").Produces<VendorPromotionDetails>();
vendorDashboard.MapDelete("/promotions/{id:guid}",async(Guid id,MarketplaceEngagementService service,CancellationToken ct)=>{await service.DeletePromotion(id,ct);return Results.NoContent();})
    .WithSummary("Delete a product promotion").Produces(StatusCodes.Status204NoContent);
vendorDashboard.MapGet("/orders",async(int? page,int? pageSize,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.MyOrders(true,page??1,pageSize??20,ct)))
    .WithSummary("List orders received by the vendor").Produces<PagedVendorOrders>();
vendorDashboard.MapGet("/orders/{id:guid}/tracking",async(Guid id,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.TrackOrder(id,true,ct)))
    .WithSummary("Track vendor preparation and linked runner delivery progress").Produces<MarketplaceOrderTracking>();
vendorDashboard.MapPut("/orders/{id:guid}/status",async(Guid id,UpdateVendorOrderStatus request,VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.UpdateOrder(id,request,ct)))
    .WithSummary("Accept, prepare, ready, complete, or cancel an order").Produces<VendorOrderDetails>();
vendorDashboard.MapGet("/analytics",async(VendorMarketplaceService service,CancellationToken ct)=>Results.Ok(await service.Analytics(ct)))
    .WithSummary("Get product, order, revenue, and top-product performance").Produces<VendorAnalytics>();

customerRunnerDiscovery.MapGet("/nearby", async (decimal latitude, decimal longitude,
        decimal? radiusKm, RunnerSpecialty[]? specialties, int? page, int? pageSize,
        CustomerRunnerDiscoveryService service, CancellationToken ct) =>
        Results.Ok(await service.Nearby(latitude, longitude, radiusKm ?? 15m,
            specialties, page ?? 1, pageSize ?? 20, ct)))
    .WithSummary("List verified online runners near a customer")
    .WithDescription("Uses distance and locations updated in the last 15 minutes. Repeat the specialties query parameter to match any selected specialty. Exact coordinates are not disclosed.")
    .Produces<PagedNearbyRunners>()
    .ProducesProblem(StatusCodes.Status400BadRequest);

// Return the curated customer categories represented by the mobile UI.
errands.MapGet(
        "/categories",
        () => Results.Ok(ErrandCategoryCatalog.All))
    .WithTags("Customer errands")
    .WithSummary("List supported errand categories")
    .Produces<IReadOnlyList<ErrandCategoryDetails>>()
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

// List the signed-in customer's active errands, history, or both.
errands.MapGet(
        "/",
        async (ErrandService service, CancellationToken ct, bool? active = null,
            int? pageNumber = null, int? page = null, int pageSize = 20) =>
            Results.Ok(await service.List(active, pageNumber ?? page ?? 1, pageSize, ct)))
    .WithTags("Customer errands")
    .WithSummary("List the customer's errands")
    .WithDescription("Set active=true for current activity, false for history, or omit it for both. pageNumber defaults to 1 and pageSize defaults to 20; page remains accepted for older clients.")
    .Produces<PagedErrands>()
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapGet(
        "/active",
        async (ErrandService service, CancellationToken ct, int pageNumber = 1, int pageSize = 20) =>
            Results.Ok(await service.List(true, pageNumber, pageSize, ct)))
    .WithTags("Customer errands")
    .WithSummary("List the customer's active errands")
    .WithDescription("Returns unpaid, matching, assigned, in-progress, and awaiting-confirmation errands owned by the signed-in customer. Unpaid entries may be permanently deleted.")
    .Produces<PagedErrands>()
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapGet(
        "/history",
        async (ErrandService service, CancellationToken ct, int pageNumber = 1, int pageSize = 20) =>
            Results.Ok(await service.List(false, pageNumber, pageSize, ct)))
    .WithTags("Customer errands")
    .WithSummary("List the customer's errand history")
    .WithDescription("Returns completed, cancelled, and failed errands owned by the signed-in customer.")
    .Produces<PagedErrands>()
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

// Privacy-safe global search: only the signed-in customer's data is searched.
app.MapGet(
        "/api/v1/search",
        async (ErrandService errandService, UserPreferenceService preferenceService,
            CancellationToken ct, string? query = null, int pageNumber = 1, int pageSize = 20) =>
        {
            var term = query?.Trim() ?? string.Empty;
            var matchingErrands = await errandService.Search(term, pageNumber, pageSize, ct);
            var matchingLocations = await preferenceService.Search(term, ct);
            return Results.Ok(new GlobalSearchResults(term, matchingErrands,
                matchingLocations, ErrandCategoryCatalog.Search(term)));
        })
    .WithTags("Global search")
    .WithSummary("Search across the customer's ErrandRuns data")
    .WithDescription("Searches the signed-in customer's errand titles, providers, instructions, stop addresses, item names, saved locations, and the public category catalog. It never exposes another customer's private data.")
    .Produces<GlobalSearchResults>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

// Create a new errand.
errands.MapPost(
        "/",
        async (
            CreateErrand command,
            ErrandService service,
            CancellationToken ct) =>
            Results.Created(
                "",
                await service.Create(command, ct)))
    .WithTags("Errands")
    .WithSummary("Create an errand")
    .WithDescription(
        "Creates a customer-owned errand with one or more ordered stops. " +
        "Single-location errands do not require a Delivery stop; add more stops only when the task uses additional locations.")
    .Produces<ErrandSummary>(StatusCodes.Status201Created)
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(
        policy => policy.RequireRole("Customer"));

// Return the full route, items, estimate, and progress for a customer-owned errand.
errands.MapGet(
        "/{id:guid}",
        async (Guid id, ErrandService service, CancellationToken ct) =>
            Results.Ok(await service.Get(id, ct)))
    .WithTags("Customer errands")
    .WithSummary("Get an errand")
    .Produces<ErrandDetails>()
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapPut("/{id:guid}", async (Guid id, CreateErrand command,
        ErrandService service, CancellationToken ct) =>
        Results.Ok(await service.UpdateUnpaid(id, command, ct)))
    .WithTags("Customer errands")
    .WithSummary("Update an unpaid errand")
    .WithDescription("Replaces the route, items, schedule and details, recalculates the service fee, and invalidates an older pending checkout. Only Draft, PendingEstimate, or PendingPayment errands can be updated. Marketplace food orders must be changed in the cart before placing the order.")
    .Produces<ErrandDetails>()
    .ProducesProblem(StatusCodes.Status400BadRequest)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapGet(
        "/{id:guid}/estimate",
        async (Guid id, ErrandService service, CancellationToken ct) =>
            Results.Ok(await service.GetEstimate(id, ct)))
    .WithTags("Customer errands")
    .WithSummary("Get the server-calculated estimate")
    .Produces<ErrandEstimate>()
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

// Initialize and verify customer checkout through Paystack (or the
// Development-only simulated gateway when Paystack is disabled).
errands.MapPost(
        "/{id:guid}/payments",
        async (Guid id, InitializeErrandPayment request, HttpContext context,
            CustomerPaymentService service, CancellationToken ct) =>
        {
            var payment = await service.Initialize(
                id,
                request,
                context.Request.Headers["Idempotency-Key"].ToString(),
                ct);
            return Results.Created(
                $"/api/v1/errands/{id}/payments/{payment.Id}",
                payment);
        })
    .WithTags("Customer payments")
    .WithSummary("Initialize payment for an errand")
    .WithDescription(
        "Requires an Idempotency-Key header. Returns Paystack's hosted authorization URL for card, " +
        "bank_transfer, or ussd. In Development with Paystack disabled, returns developmentMode=true " +
        "and the verify endpoint safely simulates success.")
    .Produces<ErrandPaymentDetails>(StatusCodes.Status201Created)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .ProducesProblem(StatusCodes.Status502BadGateway)
    .ProducesProblem(StatusCodes.Status503ServiceUnavailable)
    .RequireRateLimiting("sensitive")
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapGet(
        "/{id:guid}/payments",
        async (Guid id, CustomerPaymentService service, CancellationToken ct) =>
            Results.Ok(await service.GetCurrent(id, ct)))
    .WithTags("Customer payments")
    .WithSummary("Get the current payment for an errand")
    .Produces<ErrandPaymentDetails>()
    .ProducesProblem(StatusCodes.Status404NotFound)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapGet(
        "/{id:guid}/payments/{paymentId:guid}",
        async (Guid id, Guid paymentId, CustomerPaymentService service, CancellationToken ct) =>
            Results.Ok(await service.Get(id, paymentId, ct)))
    .WithTags("Customer payments")
    .WithSummary("Get an errand payment")
    .Produces<ErrandPaymentDetails>()
    .ProducesProblem(StatusCodes.Status404NotFound)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapPost(
        "/{id:guid}/payments/{paymentId:guid}/verify",
        async (Guid id, Guid paymentId, CustomerPaymentService service, CancellationToken ct) =>
            Results.Ok(await service.Verify(id, paymentId, ct)))
    .WithTags("Customer payments")
    .WithSummary("Verify an errand payment")
    .WithDescription(
        "Verifies the provider reference, amount, and currency server-to-server. " +
        "Only verified success moves the errand to PaymentConfirmed.")
    .Produces<ErrandPaymentDetails>()
    .ProducesProblem(StatusCodes.Status409Conflict)
    .ProducesProblem(StatusCodes.Status502BadGateway)
    .RequireRateLimiting("sensitive")
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapGet(
        "/{id:guid}/tracking",
        async (Guid id, ErrandService service, CancellationToken ct) =>
            Results.Ok(await service.Track(id, ct)))
    .WithTags("Customer errands")
    .WithSummary("Get live errand progress")
    .WithDescription("Returns current stop progress. Runner coordinates require the future tracking-session integration.")
    .Produces<ErrandTracking>()
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapPost(
        "/{id:guid}/cancel",
        async (Guid id, ErrandService service, CancellationToken ct) =>
            Results.Ok(await service.Cancel(id, ct)))
    .WithTags("Customer errands")
    .WithSummary("Cancel an errand")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapDelete(
        "/{id:guid}",
        async (Guid id, ErrandService service, CancellationToken ct) =>
        {
            await service.DeleteUnpaid(id, ct);
            return Results.NoContent();
        })
    .WithTags("Customer errands")
    .WithSummary("Delete an unpaid errand")
    .WithDescription(
        "Permanently deletes a customer-owned errand only while it is Draft, PendingEstimate, or PendingPayment. " +
        "Paid or active errands must use cancellation instead.")
    .Produces(StatusCodes.Status204NoContent)
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

errands.MapPost(
        "/{id:guid}/confirm-completion",
        async (Guid id, ErrandService service, CancellationToken ct) =>
            Results.Ok(await service.ConfirmCompletion(id, ct)))
    .WithTags("Customer errands")
    .WithSummary("Confirm delivery and complete an errand")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(policy => policy.RequireRole("Customer"));

// Match an errand with an available runner.
errands.MapPost(
        "/{id:guid}/match",
        async (
            Guid id,
            ErrandService service,
            CancellationToken ct) =>
            Results.Ok(await service.Match(id, ct)))
    .WithTags("Errands")
    .WithSummary("Match an errand to a runner")
    .WithDescription(
        "Offers a paid errand to an available runner who has not declined it. " +
        "The runner stays available until they accept.")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(
        policy => policy.RequireRole("Customer"));

// Allow the assigned runner to accept an errand.
errands.MapPost(
        "/{id:guid}/accept",
        async (
            Guid id,
            ErrandService service,
            CancellationToken ct) =>
            Results.Ok(await service.Accept(id, ct)))
    .WithTags("Errand execution")
    .WithSummary("Accept a matched errand")
    .WithDescription(
        "Lets the runner assigned to the errand accept it.")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(
        policy => policy.RequireRole("Runner"));

// Start the next pending stop.
errands.MapPost(
        "/{id:guid}/stops/{stopId:guid}/start",
        async (
            Guid id,
            Guid stopId,
            ErrandService service,
            CancellationToken ct) =>
            Results.Ok(
                await service.StartStop(id, stopId, ct)))
    .WithTags("Errand execution")
    .WithSummary("Start the next stop")
    .WithDescription(
        "Starts the specified next pending stop. Only the assigned runner " +
        "can call this after beginning the journey.")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(
        policy => policy.RequireRole("Runner"));

// Complete the currently active stop.
errands.MapPost(
        "/{id:guid}/stops/{stopId:guid}/complete",
        async (
            Guid id,
            Guid stopId,
            ErrandService service,
            CancellationToken ct) =>
            Results.Ok(
                await service.CompleteStop(id, stopId, ct)))
    .WithTags("Errand execution")
    .WithSummary("Complete the active stop")
    .WithDescription(
        "Completes the currently active stop. Only the assigned runner " +
        "can call this.")
    .Produces<ErrandSummary>()
    .ProducesProblem(StatusCodes.Status401Unauthorized)
    .ProducesProblem(StatusCodes.Status403Forbidden)
    .ProducesProblem(StatusCodes.Status404NotFound)
    .ProducesProblem(StatusCodes.Status409Conflict)
    .RequireAuthorization(
        policy => policy.RequireRole("Runner"));

// Start the web application and begin accepting HTTP requests.
static string LoginDeviceName(HttpContext context)
{
    var device = context.Request.Headers["X-Device-Name"].ToString().Trim();
    if (string.IsNullOrWhiteSpace(device)) device = "this device";
    return device.Length <= 120 ? device : device[..120];
}

app.Run();

/// <summary>
/// Issues stateless JWT access tokens that are validated by the JWT bearer middleware.
/// </summary>
public sealed class JwtTokenIssuer(IConfiguration configuration,ErrandRunsDbContext db,IClock clock)
{
    public async Task<AuthenticationResponse> Issue(AccountDetails account, HttpContext context,
        CancellationToken ct = default, DateTimeOffset? authorizedAt = null)
    {
        var issuedAt = clock.UtcNow;
        var verifiedAt = authorizedAt ?? issuedAt;
        if (!await db.Users.AnyAsync(user => user.Id == account.Id && !user.IsDisabled &&
                (user.LastDisabledAt == null || verifiedAt > user.LastDisabledAt), ct))
            throw new UnauthorizedAccessException("Account is inactive.");

        // Read JWT configuration values.
        var jwt = configuration.GetSection("Jwt");

        var key =
            jwt["SigningKey"]
            ?? throw new InvalidOperationException(
                "Jwt:SigningKey is required.");

        // Determine when the access token should expire.
        var expiresAt =
            clock.UtcNow.AddMinutes(jwt.GetValue<int?>("AccessTokenMinutes") ?? 15);
        var refreshExpiresAt=clock.UtcNow.AddDays(jwt.GetValue<int?>("RefreshTokenDays")??30);
        var refreshToken=WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(48));
        var session=new AccountSession(Guid.NewGuid(),account.Id,Hash(refreshToken),
            context.Request.Headers["X-Device-Name"].ToString(),context.Request.Headers["X-Device-Platform"].ToString(),
            context.Request.Headers.UserAgent.ToString(),ClientIpAddressResolver.Format(context.Connection.RemoteIpAddress)??"Unknown",issuedAt,refreshExpiresAt);
        db.AccountSessions.Add(session);await db.SaveChangesAsync(ct);

        // Carry all Identity roles and their IAM permission grants in the token.
        // This permits a staff account to retain its Customer/Runner role while
        // receiving a narrowly scoped administrative role.
        var roleRows = await db.UserRoles.Where(link => link.UserId == account.Id)
            .Join(db.Roles, link => link.RoleId, role => role.Id,
                (link, role) => new { role.Id, role.Name }).ToListAsync(ct);
        var roleNames = roleRows.Select(x => x.Name!).Distinct(StringComparer.Ordinal).ToArray();
        var permissionValues = roleRows.Count == 0
            ? []
            : await db.RoleClaims.Where(claim => roleRows.Select(role => role.Id).Contains(claim.RoleId) &&
                    claim.ClaimType == "permission")
                .Select(claim => claim.ClaimValue!).Distinct().ToArrayAsync(ct);
        var claims = new List<Claim>
        {
                new Claim(
                    JwtRegisteredClaimNames.Sub,
                    account.Id.ToString()),

                new Claim(
                    JwtRegisteredClaimNames.Name,
                    account.DisplayName),

                new Claim(
                    JwtRegisteredClaimNames.Email,
                    account.Email),

                new Claim("sid",session.Id.ToString()),
                new Claim(JwtRegisteredClaimNames.Jti,Guid.NewGuid().ToString())
        };
        claims.AddRange(roleNames.Select(role => new Claim("role", role)));
        claims.AddRange(permissionValues.Where(value => value is not null)
            .Select(value => new Claim("permission", value!)));

        // Create the JWT and sign it using the configured symmetric key.
        var token =
            new JwtSecurityToken(
                issuer: jwt["Issuer"],
                audience: jwt["Audience"],
                claims: claims,
                expires: expiresAt.UtcDateTime,
                signingCredentials:
                    new SigningCredentials(
                        new SymmetricSecurityKey(
                            Encoding.UTF8.GetBytes(key)),
                        SecurityAlgorithms.HmacSha256));

        // Serialize the JWT into a string that can be returned to the client.
        return new AuthenticationResponse(
            new JwtSecurityTokenHandler().WriteToken(token),
            "Bearer",
            expiresAt,
            account,
            refreshToken,
            refreshExpiresAt,
            session.Id);
    }
    public async Task<AuthenticationResponse> Refresh(string refreshToken,HttpContext context,IAuthenticationService accounts,CancellationToken ct)
    {
        var hash=Hash(refreshToken);var now=clock.UtcNow;
        var session=await db.AccountSessions.SingleOrDefaultAsync(x=>x.RefreshTokenHash==hash,ct);
        if(session is null||!session.IsActive(now))throw new UnauthorizedAccessException("Refresh token is invalid or expired.");
        var account=await accounts.GetAccount(session.UserId,ct)??throw new UnauthorizedAccessException();
        if (account.IsDisabled || !await db.Users.AnyAsync(user => user.Id == session.UserId && !user.IsDisabled &&
                (user.LastDisabledAt == null || session.CreatedAt > user.LastDisabledAt), ct))
            throw new UnauthorizedAccessException("Account or session is inactive.");
        session.Revoke(now);await db.SaveChangesAsync(ct);
        return await Issue(account, context, ct, session.CreatedAt);
    }
    public static string Hash(string token)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

/// <summary>
/// Represents the successful response returned after registration or login.
/// </summary>
public sealed record AuthenticationResponse(
    string AccessToken,
    string TokenType,
    DateTimeOffset ExpiresAt,
    AccountDetails Account,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    Guid SessionId);
public sealed record RefreshAccessToken(string RefreshToken);
public sealed record SessionDetails(Guid Id,string DeviceName,string Platform,string IpAddress,DateTimeOffset CreatedAt,DateTimeOffset LastSeenAt,DateTimeOffset ExpiresAt,bool IsCurrent);
public sealed record TwoFactorRequired(Guid ChallengeId,string Method,DateTimeOffset ExpiresAt,string? DevelopmentCode=null);
public sealed record VerifyLoginTwoFactor(Guid ChallengeId,string Code);
public sealed record SecuritySettings(bool SmsTwoFactorEnabled,bool AuthenticatorAppEnabled,DateTimeOffset? PasswordChangedAt);
public sealed record AuthenticatorSetup(string SharedKey,string OtpAuthUri);
public sealed record EnableAuthenticator(string Code);
public sealed record DisableAuthenticator(string CurrentPassword);
public sealed record SetSmsTwoFactor(bool Enabled,string CurrentPassword);
public sealed record RecoveryCodes(IReadOnlyList<string> Codes);
public static class SecurityCode
{
    public static string Hash(IConfiguration configuration,Guid id,string code)
    {var key=configuration["Jwt:SigningKey"]??throw new InvalidOperationException();return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(key),Encoding.UTF8.GetBytes($"{id:N}:{code}")));}
    public static bool Verify(IConfiguration configuration,Guid id,string code,string expected)
    {try{return CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Hash(configuration,id,code)),Convert.FromHexString(expected));}catch(FormatException){return false;}}
}

/// <summary>
/// Provides access to information about the currently authenticated HTTP user.
/// </summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor)
    : ICurrentUser
{
    // Extract the authenticated user's ID from the JWT NameIdentifier claim.
    public Guid UserId =>
        Guid.TryParse(
            accessor.HttpContext?
                .User
                .FindFirstValue(JwtRegisteredClaimNames.Sub),
            out var id)
            ? id
            : throw new UnauthorizedAccessException();

    // Check whether the currently authenticated user belongs to a role.
    public bool IsInRole(string role) =>
        accessor.HttpContext?.User.IsInRole(role) == true;
}

// Expose the Program class for integration tests and other tooling.
public partial class Program;

public sealed class UpdateProfileForm
{
    public string DisplayName { get; init; } = string.Empty;
    public string? PhoneNumber { get; init; }
    public string? Bio { get; init; }
    public IFormFile? ProfilePicture { get; init; }
}
