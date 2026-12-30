using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using ErrandRuns.Application;

namespace ErrandRuns.Infrastructure.Configuration;

internal static partial class ErrandEmailLayout
{
    private const string ErrandRunsUrl = "https://errandruns.com";
    private static readonly ConcurrentDictionary<string, string> Templates = new();

    public static string PlainText(ErrandEmail email) =>
        string.Join("\n\n", new[] { email.Heading, email.Body, email.Detail, email.ActionUrl, email.Note, "The ErrandRuns team" }
            .Where(value => !string.IsNullOrEmpty(value)));

    public static string Html(ErrandEmail email, string logoUrl)
    {
        if (email.Subject.Contains('\r') || email.Subject.Contains('\n'))
            throw new ArgumentException("Email subjects must be a single line.", nameof(email));

        var template = Templates.GetOrAdd(email.Template, static name =>
        {
            using var stream = typeof(ErrandEmailLayout).Assembly.GetManifestResourceStream($"ErrandRuns.EmailTemplates.{name}.html")
                ?? throw new InvalidOperationException("The requested ErrandRuns email template is missing.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        });
        return Placeholders().Replace(template, match => match.Groups[1].Value switch
        {
            "FirstName" => WebUtility.HtmlEncode(email.FirstName),
            "LogoImage" => $"""<td valign="middle" style="padding-right:9px"><img src="{WebUtility.HtmlEncode(logoUrl)}" width="44" alt="" style="display:block;width:44px;height:auto;border:0"></td>""",
            "SupportUrl" => ErrandRunsUrl,
            "ActionUrl" => WebUtility.HtmlEncode(email.ActionUrl ?? ErrandRunsUrl),
            "Year" => DateTime.UtcNow.Year.ToString(CultureInfo.InvariantCulture),
            "Subject" => WebUtility.HtmlEncode(email.Subject),
            "MessageHtml" => WebUtility.HtmlEncode(email.Body).ReplaceLineEndings("<br>"),
            "ExpiryMinutes" => email.ExpiryMinutes?.ToString(CultureInfo.InvariantCulture) ?? MissingField(match),
            "OtpCode" or "ResetToken" => email.Detail is { Length: > 0 } detail ? WebUtility.HtmlEncode(detail) : MissingField(match),
            _ => MissingField(match)
        });
    }

    private static string MissingField(Match match) =>
        throw new InvalidOperationException($"Missing value for the email template placeholder {match.Value}.");

    [GeneratedRegex(@"\{\{([A-Za-z]+)\}\}")]
    private static partial Regex Placeholders();
}
