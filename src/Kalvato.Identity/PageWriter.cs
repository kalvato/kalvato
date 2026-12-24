using System.Net.Mime;
using System.Text;
using System.Text.Encodings.Web;
using Kalvato.AspNetCore;
using Kalvato.Languages;
using Kalvato.Look;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Kalvato.Identity;

/// <summary>Writes one page. Everything that is not a constant goes through the encoder.</summary>
internal sealed class PageWriter
{
    private const string Style = """
        body{min-height:100dvh;display:grid;grid-template-columns:minmax(0,23rem);justify-content:center;align-content:center;padding:2rem 1rem;margin:0}
        header{display:flex;align-items:center;gap:.625rem;margin-bottom:2rem;font:600 1rem var(--kv-heading)}header img{height:1.75rem;width:auto;max-width:100%}
        h1{font:600 1.5rem/1.3 var(--kv-heading);margin:0 0 .5rem}h2{font:600 1rem/1.4 var(--kv-heading);margin:0 0 .25rem}
        p{margin:0 0 1rem;color:var(--kv-muted)}form{display:flex;flex-direction:column;gap:1rem;margin:1rem 0 0}
        section{border-top:1px solid var(--kv-line);padding-top:1.5rem;margin-top:1.5rem}section>form:first-child{margin:0}
        label{display:block;font-weight:500;margin-bottom:.25rem}.check{display:flex;align-items:center;gap:.5rem;font-weight:400;margin:0}
        input:not([type=checkbox]){box-sizing:border-box;width:100%;min-height:2.5rem;padding:.375rem .75rem;border:1px solid var(--kv-control);border-radius:6px;background:var(--kv-surface);color:var(--kv-text);font:inherit}
        input[type=checkbox]{width:1rem;height:1rem;accent-color:var(--kv-solid)}
        :focus-visible{outline:2px solid var(--kv-accent);outline-offset:1px}
        button,.button{box-sizing:border-box;display:block;width:100%;min-height:2.5rem;padding:.5rem 1rem;border:1px solid transparent;border-radius:6px;background:var(--kv-solid);color:#fff;font:500 1em/1.5 inherit;font-family:inherit;text-align:center;text-decoration:none;cursor:pointer}
        button:hover,.button:hover{background:var(--kv-solid-hover)}button.plain{background:var(--kv-surface);border-color:var(--kv-line);color:var(--kv-text)}button.plain:hover{background:var(--kv-hover)}
        a{color:var(--kv-accent);text-underline-offset:4px;text-decoration:underline}.problem,.done{margin:0 0 1rem;padding-inline-start:.75rem;border-inline-start:3px solid var(--kv-danger);color:var(--kv-danger)}.done{border-color:var(--kv-ok);color:var(--kv-ok)}
        .qr{display:block;width:12rem;height:12rem;padding:1rem;background:#fff;border:1px solid var(--kv-line);border-radius:6px;margin:0 0 1rem}
        .codes{display:grid;grid-template-columns:1fr 1fr;gap:.5rem 1.5rem;margin:0 0 1rem;padding:1rem;list-style:none;border:1px solid var(--kv-line);border-radius:6px}code{font:500 1em ui-monospace,Consolas,monospace;color:var(--kv-text);overflow-wrap:anywhere}
        """;

    private readonly StringBuilder _html = new();

    /// <summary>True when a form leads to a sign-in service. Browsers check the address after the redirect too.</summary>
    public bool LeadsAway { get; set; }

    /// <summary>Adds text that is safe already.</summary>
    public PageWriter Raw(string html)
    {
        _html.Append(html);
        return this;
    }

    /// <summary>Adds an element with a translated text.</summary>
    public PageWriter Say(string element, string text, params (string Name, object? Value)[] values) => Raw($"<{element}>{Encode(Text.Get(text, values))}</{element.Split(' ')[0]}>");

    /// <summary>Adds a message that screen readers read at once.</summary>
    public PageWriter Problem(string? text) => text is null ? this : Say("p class=\"problem\" role=\"alert\"", text);

