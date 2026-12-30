using System.Net;
using System.Net.Http.Json;
using ErrandRuns.Application;
using ErrandRuns.Infrastructure.Configuration;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ErrandRuns.IntegrationTests;

public sealed class VendorPasswordRecoveryTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> factory;

    public VendorPasswordRecoveryTests(WebApplicationFactory<Program> factory) => this.factory = factory;

    [Fact]
    public async Task Emailed_vendor_link_resets_the_password_once()
    {
        var ct = TestContext.Current.CancellationToken;
        var sender = new RecordingEmailSender();
        using var app = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["VendorDashboard:Origin"] = "https://vendors.example.com" }));
            builder.ConfigureTestServices(services => services.AddSingleton<IAdminEmailSender>(sender));
        });
        using var client = app.CreateClient();
        var address = $"vendor+{Guid.NewGuid():N}@example.com";
        using var registered = await client.PostAsJsonAsync("/api/v1/auth/vendors/register", new
        {
            displayName = "Verification Store",
            email = address,
            password = "Vendor-Test-123!",
            phoneNumber = "+2348012345678"
        }, ct);
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);

        using var response = await client.PostAsJsonAsync("/api/v1/auth/vendors/forgot-password", new { email = address }, ct);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync(ct));
        var message = Assert.Single(sender.Messages, entry => entry.Email.Template == "vendor-forgot-password");
        Assert.Equal(address, Assert.Single(message.Addresses));
        var link = new Uri(Assert.IsType<string>(message.Email.ActionUrl));
        Assert.Equal("https://vendors.example.com/reset-password", link.GetLeftPart(UriPartial.Path));
        Assert.Empty(link.Query);
        Assert.Contains(WebUtility.HtmlEncode(link.AbsoluteUri), ErrandEmailLayout.Html(message.Email, "https://vendors.example.com/logo.png"));
        Assert.Contains(link.AbsoluteUri, ErrandEmailLayout.PlainText(message.Email));
        var values = QueryHelpers.ParseQuery(link.Fragment[1..]);
        Assert.Equal(address, values["email"].ToString());

        const string password = "Vendor-New-123!";
        var resetBody = new { email = address, token = values["token"].ToString(), newPassword = password };
        using var reset = await client.PostAsJsonAsync("/api/v1/auth/reset-password", resetBody, ct);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        using var reused = await client.PostAsJsonAsync("/api/v1/auth/reset-password", resetBody, ct);
        Assert.Equal(HttpStatusCode.BadRequest, reused.StatusCode);
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { emailOrPhone = address, password }, ct);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
    }

    private sealed class RecordingEmailSender : IAdminEmailSender
    {
        public bool IsEnabled => true;
        public List<(IReadOnlyList<string> Addresses, ErrandEmail Email)> Messages { get; } = [];

        public Task Send(IReadOnlyList<string> addresses, ErrandEmail email, CancellationToken ct)
        {
            Messages.Add((addresses, email));
            return Task.CompletedTask;
        }
    }
}
