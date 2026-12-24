using Kalvato.Engine;
using Kalvato.Files;
using Kalvato.Languages;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Kalvato.AspNetCore;

/// <summary>Uploads and downloads.</summary>
internal static class FileApi
{
    /// <summary>Stores a file that a form will use. The body of the request is the file itself.</summary>
    public static async Task<object?> UploadAsync(PanelRequest request, ResourceView view)
    {
        var http = request.Http;
        var query = http.Request.Query;
        var target = await request.Engine.UploadFieldAsync(request.Context, view, new FormRequest
        {
            Key = Value("key"),
            Action = Value("action"),
            Nested = Value("nested"),
            Field = Value("field"),
        });

        var name = Path.GetFileName(Uri.UnescapeDataString(http.Request.Headers["X-File-Name"].ToString()).Replace('\\', '/'));
        var extension = Path.GetExtension(name).ToLowerInvariant();
        if (!target.Extensions.Contains(extension))
        {
            throw new KalvatoException(FailureReason.Invalid, Text.Get("This kind of file is not allowed. Use one of these: {names}.", ("names", string.Join(", ", target.Extensions))));
        }

        var limit = target.Field.MaxBytes;
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = limit + 1;
        }

        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await http.Request.Body.ReadAsync(buffer, http.RequestAborted)) > 0)
        {
            content.Write(buffer, 0, read);
            if (content.Length > limit)
            {
                throw new KalvatoException(FailureReason.Invalid, Text.Get("The file is larger than {count} MB.", ("count", limit / 1024 / 1024)));
            }
        }

        if (content.Length == 0)
        {
            throw new KalvatoException(FailureReason.Invalid, "The file is empty.");
        }

        if (!FileTypes.Fits(extension, content.GetBuffer()[..(int)Math.Min(content.Length, 4096)]))
        {
            throw new KalvatoException(FailureReason.Invalid, Text.Get("The content of this file does not match {name}.", ("name", extension)));
        }

        // The random part keeps names unique and impossible to guess. The rest keeps them readable.
        var plain = string.Concat(Path.GetFileNameWithoutExtension(name).Select(letter => char.IsAsciiLetterOrDigit(letter) ? char.ToLowerInvariant(letter) : '-')).Trim('-');
        var folder = target.Field.Folder?.Trim('/') is { Length: > 0 } own ? own : view.Resource.Name;
        var stored = $"{folder}/{Guid.NewGuid():N}{(plain.Length == 0 ? "" : "-" + plain[..Math.Min(plain.Length, 60)])}{extension}";
        content.Position = 0;
        await Store(http).SaveAsync(stored, content, FileTypes.ContentType(stored), http.RequestAborted);
        return new { value = "upload:" + http.RequestServices.GetRequiredService<IUploadSigner>().Sign(stored, target.Purpose), name, size = content.Length };

        string? Value(string key) => query[key].ToString() is { Length: > 0 } text ? text : null;
    }

    /// <summary>Sends the file of a record. Whoever may see the value may see the file.</summary>
    public static async Task<object?> DownloadAsync(PanelRequest request, ResourceView view)
    {
        var http = request.Http;
        var name = await request.Engine.FileAsync(request.Context, view, request.Route("key"), request.Route("field"), http.Request.Query["file"].ToString() is { Length: > 0 } file ? file : null);
        var content = await Store(http).OpenAsync(name, http.RequestAborted) ?? throw new KalvatoException(FailureReason.NotFound, "This file does not exist.");

        // Even if a dangerous file gets in, the browser must not run it as a page of this site.
        http.Response.Headers.ContentSecurityPolicy = "default-src 'none'; style-src 'unsafe-inline'; sandbox";
        http.Response.Headers.CacheControl = "private, max-age=3600";
        var disposition = new ContentDispositionHeaderValue(FileTypes.CanShow(name) ? "inline" : "attachment");
        var shown = Path.GetFileName(name);
        disposition.SetHttpFileName(shown.Length > 33 && shown[32] == '-' ? shown[33..] : shown);
        http.Response.Headers.ContentDisposition = disposition.ToString();
        return Results.Stream(content, FileTypes.ContentType(name));
    }

    private static IFileStore Store(HttpContext http) => http.RequestServices.GetRequiredService<IFileStore>();
}