    /// <summary>Adds a message about something that worked.</summary>
    public PageWriter Done(string? text) => text is null ? this : Say("p class=\"done\" role=\"status\"", text);

    /// <summary>Adds a labeled input.</summary>
    public PageWriter Input(string name, string label, string attributes, string? value = null, string? id = null) =>
        Raw($"<div><label for=\"{id ?? name}\">{Encode(Text.Get(label))}</label><input id=\"{id ?? name}\" name=\"{name}\" {attributes} required value=\"{Encode(value ?? "")}\"></div>");

    /// <summary>Starts a form that only this site can send.</summary>
    public PageWriter Form(HttpContext http, string action, string? returnUrl = null)
    {
        var token = http.RequestServices.GetRequiredService<IAntiforgery>().GetAndStoreTokens(http);
        Raw($"<form method=\"post\" action=\"{Encode(action)}\"><input type=\"hidden\" name=\"{Encode(token.FormFieldName)}\" value=\"{Encode(token.RequestToken!)}\">");
        return returnUrl is null ? this : Raw($"<input type=\"hidden\" name=\"returnUrl\" value=\"{Encode(returnUrl)}\">");
    }

    /// <summary>Ends a form with its button.</summary>
    public PageWriter Submit(string text, bool isPlain = false) => Say(isPlain ? "button class=\"plain\"" : "button", text).Raw("</form>");

    /// <summary>Returns the whole page in the look of the panel.</summary>
    public IResult Page(HttpContext http, KalvatoIdentityOptions options, string title, int status = StatusCodes.Status200OK)
    {
        var panel = http.RequestServices.GetRequiredService<PanelRegistry>().Options(options.Panel);
        var headers = http.Response.Headers;
        headers.CacheControl = "no-store";
        headers.ContentSecurityPolicy = "default-src 'none'; style-src 'self' 'unsafe-inline'; img-src 'self' https:; font-src 'self'; form-action 'self'" + (LeadsAway ? " https:" : "") + "; base-uri 'none'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";

        var assets = http.Request.PathBase.ToUriComponent() + options.Path + "/assets/";
        var language = Text.Language;
        var name = Encode(panel.BrandName);
        var logo = panel.LogoUrl is { } light
            ? panel.DarkLogoUrl is { } dark
                ? $"<picture><source media=\"(prefers-color-scheme: dark)\" srcset=\"{Encode(PanelMetadata.OnSite(http, dark))}\"><img src=\"{Encode(PanelMetadata.OnSite(http, light))}\" alt=\"{name}\"></picture>"
                : $"<img src=\"{Encode(PanelMetadata.OnSite(http, light))}\" alt=\"{name}\">"
            : $"<img src=\"{assets}{EmbeddedUi.Mark}\" alt=\"\"><span>{name}</span>";
        var icon = panel.IconUrl is { } own ? Encode(PanelMetadata.OnSite(http, own)) : assets + EmbeddedUi.Mark;
        var brand = panel.BrandColor is { } color ? BrandColors.Css(color) : null;
        return Results.Content(
            $"<!doctype html><html lang=\"{language.Code}\" dir=\"{(language.IsRightToLeft ? "rtl" : "ltr")}\"><head><meta charset=\"utf-8\">"
            + $"<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><meta name=\"color-scheme\" content=\"light dark\"><title>{Encode(Text.Get(title))} | {name}</title>"
            + $"<link rel=\"icon\" href=\"{icon}\"><link rel=\"stylesheet\" href=\"{assets}{EmbeddedUi.StyleSheet}\">"
            + $"<style>:root{{--kv-heading:'Plus Jakarta Sans Variable',ui-sans-serif,system-ui,sans-serif}}{Style}{brand}</style></head>"
            + $"<body><header>{logo}</header><main>{_html}</main></body></html>",
            MediaTypeNames.Text.Html,
            Encoding.UTF8,
            status);
    }

    public static string Encode(string text) => HtmlEncoder.Default.Encode(text);
}
