using System.Net;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net.Mime;
using ErrandRuns.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ErrandRuns.Infrastructure.Configuration;

internal sealed class BrevoEmailSender(IHttpClientFactory clients, IOptions<BrevoOptions> options,
    ILogger<BrevoEmailSender> logger) : IAdminEmailSender
{
    private static readonly JsonSerializerOptions RequestJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public bool IsEnabled => options.Value.Enabled;

    public async Task Send(IReadOnlyList<string> addresses, ErrandEmail email, CancellationToken ct)
    {
        if (!IsEnabled) throw new ExternalServiceException("Email delivery is not configured.", statusCode: 503);

        var settings = options.Value;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            if (settings.Transport.Trim().Equals("smtp", StringComparison.OrdinalIgnoreCase))
                await SendSmtp(addresses, email, settings, timeout.Token);
            else
                await SendApi(addresses, email, settings, timeout.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ExternalServiceException("The email provider timed out. Delivery could not be confirmed.", statusCode: 504);
        }
        catch (HttpRequestException error)
        {
            logger.LogWarning("Brevo API connection failed with {Error}.", error.HttpRequestError);
            throw new ExternalServiceException("The email provider could not be reached. Delivery could not be confirmed.");
        }
        catch (SmtpException error)
        {
            logger.LogWarning("Brevo SMTP send failed with status {Status}.", (int)error.StatusCode);
            throw new ExternalServiceException("The email provider did not confirm SMTP delivery.");
        }
    }

    private async Task SendApi(IReadOnlyList<string> addresses, ErrandEmail email, BrevoOptions settings, CancellationToken ct)
    {
        using var request = CreateApiRequest(addresses, email, settings);
        using var client = clients.CreateClient("Brevo");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.Created)
        {
            logger.LogWarning("Brevo API rejected an email request with HTTP {Status}.", (int)response.StatusCode);
            throw new ExternalServiceException("The email provider did not accept the request.");
        }
    }

    internal static HttpRequestMessage CreateApiRequest(IReadOnlyList<string> addresses, ErrandEmail email, BrevoOptions settings)
    {
        var inlineLogo = string.IsNullOrWhiteSpace(settings.LogoUrl);
        var request = new HttpRequestMessage(HttpMethod.Post, "v3/smtp/email");
        request.Headers.Add("api-key", settings.ApiKey);
        request.Content = JsonContent.Create(new
        {
            sender = new { email = settings.FromEmail, name = settings.FromName },
            subject = email.Subject,
            htmlContent = ErrandEmailLayout.Html(email, inlineLogo ? EmailBrandAssets.InlineLogoSource : settings.LogoUrl),
            textContent = ErrandEmailLayout.PlainText(email),
            attachment = inlineLogo ? new[] { new { name = EmailBrandAssets.LogoFileName, content = EmailBrandAssets.LogoBase64 } } : null,
            messageVersions = addresses.Select(address => new { to = new[] { new { email = address } } }).ToArray()
        }, options: RequestJson);
        return request;
    }

    private static async Task SendSmtp(IReadOnlyList<string> addresses, ErrandEmail email, BrevoOptions settings, CancellationToken ct)
    {
        using var message = CreateSmtpMessage(addresses, email, settings);
        using var client = new SmtpClient(settings.SmtpHost, settings.SmtpPort)
        {
            EnableSsl = true,
            UseDefaultCredentials = false,
            Credentials = new NetworkCredential(settings.SmtpUsername, settings.SmtpKey)
        };
        await client.SendMailAsync(message, ct);
    }

    internal static MailMessage CreateSmtpMessage(IReadOnlyList<string> addresses, ErrandEmail email, BrevoOptions settings)
    {
        var message = new MailMessage
        {
            From = new MailAddress(settings.FromEmail, settings.FromName),
            Subject = email.Subject,
            SubjectEncoding = Encoding.UTF8
        };
        var recipients = addresses.Count == 1 ? message.To : message.Bcc;
        foreach (var address in addresses) recipients.Add(new MailAddress(address));
        message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(
            ErrandEmailLayout.PlainText(email), Encoding.UTF8, "text/plain"));
        var inlineLogo = string.IsNullOrWhiteSpace(settings.LogoUrl);
        var html = AlternateView.CreateAlternateViewFromString(
            ErrandEmailLayout.Html(email, inlineLogo ? EmailBrandAssets.InlineLogoSource : settings.LogoUrl), Encoding.UTF8, "text/html");
        if (inlineLogo)
            html.LinkedResources.Add(new LinkedResource(EmailBrandAssets.OpenLogo(), "image/png")
            {
                ContentId = EmailBrandAssets.LogoFileName,
                TransferEncoding = TransferEncoding.Base64
            });
        message.AlternateViews.Add(html);
        return message;
    }
}
