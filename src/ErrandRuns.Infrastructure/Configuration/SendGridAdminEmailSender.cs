using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ErrandRuns.Application;
using Microsoft.Extensions.Options;

namespace ErrandRuns.Infrastructure.Configuration;

internal sealed class SendGridAdminEmailSender(IHttpClientFactory clients, IOptions<SendGridOptions> options) : IAdminEmailSender
{
    public bool IsEnabled => options.Value.Enabled;

    public async Task Send(IReadOnlyList<string> addresses, string subject, string body, CancellationToken ct)
    {
        if (!IsEnabled) throw new ExternalServiceException("Email delivery is not configured.", statusCode: 503);
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, "v3/mail/send");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        request.Content = JsonContent.Create(new
        {
            personalizations = addresses.Select(address => new { to = new[] { new { email = address } } }).ToArray(),
            from = new { email = settings.FromEmail, name = settings.FromName },
            subject,
            content = new[] { new { type = "text/plain", value = body } }
        });
        using var client = clients.CreateClient("SendGrid");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode != HttpStatusCode.Accepted)
                throw new ExternalServiceException("The email provider did not accept the request.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ExternalServiceException("The email provider timed out. Delivery could not be confirmed.", statusCode: 504);
        }
        catch (HttpRequestException)
        {
            throw new ExternalServiceException("The email provider could not be reached. Delivery could not be confirmed.");
        }
    }
}
