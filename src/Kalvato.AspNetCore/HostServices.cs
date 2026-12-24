using System.Security.Cryptography;
using Ganss.Xss;
using Kalvato.Files;
using Markdig;
using Microsoft.AspNetCore.DataProtection;

namespace Kalvato.AspNetCore;

/// <summary>Signs uploads with the data protection keys of the host app.</summary>
internal sealed class UploadSigner(IDataProtectionProvider protection) : IUploadSigner
{
    // Long enough to finish a form that was left open during a working day.
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    public string Sign(string name, string purpose) => Protector(purpose).Protect(name, Lifetime);

    public string? Read(string signed, string purpose)
    {
        try
        {
            return Protector(purpose).Unprotect(signed);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private ITimeLimitedDataProtector Protector(string purpose) => protection.CreateProtector("Kalvato.Upload", purpose).ToTimeLimitedDataProtector();
}

/// <summary>Allows plain formatting and nothing that can run.</summary>
internal sealed class HtmlCleaner : IHtmlCleaner
{
    private readonly HtmlSanitizer _sanitizer = Create();
    private readonly MarkdownPipeline _pipeline = new MarkdownPipelineBuilder().UsePipeTables().UseTaskLists().UseAutoLinks().UseEmphasisExtras().DisableHtml().Build();

    public string Clean(string html) => _sanitizer.Sanitize(html);

    public string FromMarkdown(string markdown) => Clean(Markdown.ToHtml(markdown, _pipeline));

    private static HtmlSanitizer Create()
    {
        var sanitizer = new HtmlSanitizer(new HtmlSanitizerOptions
        {
            AllowedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "p", "br", "hr", "h1", "h2", "h3", "h4", "h5", "h6", "strong", "b", "em", "i", "u", "s", "del", "ins", "sub", "sup", "mark", "code", "pre",
                "blockquote", "ul", "ol", "li", "a", "img", "table", "thead", "tbody", "tr", "th", "td", "input", "span", "div",
            },
            AllowedAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "href", "title", "src", "alt", "type", "checked", "disabled", "colspan", "rowspan", "start" },
            AllowedSchemes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "http", "https", "mailto", "tel" },
            UriAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "href", "src" },
        });
        sanitizer.PostProcessNode += (_, change) =>
        {
            if (change.Node is not AngleSharp.Dom.IElement element)
            {
                return;
            }

            if (element.LocalName == "a")
            {
                element.SetAttribute("rel", "noopener noreferrer nofollow");
                element.SetAttribute("target", "_blank");
            }

            // The only control that formatted text needs is the box of a task list.
            if (element.LocalName == "input")
            {
                if (element.GetAttribute("type") != "checkbox")
                {
                    element.Remove();
                }
                else
                {
                    element.SetAttribute("disabled", "");
                }
            }
        };
        return sanitizer;
    }
}
