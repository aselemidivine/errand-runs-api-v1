namespace ErrandRuns.Infrastructure.Configuration;

public static class EmailBrandAssets
{
    internal const string LogoFileName = "errandruns-email-brand-mark.png";
    internal const string InlineLogoSource = "cid:" + LogoFileName;

    private static readonly Lazy<string> EncodedLogo = new(() =>
    {
        using var logo = OpenLogo();
        using var buffer = new MemoryStream();
        logo.CopyTo(buffer);
        return Convert.ToBase64String(buffer.ToArray());
    });

    internal static string LogoBase64 => EncodedLogo.Value;

    public static Stream OpenLogo() => typeof(EmailBrandAssets).Assembly.GetManifestResourceStream("ErrandRuns.EmailLogo.png")
        ?? throw new InvalidOperationException("The ErrandRuns email logo is missing.");
}
