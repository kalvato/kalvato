using System.Collections.Frozen;
using System.Net.Mime;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Kalvato.Languages;
using Kalvato.Look;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Net.Http.Headers;

namespace Kalvato.AspNetCore;

/// <summary>Serves the React app that is embedded in this assembly.</summary>
internal static class EmbeddedUi
{
    private const string BasePlaceholder = "/__KALVATO_BASE__/";

    private const string ContentSecurityPolicy =
        "default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob: https:; " +
        "font-src 'self'; connect-src 'self'; base-uri 'self'; form-action 'self'; frame-ancestors 'self'";

    private static readonly JsonSerializerOptions Words = new() { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };

    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    private static readonly FrozenDictionary<string, Asset> Assets = Load();

    private static readonly string Page = Encoding.UTF8.GetString(Assets["index.html"].Content);

    /// <summary>The name of the style sheet of the panel. Its name changes with its content.</summary>
    internal static string StyleSheet { get; } = Assets.Keys.Single(name => name.StartsWith("assets/index-", StringComparison.Ordinal) && name.EndsWith(".css", StringComparison.Ordinal))["assets/".Length..];

    /// <summary>The name of the picture of the Kalvato mark.</summary>
    internal static string Mark { get; } = Assets.Keys.Single(name => name.StartsWith("assets/kalvato-mark", StringComparison.Ordinal))["assets/".Length..];

    private static readonly Lazy<Dictionary<string, string>> Icons = new(() =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(Assets["icons.json"].Content)!);

    /// <summary>Returns the page. The base address comes from the request, so any path and path base works.</summary>
    public static IResult GetPage(HttpContext context, PanelBuilder options)
    {
        var headers = context.Response.Headers;
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";

        var language = PanelMetadata.Language(context, options);
        if (options.Languages.Count > 1)
        {
            headers.Vary = "Cookie, Accept-Language";
        }

        var address = context.Request.PathBase.ToUriComponent() + PanelMetadata.Address(context);
        return Results.Content(
            Page.Replace("<html lang=\"en\">", $"<html lang=\"{language.Code}\" dir=\"{(language.IsRightToLeft ? "rtl" : "ltr")}\">", StringComparison.Ordinal)
                .Replace(BasePlaceholder, HtmlEncoder.Default.Encode(address), StringComparison.Ordinal)
                .Replace("<title>Kalvato</title>", $"<title>{HtmlEncoder.Default.Encode(options.BrandName)}</title>", StringComparison.Ordinal)
                .Replace("</head>", Head(context, address, options, language) + "</head>", StringComparison.Ordinal),
            MediaTypeNames.Text.Html,
            Encoding.UTF8);
    }

    /// <summary>The brand color, the icon and the scripts of plugins.</summary>
    private static string Head(HttpContext context, string address, PanelBuilder options, PanelLanguage language)
    {
        var html = new StringBuilder();
        if (options.BrandColor is { } color)
        {
            html.Append("<style>").Append(BrandColors.Css(color) ?? throw new KalvatoConfigurationException($"'{color}' is not a color. Write it like \"#0f766e\".")).Append("</style>");
        }

        if (options.IconUrl is { } icon)
        {
            // Browsers use the last icon that fits.
            html.Append("<link rel=\"icon\" href=\"").Append(HtmlEncoder.Default.Encode(PanelMetadata.OnSite(context, icon))).Append("\">");
        }

        if (language.Words.Count > 0)
        {
            // This is data, which the browser does not run. The encoder writes "<" as an escape, so no text can end the element.
            html.Append("<script type=\"application/json\" id=\"kalvato-words\">").Append(JsonSerializer.Serialize(language.Words, Words)).Append("</script>");
        }

        for (var index = 0; index < options.Scripts.Count; index++)
        {
            var source = options.Scripts[index].Address is { } path ? PanelMetadata.OnSite(context, path) : $"{address}scripts/{index}-{ScriptTag(options.Scripts[index])}.js";
            html.Append("<script type=\"module\" src=\"").Append(HtmlEncoder.Default.Encode(source)).Append("\"></script>");
        }

        return html.ToString();
    }

    private static string ScriptTag(PanelScript script) => Convert.ToHexString(SHA256.HashData(script.Content!))[..16];

    public static IResult GetScript(HttpContext context, PanelBuilder options, int index, string tag)
    {
        if (index < 0 || index >= options.Scripts.Count || options.Scripts[index] is not { Content: { } content } script || ScriptTag(script) != tag)
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Bytes(content, "text/javascript; charset=utf-8");
    }

    /// <summary>Returns a Lucide icon by name. The browser loads only the icons that a page uses.</summary>
    public static IResult GetIcon(HttpContext context, string name)
    {
        if (!Icons.Value.TryGetValue(name, out var shapes))
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "public, max-age=86400";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Text(
            $"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"#000\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">{shapes}</svg>",
            "image/svg+xml");
    }

    /// <summary>Returns a file with a content hash in its name.</summary>
    public static IResult GetAsset(HttpContext context, string file)
    {
        if (!Assets.TryGetValue("assets/" + file, out var asset))
        {
            return Results.NotFound();
        }

        context.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.Bytes(asset.Content, asset.ContentType, entityTag: asset.Tag);
    }

    private static FrozenDictionary<string, Asset> Load()
    {
        var assembly = typeof(EmbeddedUi).Assembly;
        var assets = new Dictionary<string, Asset>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.StartsWith("ui/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var content = new byte[stream.Length];
            stream.ReadExactly(content);

            // Builds on Windows keep the backslash in the resource name.
            var path = name["ui/".Length..].Replace('\\', '/');
            var type = ContentTypes.TryGetContentType(path, out var known) ? known : MediaTypeNames.Application.Octet;
            var tag = new EntityTagHeaderValue($"\"{Convert.ToHexString(SHA256.HashData(content))[..16]}\"");
            assets[path] = new Asset(content, type, tag);
        }

        return assets.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private sealed record Asset(byte[] Content, string ContentType, EntityTagHeaderValue Tag);
}
