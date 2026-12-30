using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using ErrandRuns.Api;
using ErrandRuns.Application;
using ErrandRuns.Domain.Common;
using ErrandRuns.Domain.Communications;
using ErrandRuns.Domain.Errands;
using ErrandRuns.Domain.Runners;
using ErrandRuns.Domain.Security;
using ErrandRuns.Domain.Vendors;
using ErrandRuns.Infrastructure;
using ErrandRuns.Infrastructure.Configuration;
using ErrandRuns.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ErrandRuns.IntegrationTests;

public sealed class AdminDashboardIamTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> app;

    public AdminDashboardIamTests(WebApplicationFactory<Program> factory) => app = factory.WithWebHostBuilder(builder =>
    {
        var testId = Guid.NewGuid().ToString("N");
        builder.UseEnvironment("Testing");
        builder.ConfigureTestServices(services => services.AddDbContext<ErrandRunsDbContext>(options =>
            options.UseInMemoryDatabase($"AdminDashboardIamTests-{testId}")));
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Database:Provider"] = "InMemory",
                ["ExternalServices:Paystack:Enabled"] = "false",
                ["PrivateDocuments:RootPath"] = Path.Combine(Path.GetTempPath(), "errandruns-tests", testId)
            }));
    });

    [Fact]
    public async Task Admin_can_download_verification_documents_from_the_queue()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = app.CreateClient();
        using var runner = app.CreateClient();
        using var legacyRunner = app.CreateClient();
        var (adminId, email, _) = await Register(admin, "customers", ct);
        var (runnerId, _, runnerToken) = await Register(runner, "runners", ct);
        var (legacyRunnerId, _, legacyToken) = await Register(legacyRunner, "runners", ct);
        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        byte[] pdf = "%PDF-1.4"u8.ToArray();
        using (var scope = app.Services.CreateScope())
        {
            await AdminPermissions.SeedRoles(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var staff = await users.FindByIdAsync(adminId.ToString());
            Assert.NotNull(staff);
            Assert.True((await users.AddToRoleAsync(staff, "Admin")).Succeeded);
            var storage = scope.ServiceProvider.GetRequiredService<IPrivateDocumentStorage>();
            var identity = await storage.Save(runnerId, "government-id", new DocumentUpload(png, "image/png", "id.png"), ct);
            var ownership = await storage.Save(runnerId, "vehicle-ownership", new DocumentUpload(pdf, "application/pdf", "ownership.pdf"), ct);
            var verification = new RunnerVerification(runnerId);
            verification.SetIdentity(GovernmentIdType.DriversLicense, identity);
            verification.SetVehicle(RunnerVehicleType.Car, "ABC123", "Test car", ownership);
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            db.Runners.Single(x => x.UserId == runnerId).SetSpecialties([RunnerSpecialty.DoorToDoorDelivery]);
            db.RunnerVerifications.Add(verification);
            await db.SaveChangesAsync(ct);
        }
        using var login = await admin.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = email, password = "ValidPass123" }, ct);
        login.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("accessToken").GetString());
        runner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", runnerToken);
        legacyRunner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", legacyToken);

        using var submitted = await runner.PostAsync("/api/v1/runners/me/verifications/submit", null, ct);
        submitted.EnsureSuccessStatusCode();
        using var legacySubmitted = await legacyRunner.PostAsync("/api/v1/runners/me/verification/submit", null, ct);
        legacySubmitted.EnsureSuccessStatusCode();
        foreach (var client in new[] { runner, legacyRunner })
        {
            using var inbox = await ReadList(client, "/api/v1/notifications?unreadOnly=true&page=1&pageSize=20", ct);
            Assert.Single(inbox.RootElement.GetProperty("items").EnumerateArray(),
                x => x.GetProperty("title").GetString() == "Verification submitted");
        }
        using var feed = await ReadList(admin, "/api/v1/admin/notifications?category=RunnerVerification", ct);
        Assert.Equal(new[] { runnerId, legacyRunnerId }.Order(), feed.RootElement.GetProperty("items").EnumerateArray()
            .Where(x => x.GetProperty("title").GetString() == "Verification submitted")
            .Select(x => x.GetProperty("resourceId").GetGuid()).Order());

        using var queue = await ReadList(admin, "/api/v1/admin/runner-verifications?page=1&pageSize=20", ct);
        var item = Assert.Single(queue.RootElement.GetProperty("items").EnumerateArray());
        var identityUrl = item.GetProperty("identityDocumentUrl").GetString();
        using var directory = await ReadList(admin, "/api/v1/admin/runners?pageSize=1", ct);
        Assert.Equal(legacyRunnerId, Assert.Single(directory.RootElement.GetProperty("items").EnumerateArray()).GetProperty("userId").GetGuid());
        using var earlier = await ReadList(admin, "/api/v1/admin/runners?page=2&pageSize=1", ct);
        var runnerRow = Assert.Single(earlier.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(runnerId, runnerRow.GetProperty("userId").GetGuid());
        Assert.Equal("Submitted", runnerRow.GetProperty("verificationStatus").GetString());
        Assert.False(runnerRow.GetProperty("isApproved").GetBoolean());
        Assert.False(runnerRow.GetProperty("joinedAtIsEstimated").GetBoolean());
        Assert.Equal(identityUrl, runnerRow.GetProperty("verification").GetProperty("identityDocumentUrl").GetString());
        Assert.Equal("ABC123", runnerRow.GetProperty("verification").GetProperty("vehiclePlateNumber").GetString());
        using var denied = await runner.GetAsync(identityUrl, ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var image = await admin.GetAsync(identityUrl, ct);
        image.EnsureSuccessStatusCode();
        Assert.Equal(png, await image.Content.ReadAsByteArrayAsync(ct));
        using var document = await admin.GetAsync(item.GetProperty("ownershipDocumentUrl").GetString(), ct);
        document.EnsureSuccessStatusCode();
        Assert.Equal("application/pdf", document.Content.Headers.ContentType?.MediaType);
        Assert.Equal(pdf, await document.Content.ReadAsByteArrayAsync(ct));
        Assert.True(document.Headers.CacheControl?.NoStore);
    }

    [Fact]
    public async Task AdminDispatch_creates_pays_and_manually_offers_an_errand()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = app.CreateClient();
        using var customer = app.CreateClient();
        using var runner = app.CreateClient();
        var (adminId, adminEmail, _) = await Register(admin, "customers", ct);
        var (customerId, _, customerToken) = await Register(customer, "customers", ct);
        var (runnerId, runnerEmail, runnerToken) = await Register(runner, "runners", ct);
        var openErrandId = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            await AdminPermissions.SeedRoles(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var staff = await users.FindByIdAsync(adminId.ToString());
            Assert.NotNull(staff);
            Assert.True((await users.AddToRoleAsync(staff, "Admin")).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            var profile = db.Runners.Single(x => x.UserId == runnerId);
            profile.SubmitVerification();
            profile.Approve();
            profile.SetAvailable(true);
            profile.SetSpecialties([RunnerSpecialty.GroceryShopping]);
            profile.UpdateLocation(6.45m, 3.47m, DateTimeOffset.UtcNow.AddMinutes(-8));
            var open = new Errand(openErrandId, customerId, "Nearby grocery run", ErrandCategory.Grocery);
            open.AddStop(new ErrandStop(Guid.NewGuid(), 1, StopType.Shopping, "Market Road", new GeoPoint(6.45m, 3.47m), null));
            open.RequestEstimate();
            open.SetEstimate();
            open.ConfirmPayment();
            db.Errands.Add(open);
            await db.SaveChangesAsync(ct);
        }
        using var login = await admin.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = adminEmail, password = "ValidPass123" }, ct);
        login.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("accessToken").GetString());
        customer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", customerToken);
        runner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", runnerToken);

        using var listedUsers = await ReadList(admin, $"/api/v1/admin/users?search={runnerEmail}", ct);
        Assert.Equal("GroceryShopping", Assert.Single(Assert.Single(listedUsers.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("specialties").EnumerateArray()).GetString());
        using var listedRunners = await ReadList(admin, "/api/v1/admin/runners?status=Available", ct);
        var listedRunner = Assert.Single(listedRunners.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("userId").GetGuid() == runnerId);
        Assert.Equal("GroceryShopping", Assert.Single(listedRunner.GetProperty("specialties").EnumerateArray()).GetString());
        using var discovery = await ReadList(customer, "/api/v1/customers/runners/nearby?latitude=6.45&longitude=3.47&radiusKm=25", ct);
        Assert.Contains(discovery.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("runnerId").GetGuid() == runnerId);

        const string root = "/api/v1/admin/errands";
        using var created = await admin.PostAsJsonAsync(root, new { customerId, errand = new
        {
            title = "Manually dispatched grocery run", category = "Grocery", merchandiseEstimate = 5000,
            stops = new[] { new { sequence = 1, type = "Shopping", address = "Market Road", latitude = 6.45m, longitude = 3.47m } }
        } }, ct);
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync(ct));
        using var createdBody = JsonDocument.Parse(await created.Content.ReadAsStringAsync(ct));
        var errandId = createdBody.RootElement.GetProperty("id").GetGuid();
        var dispatch = $"{root}/{errandId:D}";
        using var premature = await admin.PostAsJsonAsync($"{dispatch}/assign", new { runnerId }, ct);
        Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);
        using var candidates = await ReadList(admin, $"{dispatch}/eligible-runners", ct);
        Assert.Contains(candidates.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("runnerId").GetGuid() == runnerId);
        using var init = new HttpRequestMessage(HttpMethod.Post, $"{dispatch}/payments/initialize")
        { Content = JsonContent.Create(new { paymentMethod = "card" }) };
        init.Headers.Add("Idempotency-Key", $"admin-{Guid.NewGuid():N}");
        using var initialized = await admin.SendAsync(init, ct);
        Assert.True(initialized.IsSuccessStatusCode, await initialized.Content.ReadAsStringAsync(ct));
        using var payment = JsonDocument.Parse(await initialized.Content.ReadAsStringAsync(ct));
        var paymentId = payment.RootElement.GetProperty("id").GetGuid();
        using var verified = await admin.PostAsync($"{dispatch}/payments/{paymentId:D}/verify", null, ct);
        Assert.True(verified.IsSuccessStatusCode, await verified.Content.ReadAsStringAsync(ct));
        using var confirmed = JsonDocument.Parse(await verified.Content.ReadAsStringAsync(ct));
        Assert.Equal("Confirmed", confirmed.RootElement.GetProperty("status").GetString());
        const string nearby = "/api/v1/runners/me/offers?radiusKm=25";
        using var publicOffers = await ReadList(runner, nearby, ct);
        Assert.Contains(publicOffers.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("errandId").GetGuid() == openErrandId);
        Assert.DoesNotContain(publicOffers.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("errandId").GetGuid() == errandId);
        using var assigned = await admin.PostAsJsonAsync($"{dispatch}/assign", new { runnerId }, ct);
        Assert.True(assigned.IsSuccessStatusCode, await assigned.Content.ReadAsStringAsync(ct));
        using var privateOffers = await ReadList(runner, nearby, ct);
        Assert.Contains(privateOffers.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("errandId").GetGuid() == errandId);
    }

    [Fact]
    public async Task Vendor_wallet_credits_the_paid_subtotal_once_after_delivery_and_masks_bank_details()
    {
        var ct = TestContext.Current.CancellationToken;
        using var vendorClient = app.CreateClient();
        using var customer = app.CreateClient();
        var (vendorOwnerId, _, vendorToken) = await Register(vendorClient, "vendors", ct);
        var (customerId, _, customerToken) = await Register(customer, "customers", ct);
        var (runnerId, _, _) = await Register(customer, "runners", ct);
        vendorClient.DefaultRequestHeaders.Authorization = new("Bearer", vendorToken);
        customer.DefaultRequestHeaders.Authorization = new("Bearer", customerToken);

        var errandId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            var vendor = new Vendor(Guid.NewGuid(), vendorOwnerId, "Wallet Store", VendorType.Grocery, "Market Road", 6.5m, 3.4m, now);
            vendor.Review(true, now);
            db.Vendors.Add(vendor);
            db.VendorOrders.Add(new VendorOrder(Guid.NewGuid(), vendor.Id, customerId, errandId, "Market Road", 6.5m, 3.4m, 8000m, 2000m, null, now));
            var cancelledErrand = new Errand(Guid.NewGuid(), customerId, "Unpaid marketplace order", ErrandCategory.Grocery);
            cancelledErrand.Cancel(customerId);
            db.Errands.Add(cancelledErrand);
            var unpaidOrder = new VendorOrder(Guid.NewGuid(), vendor.Id, customerId, cancelledErrand.Id, "Market Road", 6.5m, 3.4m, 50000m, 5100m, null, now);
            unpaidOrder.ChangeStatus(VendorOrderStatus.Accepted, now);
            unpaidOrder.ChangeStatus(VendorOrderStatus.Preparing, now);
            unpaidOrder.ChangeStatus(VendorOrderStatus.ReadyForPickup, now);
            unpaidOrder.ChangeStatus(VendorOrderStatus.Completed, now);
            db.VendorOrders.Add(unpaidOrder);
            var stopId = Guid.NewGuid();
            var errand = new Errand(errandId, customerId, "Wallet order", ErrandCategory.Grocery);
            errand.AddStop(new ErrandStop(stopId, 1, StopType.Delivery, "Market Road", new GeoPoint(6.5m, 3.4m), null));
            errand.RequestEstimate();
            errand.SetEstimate(new Money(2000m), new Money(8000m));
            errand.ConfirmPayment();
            errand.BeginMatching();
            errand.AssignRunner(runnerId);
            errand.Accept(runnerId);
            errand.StartJourney(runnerId);
            errand.StartStop(runnerId, stopId);
            errand.CompleteStop(runnerId, stopId, now);
            db.Errands.Add(errand);
            var runner = db.Runners.Single(x => x.UserId == runnerId);
            runner.SubmitVerification();
            runner.Approve();
            runner.SetAvailable(true);
            runner.Assign();
            var payment = new ErrandRuns.Domain.Payments.Payment(Guid.NewGuid(), errandId, customerId, new Money(10000m), Guid.NewGuid().ToString("N"), now);
            payment.SetProviderIntent("Development", "card", "tx-wallet", null, null, now);
            payment.Confirm("tx-wallet", now);
            db.Payments.Add(payment);
            await db.SaveChangesAsync(ct);
        }

        const string vendorRoot = "/api/v1/vendors/me";
        using var banks = await ReadList(vendorClient, $"{vendorRoot}/payout-banks", ct);
        Assert.Contains(banks.RootElement.EnumerateArray(), x => x.GetProperty("code").GetString() == "044");
        using var bank = await vendorClient.PutAsJsonAsync($"{vendorRoot}/payout-account",
            new { bankCode = "044", accountNumber = "0123456789" }, ct);
        bank.EnsureSuccessStatusCode();
        using var bankDetails = await ReadList(vendorClient, $"{vendorRoot}/payout-account", ct);
        Assert.Equal("******6789", bankDetails.RootElement.GetProperty("maskedAccountNumber").GetString());
        Assert.False(bankDetails.RootElement.TryGetProperty("recipientCode", out _));

        using var before = await ReadList(vendorClient, $"{vendorRoot}/wallet", ct);
        Assert.Equal(0m, before.RootElement.GetProperty("availableBalance").GetProperty("amount").GetDecimal());
        using var analyticsBefore = await ReadList(vendorClient, $"{vendorRoot}/analytics", ct);
        Assert.Equal(2, analyticsBefore.RootElement.GetProperty("orderCount").GetInt32());
        Assert.Equal(0, analyticsBefore.RootElement.GetProperty("completedOrderCount").GetInt32());
        Assert.Equal(0m, analyticsBefore.RootElement.GetProperty("grossRevenue").GetDecimal());
        var completion = $"/api/v1/errands/{errandId:D}/confirm-completion";
        using var completed = await customer.PostAsync(completion, null, ct);
        completed.EnsureSuccessStatusCode();
        using var duplicate = await customer.PostAsync(completion, null, ct);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        using var wallet = await ReadList(vendorClient, $"{vendorRoot}/wallet", ct);
        Assert.Equal(8000m, wallet.RootElement.GetProperty("availableBalance").GetProperty("amount").GetDecimal());
        var entry = Assert.Single(wallet.RootElement.GetProperty("transactions").EnumerateArray());
        Assert.Equal(10000m, entry.GetProperty("grossAmount").GetDecimal());
        Assert.Equal(2000m, entry.GetProperty("serviceFee").GetDecimal());
        Assert.Equal(8000m, entry.GetProperty("netAmount").GetDecimal());
        using var analyticsAfter = await ReadList(vendorClient, $"{vendorRoot}/analytics", ct);
        Assert.Equal(1, analyticsAfter.RootElement.GetProperty("completedOrderCount").GetInt32());
        Assert.Equal(8000m, analyticsAfter.RootElement.GetProperty("grossRevenue").GetDecimal());
        using var forbidden = await customer.GetAsync($"{vendorRoot}/wallet", ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        async Task<HttpResponseMessage> Withdraw(decimal amount, string key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{vendorRoot}/payouts") { Content = JsonContent.Create(new { amount }) };
            request.Headers.Add("Idempotency-Key", key);
            return await vendorClient.SendAsync(request, ct);
        }

        using var withdrawn = await Withdraw(3000m, "wallet-withdrawal-01");
        Assert.Equal(HttpStatusCode.Accepted, withdrawn.StatusCode);
        using var withdrawal = JsonDocument.Parse(await withdrawn.Content.ReadAsStringAsync(ct));
        var withdrawalId = withdrawal.RootElement.GetProperty("id").GetGuid();
        Assert.Equal("Paid", withdrawal.RootElement.GetProperty("status").GetString());
        Assert.Equal("development", withdrawal.RootElement.GetProperty("environment").GetString());
        using var repeated = await Withdraw(3000m, "wallet-withdrawal-01");
        using var repeatedBody = JsonDocument.Parse(await repeated.Content.ReadAsStringAsync(ct));
        Assert.Equal(withdrawalId, repeatedBody.RootElement.GetProperty("id").GetGuid());
        using var changed = await Withdraw(1m, "wallet-withdrawal-01");
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        using var insufficient = await Withdraw(5000.01m, "wallet-withdrawal-02");
        Assert.Equal(HttpStatusCode.Conflict, insufficient.StatusCode);
        using var history = await ReadList(vendorClient, $"{vendorRoot}/payouts", ct);
        Assert.Equal(withdrawalId, Assert.Single(history.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        using var after = await ReadList(vendorClient, $"{vendorRoot}/wallet", ct);
        Assert.Equal(5000m, after.RootElement.GetProperty("availableBalance").GetProperty("amount").GetDecimal());
    }

    [Fact]
    public async Task Admin_can_email_and_publish_announcements_to_selected_accounts_once_per_dispatch()
    {
        var ct = TestContext.Current.CancellationToken;
        var mail = new CaptureMail();
        using var configuredApp = app.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ExternalServices:Brevo:Enabled"] = "true",
                    ["ExternalServices:Brevo:ApiKey"] = "integration-test-key",
                    ["ExternalServices:Brevo:FromEmail"] = "support@example.com",
                    ["ExternalServices:Brevo:LogoUrl"] = "https://api.example.com/api/v1/branding/email-logo.png"
                }));
            builder.ConfigureServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddHttpClient("Brevo").ConfigurePrimaryHttpMessageHandler(() => mail);
            });
        });
        using var admin = configuredApp.CreateClient();
        using var recipient = configuredApp.CreateClient();
        var (adminId, adminEmail, _) = await Register(admin, "customers", ct);
        var (firstId, firstEmail, firstToken) = await Register(recipient, "customers", ct);
        var (secondId, secondEmail, _) = await Register(recipient, "vendors", ct);
        Assert.Equal(3, mail.Requests.Count);
        using (var welcome = JsonDocument.Parse(mail.Requests[2]))
        {
            var message = welcome.RootElement;
            Assert.Equal("Welcome to ErrandRuns for vendors", message.GetProperty("subject").GetString());
            Assert.Equal(secondEmail, message.GetProperty("messageVersions")[0].GetProperty("to")[0].GetProperty("email").GetString());
            var html = message.GetProperty("htmlContent").GetString();
            Assert.Contains("Set up your store", html);
            Assert.Contains("align=\"center\"", html);
            Assert.Contains("font-family:&quot;Nunito Variable&quot;,Nunito,sans-serif", html);
            Assert.Contains("https://api.example.com/api/v1/branding/email-logo.png", html);
            Assert.Contains("width=\"44\"", html);
            Assert.False(message.TryGetProperty("attachment", out _));
        }
        using var logo = await recipient.GetAsync("/api/v1/branding/email-logo.png", ct);
        Assert.Equal("image/png", logo.Content.Headers.ContentType?.MediaType);
        Assert.Equal(new byte[] { 137, 80, 78, 71 }, (await logo.Content.ReadAsByteArrayAsync(ct))[..4]);
        mail.Requests.Clear();
        using (var scope = configuredApp.Services.CreateScope())
        {
            await AdminPermissions.SeedRoles(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var adminUser = await users.FindByIdAsync(adminId.ToString());
            Assert.NotNull(adminUser);
            Assert.True((await users.AddToRoleAsync(adminUser, "Admin")).Succeeded);
        }

        using var login = await admin.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = adminEmail, password = "ValidPass123" }, ct);
        login.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("accessToken").GetString());
        recipient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", firstToken);
        const string emails = "/api/v1/admin/communications/emails";
        const string announcements = "/api/v1/admin/communications/announcements";
        var email = new { dispatchId = Guid.NewGuid(), recipientUserIds = new[] { firstId, secondId, firstId }, subject = "Service update", body = "Email content <test>\nSee you soon." };
        using var forbidden = await recipient.PostAsJsonAsync(emails, email, ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var unknown = await admin.PostAsJsonAsync(emails, email with { recipientUserIds = [Guid.NewGuid()] }, ct);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var accepted = await admin.PostAsJsonAsync(emails, email, ct);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        using var repeatedEmail = await admin.PostAsJsonAsync(emails, email, ct);
        Assert.Equal(HttpStatusCode.Conflict, repeatedEmail.StatusCode);
        using var payload = JsonDocument.Parse(Assert.Single(mail.Requests));
        var envelopes = payload.RootElement.GetProperty("messageVersions").EnumerateArray();
        Assert.Equal(new[] { firstEmail, secondEmail }.Order(), envelopes.Select(x =>
            Assert.Single(x.GetProperty("to").EnumerateArray()).GetProperty("email").GetString()!).Order());
        Assert.Contains(email.body, payload.RootElement.GetProperty("textContent").GetString());
        Assert.Contains("Email content &lt;test&gt;<br>See you soon.", payload.RootElement.GetProperty("htmlContent").GetString());

        var announcement = new { dispatchId = Guid.NewGuid(), recipientUserIds = new[] { firstId }, title = "Service announcement", body = "In-app content" };
        using var published = await admin.PostAsJsonAsync(announcements, announcement, ct);
        published.EnsureSuccessStatusCode();
        using var repeatedAnnouncement = await admin.PostAsJsonAsync(announcements, announcement, ct);
        Assert.Equal(HttpStatusCode.Conflict, repeatedAnnouncement.StatusCode);
        using var inbox = await ReadList(recipient, "/api/v1/notifications?page=1&pageSize=20", ct);
        var notice = Assert.Single(inbox.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("type").GetString() == "Announcement");
        Assert.Equal("In-app content", notice.GetProperty("body").GetString());
        using var history = await ReadList(admin, "/api/v1/admin/communications?channel=Email&status=Accepted&pageSize=1", ct);
        var historyItem = Assert.Single(history.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(email.dispatchId, historyItem.GetProperty("dispatchId").GetGuid());
        Assert.Equal("Service update", historyItem.GetProperty("title").GetString());
        Assert.Equal(email.body, historyItem.GetProperty("body").GetString());
        using var detail = await ReadList(admin, $"/api/v1/admin/communications/{announcement.dispatchId:D}", ct);
        Assert.Equal("Published", detail.RootElement.GetProperty("status").GetString());
        Assert.Equal("Service announcement", detail.RootElement.GetProperty("title").GetString());
        Assert.Equal("In-app content", detail.RootElement.GetProperty("body").GetString());
        Assert.Equal(firstId, Assert.Single(detail.RootElement.GetProperty("recipientUserIds").EnumerateArray()).GetGuid());
        using var privateHistory = await recipient.GetAsync("/api/v1/admin/communications", ct);
        Assert.Equal(HttpStatusCode.Forbidden, privateHistory.StatusCode);
        using var audit = await ReadList(admin, "/api/v1/admin/audit", ct);
        Assert.Contains("communication.email.accepted", audit.RootElement.GetRawText());
        Assert.Contains("communication.announcement.sent", audit.RootElement.GetRawText());
        Assert.DoesNotContain("Email content", audit.RootElement.GetRawText());

        using var recoveryClient = configuredApp.CreateClient();
        using var reset = await recoveryClient.PostAsJsonAsync("/api/v1/auth/forgot-password",
            new { email = firstEmail.ToUpperInvariant() }, ct);
        var resetBody = await reset.Content.ReadAsStringAsync(ct);
        Assert.True(reset.StatusCode == HttpStatusCode.Accepted, $"Reset returned {reset.StatusCode}: {resetBody}");
        Assert.Empty(resetBody);
        using var unknownReset = await recoveryClient.PostAsJsonAsync("/api/v1/auth/forgot-password",
            new { email = $"{Guid.NewGuid():N}@example.com" }, ct);
        Assert.Equal(HttpStatusCode.Accepted, unknownReset.StatusCode);
        Assert.Equal(2, mail.Requests.Count);
        using var resetMail = JsonDocument.Parse(mail.Requests[1]);
        Assert.Equal("Reset your ErrandRuns password", resetMail.RootElement.GetProperty("subject").GetString());
        Assert.Equal(firstEmail, resetMail.RootElement.GetProperty("messageVersions")[0].GetProperty("to")[0].GetProperty("email").GetString());
        Assert.Contains("Your reset token", resetMail.RootElement.GetProperty("htmlContent").GetString());
        var resetToken = resetMail.RootElement.GetProperty("textContent").GetString()!.Split("\n\n")[2];
        using var changed = await recoveryClient.PostAsJsonAsync("/api/v1/auth/reset-password",
            new { email = firstEmail, token = resetToken, newPassword = "NewValidPass123" }, ct);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        Assert.Equal(3, mail.Requests.Count);
        using var securityNotice = JsonDocument.Parse(mail.Requests[2]);
        Assert.Equal("Your ErrandRuns password has changed", securityNotice.RootElement.GetProperty("subject").GetString());
    }

    [Fact]
    public async Task Email_verification_resends_after_one_minute_and_only_accepts_the_new_code()
    {
        var ct = TestContext.Current.CancellationToken;
        var mail = new CaptureMail();
        var clock = new VerificationClock();
        using var configuredApp = app.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ExternalServices:Brevo:Enabled"] = "true",
                    ["ExternalServices:Brevo:ApiKey"] = "integration-test-key",
                    ["ExternalServices:Brevo:FromEmail"] = "support@example.com"
                }));
            builder.ConfigureServices(services =>
            {
                services.AddDataProtection().UseEphemeralDataProtectionProvider();
                services.AddHttpClient("Brevo").ConfigurePrimaryHttpMessageHandler(() => mail);
                services.Replace(ServiceDescriptor.Singleton<IClock>(clock));
            });
        });
        using var client = configuredApp.CreateClient();
        var (_, accountEmail, token) = await Register(client, "customers", ct);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        mail.Requests.Clear();

        const string root = "/api/v1/auth/email-verification";
        using var requested = await client.PostAsync($"{root}/request", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var firstCode = CodeFromEmail(Assert.Single(mail.Requests));
        using var requestedBody = JsonDocument.Parse(await requested.Content.ReadAsStringAsync(ct));
        Assert.Equal("sent", requestedBody.RootElement.GetProperty("status").GetString());
        Assert.False(requestedBody.RootElement.TryGetProperty("code", out _));
        clock.UtcNow = clock.UtcNow.AddSeconds(59);
        using var early = await client.PostAsync($"{root}/resend", null, ct);
        Assert.Equal(HttpStatusCode.TooManyRequests, early.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(1), early.Headers.RetryAfter?.Delta);
        using var earlyBody = JsonDocument.Parse(await early.Content.ReadAsStringAsync(ct));
        Assert.Equal("email_verification_cooldown", earlyBody.RootElement.GetProperty("code").GetString());
        Assert.Contains("wait 1 second", earlyBody.RootElement.GetProperty("detail").GetString());
        Assert.Single(mail.Requests);

        clock.UtcNow = clock.UtcNow.AddSeconds(1);
        using var resent = await client.PostAsync($"{root}/resend", null, ct);
        Assert.Equal(HttpStatusCode.Accepted, resent.StatusCode);
        using var response = JsonDocument.Parse(await resent.Content.ReadAsStringAsync(ct));
        Assert.Equal("resent", response.RootElement.GetProperty("status").GetString());
        Assert.Contains("new six-digit verification code", response.RootElement.GetProperty("message").GetString());
        Assert.EndsWith("***@example.com", response.RootElement.GetProperty("maskedEmail").GetString());
        Assert.Equal(60, response.RootElement.GetProperty("retryAfterSeconds").GetInt32());
        Assert.Equal(clock.UtcNow.AddMinutes(10), response.RootElement.GetProperty("expiresAt").GetDateTimeOffset());
        Assert.Equal(2, mail.Requests.Count);
        var newCode = CodeFromEmail(mail.Requests[1]);
        Assert.NotEqual(firstCode, newCode);
        using var old = await client.PostAsJsonAsync($"{root}/verify", new { code = firstCode }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, old.StatusCode);
        using var verified = await client.PostAsJsonAsync($"{root}/verify", new { code = newCode }, ct);
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using var repeated = await client.PostAsync($"{root}/request", null, ct);
        Assert.Equal(HttpStatusCode.NoContent, repeated.StatusCode);
        Assert.Equal(2, mail.Requests.Count);
        using var account = await ReadList(client, "/api/v1/auth/me", ct);
        Assert.True(account.RootElement.GetProperty("emailConfirmed").GetBoolean());

        string CodeFromEmail(string payload)
        {
            using var document = JsonDocument.Parse(payload);
            var message = document.RootElement;
            Assert.Equal(accountEmail, message.GetProperty("messageVersions")[0].GetProperty("to")[0].GetProperty("email").GetString());
            var asset = Assert.Single(message.GetProperty("attachment").EnumerateArray());
            var fileName = asset.GetProperty("name").GetString();
            Assert.Equal("errandruns-email-brand-mark.png", fileName);
            Assert.Contains($"src=\"cid:{fileName}\"", message.GetProperty("htmlContent").GetString());
            var png = Convert.FromBase64String(asset.GetProperty("content").GetString()!);
            Assert.Equal(new byte[] { 137, 80, 78, 71 }, png[..4]);
            var text = message.GetProperty("textContent").GetString()!;
            return text.Split("\n\n")[2];
        }
    }

    private sealed class VerificationClock : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
    }

    [Fact]
    public async Task Brevo_smtp_message_keeps_recipients_private_and_includes_text_and_html()
    {
        var ct = TestContext.Current.CancellationToken;
        using var message = BrevoEmailSender.CreateSmtpMessage(["one@example.com", "two@example.com"],
            ErrandEmailTemplates.OneTimeCode("123456", 5),
            new BrevoOptions { FromEmail = "support@example.com" });
        Assert.Empty(message.To);
        Assert.Equal(2, message.Bcc.Count);
        Assert.Equal("text/plain", message.AlternateViews[0].ContentType.MediaType);
        Assert.Equal("text/html", message.AlternateViews[1].ContentType.MediaType);
        using var text = new StreamReader(message.AlternateViews[0].ContentStream);
        using var html = new StreamReader(message.AlternateViews[1].ContentStream);
        Assert.Contains("123456", await text.ReadToEndAsync(ct));
        var markup = await html.ReadToEndAsync(ct);
        var logo = Assert.Single(message.AlternateViews[1].LinkedResources);
        Assert.Equal("image/png", logo.ContentType.MediaType);
        Assert.Contains($"src=\"cid:{logo.ContentId}\"", markup);
        Assert.Contains("123456", markup);
    }

    [Fact]
    public void Vendor_verification_filters_and_pagination_translate_on_sql_server()
    {
        using var db = new ErrandRunsDbContext(new DbContextOptionsBuilder<ErrandRunsDbContext>()
            .UseSqlServer("Server=localhost;Database=ModelOnly;Trusted_Connection=True;TrustServerCertificate=True").Options);
        var id = Guid.NewGuid();

        var owner = VendorVerificationEndpoints.Details(db.VendorVerifications, db.Vendors.Where(x => x.OwnerId == id))
            .Take(2).ToQueryString();
        var detail = VendorVerificationEndpoints.Details(db.VendorVerifications.Where(x => x.VendorId == id), db.Vendors)
            .Take(2).ToQueryString();
        var queue = VendorVerificationEndpoints.Details(
            db.VendorVerifications.Where(x => x.Status == VendorVerificationStatus.Pending), db.Vendors, (20, 20))
            .ToQueryString();

        Assert.Contains("WHERE", owner);
        Assert.Contains("[OwnerId] =", owner);
        Assert.Contains("[VendorId] =", detail);
        Assert.Contains("[Status] =", queue);
        Assert.Contains("ORDER BY", queue);
        Assert.Contains("OFFSET", queue);
        Assert.DoesNotContain("[Document]", queue);
    }

    [Fact]
    public void Admin_vendor_notification_feed_translates_on_sql_server()
    {
        using var db = new ErrandRunsDbContext(new DbContextOptionsBuilder<ErrandRunsDbContext>()
            .UseSqlServer("Server=localhost;Database=ModelOnly;Trusted_Connection=True;TrustServerCertificate=True").Options);
        var sql = AdminNotificationEndpoints.Feed(db).Where(x => x.Category == AdminNotificationCategory.Vendor)
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id).Take(20).ToQueryString();
        Assert.Contains("Vendor verification submitted", sql);
        Assert.DoesNotContain("[Body]", sql);
    }

    [Fact]
    public async Task Vendor_can_submit_and_resubmit_private_documents_for_admin_review()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = app.CreateClient();
        using var vendor = app.CreateClient();
        using var otherVendor = app.CreateClient();
        var (adminId, adminEmail, _) = await Register(admin, "customers", ct);
        var (_, _, vendorToken) = await Register(vendor, "vendors", ct);
        var (_, _, otherToken) = await Register(otherVendor, "vendors", ct);
        using (var scope = app.Services.CreateScope())
        {
            await AdminPermissions.SeedRoles(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByIdAsync(adminId.ToString());
            Assert.True((await users.AddToRoleAsync(user!, "Admin")).Succeeded);
        }
        using var login = await admin.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = adminEmail, password = "ValidPass123" }, ct);
        login.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        admin.DefaultRequestHeaders.Authorization = new("Bearer", token.RootElement.GetProperty("accessToken").GetString());
        vendor.DefaultRequestHeaders.Authorization = new("Bearer", vendorToken);
        otherVendor.DefaultRequestHeaders.Authorization = new("Bearer", otherToken);

        using var profile = await vendor.PostAsJsonAsync("/api/v1/vendors/me/profile",
            new { name = "Test Grocer", type = "Grocery", address = "Market Road", latitude = 6.5m, longitude = 3.4m }, ct);
        profile.EnsureSuccessStatusCode();
        using var store = JsonDocument.Parse(await profile.Content.ReadAsStringAsync(ct));
        var vendorId = store.RootElement.GetProperty("id").GetGuid();
        using var secondProfile = await otherVendor.PostAsJsonAsync("/api/v1/vendors/me/profile",
            new { name = "Newer Grocer", type = "Grocery", address = "Market Road", latitude = 6.5m, longitude = 3.4m }, ct);
        secondProfile.EnsureSuccessStatusCode();
        using var secondStore = JsonDocument.Parse(await secondProfile.Content.ReadAsStringAsync(ct));
        var newerVendorId = secondStore.RootElement.GetProperty("id").GetGuid();
        var reviewPath = $"/api/v1/admin/vendors/{vendorId:D}/review";
        using var premature = await admin.PostAsJsonAsync(reviewPath,
            new { decision = "approve", reason = "Checked documents", submissionId = Guid.NewGuid() }, ct);
        Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);

        const string vendorPath = "/api/v1/vendors/me/verification";
        var pdf = "%PDF-1.4 test"u8.ToArray();
        MultipartFormDataContent Upload()
        {
            var form = new MultipartFormDataContent();
            form.Add(new StringContent("Test Grocer Ltd"), "legalBusinessName");
            form.Add(new StringContent("RC123456"), "registrationNumber");
            form.Add(new ByteArrayContent(pdf), "document", "registration.pdf");
            return form;
        }

        using var upload = Upload();
        using var submitted = await vendor.PostAsync(vendorPath, upload, ct);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        using var submission = JsonDocument.Parse(await submitted.Content.ReadAsStringAsync(ct));
        var firstId = submission.RootElement.GetProperty("submissionId").GetGuid();
        using var vendors = await ReadList(admin, "/api/v1/admin/vendors", ct);
        var vendorRows = vendors.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(new[] { newerVendorId, vendorId }, vendorRows.Select(x => x.GetProperty("id").GetGuid()));
        var vendorRow = vendorRows[1];
        Assert.Equal("Pending", vendorRow.GetProperty("verificationStatus").GetString());
        Assert.False(vendorRow.GetProperty("isApproved").GetBoolean());
        Assert.False(vendorRow.GetProperty("joinedAtIsEstimated").GetBoolean());
        var verification = vendorRow.GetProperty("verification");
        Assert.Equal("Test Grocer Ltd", verification.GetProperty("legalBusinessName").GetString());
        Assert.Equal("RC123456", verification.GetProperty("registrationNumber").GetString());
        Assert.Equal($"/api/v1/admin/vendor-verifications/{vendorId:D}/document/{firstId:D}",
            verification.GetProperty("documentUrl").GetString());
        using var vendorInbox = await ReadList(vendor, "/api/v1/notifications?unreadOnly=true&page=1&pageSize=20", ct);
        var vendorNotice = Assert.Single(vendorInbox.RootElement.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("title").GetString() == "Vendor verification submitted");
        var noticeId = vendorNotice.GetProperty("id").GetGuid();
        using var feed = await ReadList(admin, "/api/v1/admin/notifications?category=Vendor", ct);
        var adminNotice = Assert.Single(feed.RootElement.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == noticeId);
        Assert.Equal(vendorId, adminNotice.GetProperty("resourceId").GetGuid());
        Assert.False(adminNotice.TryGetProperty("body", out _));
        using var noticeDetails = await ReadList(admin, $"/api/v1/admin/notifications/{noticeId:D}", ct);
        Assert.Equal("Vendor verification submitted", noticeDetails.RootElement.GetProperty("title").GetString());
        using var forbidden = await otherVendor.GetAsync($"/api/v1/admin/vendor-verifications/{vendorId:D}/document/{firstId:D}", ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var crossAccount = await otherVendor.GetAsync($"{vendorPath}/document/{firstId:D}", ct);
        Assert.Equal(HttpStatusCode.NotFound, crossAccount.StatusCode);
        using var queue = await ReadList(admin, "/api/v1/admin/vendor-verifications?status=Pending", ct);
        var entry = Assert.Single(queue.RootElement.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("vendorId").GetGuid() == vendorId);
        using var document = await admin.GetAsync(entry.GetProperty("documentUrl").GetString(), ct);
        Assert.Equal(HttpStatusCode.OK, document.StatusCode);
        Assert.Equal(pdf, await document.Content.ReadAsByteArrayAsync(ct));
        using var rejected = await admin.PostAsJsonAsync(reviewPath,
            new { decision = "reject", reason = "Please submit the current certificate", submissionId = firstId }, ct);
        rejected.EnsureSuccessStatusCode();
        using var status = await ReadList(vendor, vendorPath, ct);
        Assert.Equal("Rejected", status.RootElement.GetProperty("status").GetString());
        Assert.Equal("Please submit the current certificate", status.RootElement.GetProperty("reviewReason").GetString());

        using var replacement = Upload();
        using var resubmitted = await vendor.PostAsync(vendorPath, replacement, ct);
        Assert.Equal(HttpStatusCode.Created, resubmitted.StatusCode);
        using var replacementBody = JsonDocument.Parse(await resubmitted.Content.ReadAsStringAsync(ct));
        var secondId = replacementBody.RootElement.GetProperty("submissionId").GetGuid();
        Assert.NotEqual(firstId, secondId);
        using var stale = await admin.PostAsJsonAsync(reviewPath,
            new { decision = "approve", reason = "Checked documents", submissionId = firstId }, ct);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        using var approved = await admin.PostAsJsonAsync(reviewPath,
            new { decision = "approve", reason = "Checked corrected certificate", submissionId = secondId }, ct);
        approved.EnsureSuccessStatusCode();
        using var approval = JsonDocument.Parse(await approved.Content.ReadAsStringAsync(ct));
        Assert.True(approval.RootElement.GetProperty("isApproved").GetBoolean());
        Assert.True(approval.RootElement.GetProperty("isActive").GetBoolean());
        using var reviewedInbox = await ReadList(vendor, "/api/v1/notifications?unreadOnly=true&page=1&pageSize=20", ct);
        var titles = reviewedInbox.RootElement.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("title").GetString()).ToArray();
        Assert.Equal(2, titles.Count(x => x == "Vendor verification submitted"));
        Assert.Contains("Vendor verification needs attention", titles);
        Assert.Contains("Vendor verification approved", titles);

        var errandId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        byte[] productPhoto = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            var now = DateTimeOffset.UtcNow;
            db.Errands.Add(new Errand(errandId, adminId, "Grocery order", ErrandCategory.Grocery));
            var order = new VendorOrder(Guid.NewGuid(), vendorId, adminId, errandId,
                "Market Road", 6.5m, 3.4m, 1000m, 0m, null, now);
            order.AddItem(new VendorOrderItem(Guid.NewGuid(), productId, "Rice", 1, 1000m));
            db.VendorOrders.Add(order);
            var product = new VendorProduct(productId, vendorId, "Rice", null, 1000m, null, 10, now);
            product.SetImage(productPhoto, "image/png", now);
            db.VendorProducts.Add(product);
            await db.SaveChangesAsync(ct);
        }
        using var errand = await ReadList(admin, $"/api/v1/admin/errands/{errandId:D}", ct);
        var productImage = Assert.Single(errand.RootElement.GetProperty("images").EnumerateArray());
        Assert.Equal("Product", productImage.GetProperty("kind").GetString());
        Assert.Equal("Rice", productImage.GetProperty("caption").GetString());
        using var productDownload = await admin.GetAsync(productImage.GetProperty("url").GetString(), ct);
        productDownload.EnsureSuccessStatusCode();
        Assert.Equal(productPhoto, await productDownload.Content.ReadAsByteArrayAsync(ct));
        using var cancelled = await admin.PostAsJsonAsync($"/api/v1/admin/errands/{errandId:D}/cancel",
            new { reason = "Customer requested cancellation." }, ct);
        cancelled.EnsureSuccessStatusCode();
        using var removed = await DeleteWithReason(admin, $"/api/v1/admin/errands/{errandId:D}", ct);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        using var hidden = await admin.GetAsync($"/api/v1/admin/errands/{errandId:D}", ct);
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var retainedScope = app.Services.CreateScope();
        var retainedDb = retainedScope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
        Assert.NotNull(retainedDb.Errands.Single(x => x.Id == errandId).AdminArchivedAt);
        Assert.Single(retainedDb.VendorOrders.Where(x => x.ErrandId == errandId));
    }

    private sealed class CaptureMail : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api.brevo.com/v3/smtp/email", request.RequestUri?.AbsoluteUri);
            Assert.Equal("integration-test-key", Assert.Single(request.Headers.GetValues("api-key")));
            Requests.Add(await request.Content!.ReadAsStringAsync(ct));
            return new HttpResponseMessage(HttpStatusCode.Created);
        }
    }

    [Fact]
    public async Task Staff_permission_grants_only_its_scoped_dashboard_routes()
    {
        var ct = TestContext.Current.CancellationToken;
        var email = $"staff-{Guid.NewGuid():N}@example.com";
        const string password = "ValidPass123";
        using var client = app.CreateClient();
        using var registration = await client.PostAsJsonAsync("/api/v1/auth/customers/register", new
        {
            displayName = "Scoped staff test",
            email,
            password
        }, ct);
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        using var accountJson = JsonDocument.Parse(await registration.Content.ReadAsStringAsync(ct));
        var accountId = accountJson.RootElement.GetProperty("account").GetProperty("id").GetGuid();

        using (var scope = app.Services.CreateScope())
        {
            var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var role = await roles.FindByNameAsync("AnalystAdmin");
            if (role is null)
            {
                role = new IdentityRole<Guid>("AnalystAdmin");
                Assert.True((await roles.CreateAsync(role)).Succeeded);
            }
            var roleClaims = await roles.GetClaimsAsync(role);
            foreach (var permission in new[] { AdminPermissions.DashboardRead, AdminPermissions.ErrandsRead })
                if (!roleClaims.Any(claim => claim.Type == "permission" && claim.Value == permission))
                    Assert.True((await roles.AddClaimAsync(role, new Claim("permission", permission))).Succeeded);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await users.FindByIdAsync(accountId.ToString());
            Assert.NotNull(user);
            Assert.True((await users.AddToRoleAsync(user!, role.Name!)).Succeeded);
        }

        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = email, password }, ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var tokenJson = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        var token = tokenJson.RootElement.GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var overview = await client.GetAsync("/api/v1/admin/overview", ct);
        Assert.True(overview.StatusCode == HttpStatusCode.OK,
            $"Overview failed ({overview.StatusCode}): {await overview.Content.ReadAsStringAsync(ct)}");
        using var errands = await client.GetAsync("/api/v1/admin/errands", ct);
        Assert.Equal(HttpStatusCode.OK, errands.StatusCode);
        using var cancel = await client.PostAsJsonAsync($"/api/v1/admin/errands/{Guid.NewGuid():D}/cancel",
            new { reason = "Not authorized by the AnalystAdmin role." }, ct);
        Assert.Equal(HttpStatusCode.Forbidden, cancel.StatusCode);
        using var vendorDirectory = await client.GetAsync("/api/v1/admin/vendors", ct);
        using var runnerDirectory = await client.GetAsync("/api/v1/admin/runners", ct);
        using var manageUser = await client.PutAsJsonAsync($"/api/v1/admin/users/{accountId:D}",
            new { displayName = "Unauthorized change" }, ct);
        Assert.Equal(HttpStatusCode.Forbidden, vendorDirectory.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, runnerDirectory.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, manageUser.StatusCode);
    }

    [Fact]
    public async Task Admin_can_manage_profiles_and_read_images_from_directories()
    {
        var ct = TestContext.Current.CancellationToken;
        using var client = app.CreateClient();
        var (adminId, adminEmail, _) = await Register(client, "customers", ct);
        var (runnerId, _, _) = await Register(client, "runners", ct);
        var (customerId, _, customerToken) = await Register(client, "customers", ct);
        var vendorId = Guid.NewGuid();
        var errandId = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            await AdminPermissions.SeedRoles(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var admin = await users.FindByIdAsync(adminId.ToString());
            Assert.NotNull(admin);
            Assert.True((await users.AddToRoleAsync(admin, "Admin")).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            db.Vendors.Add(new Vendor(vendorId, customerId, "Pending store", VendorType.Grocery,
                "1 Market Road", 6.5m, 3.4m, DateTimeOffset.UtcNow));
            var errand = new Errand(errandId, customerId, "Original errand", ErrandCategory.Custom);
            errand.AddStop(new ErrandStop(Guid.NewGuid(), 1, StopType.Task, "Original address", new GeoPoint(6.5m, 3.4m), null));
            db.Errands.Add(errand);
            await db.SaveChangesAsync(ct);
        }

        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = adminEmail, password = "ValidPass123" }, ct);
        login.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("accessToken").GetString());

        // The dashboard validates its session once per API request, including thumbnail requests.
        var sessionChecks = await Task.WhenAll(Enumerable.Range(0, 25)
            .Select(_ => client.GetAsync("/api/v1/auth/sessions", ct)));
        try
        {
            Assert.All(sessionChecks, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        }
        finally
        {
            foreach (var response in sessionChecks) response.Dispose();
        }

        const string root = "/api/v1/admin";
        using var editUser = await client.PutAsJsonAsync($"{root}/users/{runnerId:D}", new { displayName = "Edited Runner", bio = "Runner bio" }, ct);
        editUser.EnsureSuccessStatusCode();
        string runnerPicture = $"{root}/users/{runnerId:D}/profile-picture";
        byte[] png = [0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a];
        using var upload = await Upload(client, runnerPicture, "profilePicture", png, ct);
        upload.EnsureSuccessStatusCode();
        using var ownUpload = await Upload(client, $"{root}/users/{adminId:D}/profile-picture", "profilePicture", png, ct);
        ownUpload.EnsureSuccessStatusCode();
        using var invalid = await Upload(client, runnerPicture, "profilePicture", new byte[8], ct);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var userList = await ReadList(client, $"{root}/users?search=Edited%20Runner", ct);
        var storedPictureUrl = Assert.Single(userList.RootElement.GetProperty("items").EnumerateArray())
            .GetProperty("profilePictureUrl").GetString();
        Assert.Equal(runnerPicture, storedPictureUrl);
        using var storedPicture = await client.GetAsync(storedPictureUrl, ct);
        storedPicture.EnsureSuccessStatusCode();
        Assert.Equal(png, await storedPicture.Content.ReadAsByteArrayAsync(ct));
        using var runnerList = await ReadList(client, $"{root}/runners?status=Applicant", ct);
        var runner = Assert.Single(runnerList.RootElement.GetProperty("items").EnumerateArray(), item => item.GetProperty("userId").GetGuid() == runnerId);
        using var image = await client.GetAsync(runner.GetProperty("profilePictureUrl").GetString(), ct);
        image.EnsureSuccessStatusCode();
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(png, await image.Content.ReadAsByteArrayAsync(ct));

        using var editVendor = await client.PutAsJsonAsync($"{root}/vendors/{vendorId:D}", new
        {
            name = "Updated store", type = "Grocery", address = "2 Market Road", latitude = 6.5m, longitude = 3.4m, isActive = false
        }, ct);
        editVendor.EnsureSuccessStatusCode();
        foreach (var kind in new[] { "logo", "banner" })
        {
            using var brandUpload = await Upload(client, $"{root}/vendors/{vendorId:D}/{kind}", "image", png, ct);
            brandUpload.EnsureSuccessStatusCode();
        }
        using var vendorList = await ReadList(client, $"{root}/vendors?approved=false", ct);
        var vendor = Assert.Single(vendorList.RootElement.GetProperty("items").EnumerateArray(), item => item.GetProperty("id").GetGuid() == vendorId);
        Assert.Equal("Updated store", vendor.GetProperty("name").GetString());
        using var logo = await client.GetAsync(vendor.GetProperty("logoUrl").GetString(), ct);
        logo.EnsureSuccessStatusCode();
        Assert.Equal(png, await logo.Content.ReadAsByteArrayAsync(ct));
        using var banner = await client.GetAsync(vendor.GetProperty("bannerUrl").GetString(), ct);
        banner.EnsureSuccessStatusCode();
        using var allUsers = await ReadList(client, $"{root}/users?pageSize=100", ct);
        Assert.Equal(new[] { customerId, runnerId, adminId }, allUsers.RootElement.GetProperty("items").EnumerateArray()
            .Select(x => x.GetProperty("id").GetGuid()));
        var vendorUser = Assert.Single(allUsers.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("id").GetGuid() == customerId);
        Assert.Equal(JsonValueKind.Null, vendorUser.GetProperty("profilePictureUpdatedAt").ValueKind);
        var vendorPictureUrl = vendorUser.GetProperty("profilePictureUrl").GetString();
        Assert.Equal($"{root}/users/{customerId:D}/profile-picture", vendorPictureUrl);
        using var vendorPicture = await client.GetAsync(vendorPictureUrl, ct);
        vendorPicture.EnsureSuccessStatusCode();
        Assert.Equal(png, await vendorPicture.Content.ReadAsByteArrayAsync(ct));

        using var removePicture = await client.DeleteAsync(runnerPicture, ct);
        Assert.Equal(HttpStatusCode.NoContent, removePicture.StatusCode);
        using var defaultPicture = await client.GetAsync(runnerPicture, ct);
        defaultPicture.EnsureSuccessStatusCode();
        Assert.Equal("image/png", defaultPicture.Content.Headers.ContentType?.MediaType);
        var defaultBytes = await defaultPicture.Content.ReadAsByteArrayAsync(ct);
        Assert.True(defaultBytes.Length > png.Length);
        Assert.Equal(png, defaultBytes[..png.Length]);
        using var missing = await client.GetAsync($"{root}/users/{Guid.NewGuid():D}/profile-picture", ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        using var editErrand = await client.PutAsJsonAsync($"{root}/errands/{errandId:D}", new
        {
            title = "Updated errand", category = "Custom",
            stops = new[] { new { sequence = 1, type = "Task", address = "1 Market Road", latitude = 6.5m, longitude = 3.4m } }
        }, ct);
        Assert.True(editErrand.IsSuccessStatusCode, await editErrand.Content.ReadAsStringAsync(ct));
        using var customer = app.CreateClient();
        customer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", customerToken);
        using var savedErrand = await ReadList(customer, $"/api/v1/errands/{errandId:D}", ct);
        Assert.Equal("1 Market Road", Assert.Single(savedErrand.RootElement.GetProperty("stops").EnumerateArray())
            .GetProperty("address").GetString());
        const string attachmentField = "image";
        using var attachment = new MultipartFormDataContent();
        attachment.Add(new ByteArrayContent(png), attachmentField, "errand.png");
        using var attachmentUpload = await customer.PostAsync($"/api/v1/errands/{errandId:D}/images", attachment, ct);
        Assert.Equal(HttpStatusCode.Created, attachmentUpload.StatusCode);
        using var adminErrand = await ReadList(client, $"{root}/errands/{errandId:D}", ct);
        var imageRow = Assert.Single(adminErrand.RootElement.GetProperty("images").EnumerateArray());
        Assert.Equal("Attachment", imageRow.GetProperty("kind").GetString());
        var imageUrl = imageRow.GetProperty("url").GetString();
        using var download = await client.GetAsync(imageUrl, ct);
        download.EnsureSuccessStatusCode();
        Assert.Equal(png, await download.Content.ReadAsByteArrayAsync(ct));
        using var forbidden = await customer.GetAsync(imageUrl, ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var wrongErrand = await client.GetAsync($"{root}/errands/{Guid.NewGuid():D}/images/{imageRow.GetProperty("id").GetGuid():D}", ct);
        Assert.Equal(HttpStatusCode.NotFound, wrongErrand.StatusCode);
        using var cancelled = await client.PostAsJsonAsync($"{root}/errands/{errandId:D}/cancel",
            new { reason = "Customer requested cancellation." }, ct);
        cancelled.EnsureSuccessStatusCode();
        using var editCancelled = await client.PutAsJsonAsync($"{root}/errands/{errandId:D}", new
        {
            title = "Cancelled errand", category = "Custom",
            stops = new[] { new { sequence = 1, type = "Task", address = "Market Road", latitude = 6.5m, longitude = 3.4m } }
        }, ct);
        Assert.Equal(HttpStatusCode.Conflict, editCancelled.StatusCode);
        using var deleteErrand = await DeleteWithReason(client, $"{root}/errands/{errandId:D}", ct);
        Assert.Equal(HttpStatusCode.NoContent, deleteErrand.StatusCode);
        using var missingErrand = await client.GetAsync($"{root}/errands/{errandId:D}", ct);
        Assert.Equal(HttpStatusCode.NotFound, missingErrand.StatusCode);

        var retainedId = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            var retained = new Errand(retainedId, adminId, "Cancelled with a payment attempt", ErrandCategory.Custom);
            retained.CancelByAdministrator();
            db.Errands.Add(retained);
            db.Payments.Add(new ErrandRuns.Domain.Payments.Payment(Guid.NewGuid(), retainedId, adminId,
                new Money(1000), Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(ct);
        }
        using var protectedDelete = await DeleteWithReason(client, $"{root}/errands/{retainedId:D}", ct);
        Assert.Equal(HttpStatusCode.NoContent, protectedDelete.StatusCode);
        using var repeatDelete = await DeleteWithReason(client, $"{root}/errands/{retainedId:D}", ct);
        Assert.Equal(HttpStatusCode.NoContent, repeatDelete.StatusCode);
        using var archivedDetails = await client.GetAsync($"{root}/errands/{retainedId:D}", ct);
        Assert.Equal(HttpStatusCode.NotFound, archivedDetails.StatusCode);
        using var cancelledList = await ReadList(client, $"{root}/errands?status=Cancelled", ct);
        Assert.DoesNotContain(cancelledList.RootElement.GetProperty("items").EnumerateArray(),
            x => x.GetProperty("id").GetGuid() == retainedId);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            Assert.NotNull(db.Errands.Single(x => x.Id == retainedId).AdminArchivedAt);
            Assert.Single(db.Payments.Where(x => x.ErrandId == retainedId));
            Assert.Single(db.AdminAuditEvents.Where(x => x.Action == "errand.archive" && x.ResourceId == retainedId.ToString("D")));
        }

        using var deleteVendor = await DeleteWithReason(client, $"{root}/vendors/{vendorId:D}", ct);
        Assert.Equal(HttpStatusCode.NoContent, deleteVendor.StatusCode);
        using var deleteUser = await DeleteWithReason(client, $"{root}/users/{customerId:D}", ct);
        Assert.Equal(HttpStatusCode.NoContent, deleteUser.StatusCode);
        using var audit = await ReadList(client, $"{root}/audit", ct);
        Assert.Contains(audit.RootElement.GetProperty("items").EnumerateArray(), item => item.GetProperty("action").GetString() == "user.delete");
        Assert.Contains(audit.RootElement.GetProperty("items").EnumerateArray(), item => item.GetProperty("action").GetString() == "vendor.delete");

        using var me = await customer.GetAsync("/api/v1/auth/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    private static async Task<(Guid Id, string Email, string Token)> Register(HttpClient client, string role, CancellationToken ct)
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        using var registration = await client.PostAsJsonAsync($"/api/v1/auth/{role}/register", new
        {
            displayName = "Admin directory test", email, password = "ValidPass123"
        }, ct);
        registration.EnsureSuccessStatusCode();
        using var response = JsonDocument.Parse(await registration.Content.ReadAsStringAsync(ct));
        return (response.RootElement.GetProperty("account").GetProperty("id").GetGuid(), email,
            response.RootElement.GetProperty("accessToken").GetString()!);
    }

    [Fact]
    public async Task Vendor_inbox_includes_unread_items_and_admin_feed_only_shows_operational_events()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = app.CreateClient();
        using var vendor = app.CreateClient();
        var (adminId, adminEmail, _) = await Register(admin, "customers", ct);
        var (vendorId, _, vendorToken) = await Register(vendor, "vendors", ct);
        var errandId = Guid.NewGuid();
        var placedId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var privateId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        using (var scope = app.Services.CreateScope())
        {
            await AdminPermissions.SeedRoles(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var adminUser = await users.FindByIdAsync(adminId.ToString());
            Assert.NotNull(adminUser);
            Assert.True((await users.AddToRoleAsync(adminUser, "Admin")).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            db.Notifications.AddRange(
                new UserNotification(placedId, vendorId, NotificationType.System, "New marketplace order", "An order was placed.", errandId, now),
                new UserNotification(privateId, vendorId, NotificationType.System, "Your delivery confirmation code", "Secret delivery code", errandId, now),
                new UserNotification(paymentId, adminId, NotificationType.Payment, "Payment confirmed", "Private payment details", errandId, now));
            db.Errands.Add(new Errand(errandId, adminId, "A marketplace errand", ErrandCategory.Grocery));
            db.Vendors.Add(new Vendor(Guid.NewGuid(), vendorId, "Test store", VendorType.Grocery, "Market Road", 6.5m, 3.4m, now));
            db.ErrandDisputes.Add(new ErrandDispute(Guid.NewGuid(), errandId, adminId, ErrandStatus.PendingPayment, "Private dispute notes", now));
            await db.SaveChangesAsync(ct);
        }

        vendor.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", vendorToken);
        using var inbox = await ReadList(vendor, "/api/v1/notifications?unreadOnly=false&page=1&pageSize=20", ct);
        Assert.Equal(2, inbox.RootElement.GetProperty("totalCount").GetInt32());
        Assert.Equal(2, inbox.RootElement.GetProperty("unreadCount").GetInt32());
        Assert.Contains(inbox.RootElement.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == placedId);
        using var read = await vendor.PostAsync($"/api/v1/notifications/{placedId:D}/read", null, ct);
        Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        using var unread = await ReadList(vendor, "/api/v1/notifications?unreadOnly=true&page=1&pageSize=20", ct);
        Assert.Equal(privateId, Assert.Single(unread.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());

        const string path = "/api/v1/admin/notifications";
        using var forbidden = await vendor.GetAsync(path, ct);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var login = await admin.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = adminEmail, password = "ValidPass123" }, ct);
        login.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("accessToken").GetString());

        using var feed = await ReadList(admin, path, ct);
        using var disputes = await ReadList(admin, "/api/v1/admin/disputes?page=1&pageSize=20&status=Open", ct);
        var dispute = Assert.Single(disputes.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal(errandId, dispute.GetProperty("errandId").GetGuid());
        Assert.Equal("A marketplace errand", dispute.GetProperty("errandTitle").GetString());
        using var errands = await ReadList(admin, "/api/v1/admin/errands?page=1&pageSize=20", ct);
        var errand = Assert.Single(errands.RootElement.GetProperty("items").EnumerateArray());
        Assert.Equal("A marketplace errand", errand.GetProperty("title").GetString());
        Assert.Equal("Admin directory test", errand.GetProperty("customerName").GetString());
        Assert.Equal(4, feed.RootElement.GetProperty("totalCount").GetInt32());
        Assert.DoesNotContain("Secret delivery code", feed.RootElement.GetRawText());
        Assert.DoesNotContain("Private payment details", feed.RootElement.GetRawText());
        using var filtered = await ReadList(admin, $"{path}?category=Payment&pageSize=1", ct);
        Assert.Equal(paymentId, Assert.Single(filtered.RootElement.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        using var details = await ReadList(admin, $"{path}/{placedId:D}", ct);
        Assert.Equal(errandId, details.RootElement.GetProperty("errandId").GetGuid());
        using var missing = await admin.GetAsync($"{path}/{privateId:D}", ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    private static async Task<HttpResponseMessage> Upload(HttpClient client, string url, string field, byte[] bytes, CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), field, "image.png");
        return await client.PutAsync(url, form, ct);
    }

    [Fact]
    public async Task Admin_can_disable_and_enable_an_account_and_old_sessions_stay_revoked()
    {
        var ct = TestContext.Current.CancellationToken;
        using var admin = app.CreateClient();
        using var customer = app.CreateClient();
        var (adminId, adminEmail, _) = await Register(admin, "customers", ct);
        var (customerId, customerEmail, customerToken) = await Register(customer, "customers", ct);
        var now = DateTimeOffset.UtcNow;
        const string refreshToken = "integration-test-refresh-token";
        using (var scope = app.Services.CreateScope())
        {
            await AdminPermissions.SeedRoles(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>());
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var adminUser = await users.FindByIdAsync(adminId.ToString());
            Assert.NotNull(adminUser);
            Assert.True((await users.AddToRoleAsync(adminUser, "Admin")).Succeeded);
            var db = scope.ServiceProvider.GetRequiredService<ErrandRunsDbContext>();
            db.AdminAuditEvents.Add(new AdminAuditEvent(Guid.NewGuid(), adminId, "test.ip", "user", customerId.ToString(), "Local audit event", "::1", now));
            db.AccountSessions.Add(new AccountSession(Guid.NewGuid(), customerId, JwtTokenIssuer.Hash(refreshToken),
                "Test", "Web", "Test", "::1", now, now.AddDays(1)));
            await db.SaveChangesAsync(ct);
        }

        using var login = await admin.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = adminEmail, password = "ValidPass123" }, ct);
        login.EnsureSuccessStatusCode();
        using var token = JsonDocument.Parse(await login.Content.ReadAsStringAsync(ct));
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.RootElement.GetProperty("accessToken").GetString());
        customer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", customerToken);

        using var sessions = await ReadList(customer, "/api/v1/auth/sessions", ct);
        Assert.Contains(sessions.RootElement.EnumerateArray(), x => x.GetProperty("ipAddress").GetString() == "127.0.0.1");
        using var disableSelf = await admin.PutAsJsonAsync($"/api/v1/admin/users/{adminId:D}", new { isDisabled = true }, ct);
        Assert.Equal(HttpStatusCode.Forbidden, disableSelf.StatusCode);

        var path = $"/api/v1/admin/users/{customerId:D}";
        using var disabled = await admin.PutAsJsonAsync(path, new { isDisabled = true, reason = "Account investigation" }, ct);
        disabled.EnsureSuccessStatusCode();
        using var disabledAccount = JsonDocument.Parse(await disabled.Content.ReadAsStringAsync(ct));
        Assert.True(disabledAccount.RootElement.GetProperty("isDisabled").GetBoolean());
        Assert.Equal("Admin directory test", disabledAccount.RootElement.GetProperty("displayName").GetString());
        using var directory = await ReadList(admin, $"/api/v1/admin/users?search={customerEmail}", ct);
        Assert.True(Assert.Single(directory.RootElement.GetProperty("items").EnumerateArray()).GetProperty("isDisabled").GetBoolean());
        using var blocked = await customer.GetAsync("/api/v1/auth/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, blocked.StatusCode);
        using var blockedLogin = await customer.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = customerEmail, password = "ValidPass123" }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, blockedLogin.StatusCode);

        using var enabled = await admin.PutAsJsonAsync(path, new { isDisabled = false }, ct);
        enabled.EnsureSuccessStatusCode();
        using var stale = await customer.GetAsync("/api/v1/auth/me", ct);
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        using var staleRefresh = await customer.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken }, ct);
        Assert.Equal(HttpStatusCode.Unauthorized, staleRefresh.StatusCode);
        using var freshLogin = await customer.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = customerEmail, password = "ValidPass123" }, ct);
        Assert.Equal(HttpStatusCode.OK, freshLogin.StatusCode);

        using var audit = await ReadList(admin, "/api/v1/admin/audit", ct);
        var items = audit.RootElement.GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(items, x => x.GetProperty("action").GetString() == "user.disable");
        Assert.Contains(items, x => x.GetProperty("action").GetString() == "user.enable");
        Assert.Equal("127.0.0.1", Assert.Single(items, x => x.GetProperty("action").GetString() == "test.ip").GetProperty("ipAddress").GetString());
    }

    private static async Task<HttpResponseMessage> DeleteWithReason(HttpClient client, string url, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, url) { Content = JsonContent.Create(new { reason = "Requested by account owner." }) };
        return await client.SendAsync(request, ct);
    }

    private static async Task<JsonDocument> ReadList(HttpClient client, string url, CancellationToken ct)
    {
        using var response = await client.GetAsync(url, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        Assert.True(response.IsSuccessStatusCode, $"GET {url} returned {response.StatusCode}: {body}");
        return JsonDocument.Parse(body);
    }
}
