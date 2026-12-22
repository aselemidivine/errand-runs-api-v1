using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using ErrandRuns.Api;
using ErrandRuns.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ErrandRuns.IntegrationTests;

public sealed class AdminDashboardIamTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> app;

    public AdminDashboardIamTests(WebApplicationFactory<Program> factory) => app = factory.WithWebHostBuilder(builder =>
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Database:Provider"] = "InMemory",
                ["ExternalServices:Paystack:Enabled"] = "false",
                ["PrivateDocuments:RootPath"] = Path.Combine(Path.GetTempPath(), "errandruns-tests", Guid.NewGuid().ToString("N"))
            }));
    });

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
    }
}
