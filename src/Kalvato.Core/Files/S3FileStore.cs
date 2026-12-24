using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Kalvato.Files;

/// <summary>Where files are kept in S3-compatible storage.</summary>
public sealed record S3Options
{
    /// <summary>The address of the service, for example "https://s3.eu-central-1.amazonaws.com" or "http://localhost:9000".</summary>
    public required Uri Endpoint { get; init; }

    /// <summary>The bucket.</summary>
    public required string Bucket { get; init; }

    /// <summary>The access key.</summary>
    public required string AccessKey { get; init; }

    /// <summary>The secret key.</summary>
    public required string SecretKey { get; init; }

    /// <summary>The region. Many services other than Amazon accept "us-east-1" or "auto".</summary>
    public string Region { get; init; } = "us-east-1";

    /// <summary>A folder inside the bucket.</summary>
    public string? Prefix { get; init; }
}

/// <summary>Stores files in Amazon S3 or any service with the same interface.</summary>
public sealed class S3FileStore : IFileStore
{
    private readonly HttpClient _http;
    private readonly S3Options _options;
    private readonly TimeProvider _time;

    /// <summary>Creates a store.</summary>
    /// <param name="options">Where the files are kept.</param>
    /// <param name="http">The client to use. It is not disposed.</param>
    /// <param name="time">The clock.</param>
    public S3FileStore(S3Options options, HttpClient? http = null, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        (_options, _http, _time) = (options, http ?? new HttpClient(), time ?? TimeProvider.System);
    }

    /// <inheritdoc />
    public async Task SaveAsync(string name, Stream content, string contentType, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        using var response = await SendAsync(HttpMethod.Put, name, buffer.ToArray(), contentType, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <inheritdoc />
    public async Task<Stream?> OpenAsync(string name, CancellationToken cancellationToken)
    {
        var response = await SendAsync(HttpMethod.Get, name, [], null, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            response.Dispose();
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStreamAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string name, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Delete, name, [], null, cancellationToken);
        if (response.StatusCode != HttpStatusCode.NotFound)
        {
            response.EnsureSuccessStatusCode();
        }
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string name, byte[] body, string? contentType, CancellationToken cancellationToken)
    {
        if (name.Split('/').Any(part => part is "" or "." or ".."))
        {
            throw KalvatoException.NotFound("This file does not exist.");
        }

        var key = _options.Prefix is { Length: > 0 } prefix ? $"{prefix.Trim('/')}/{name}" : name;
        var path = string.Join('/', new[] { _options.Endpoint.AbsolutePath.TrimEnd('/') }.Concat(($"{_options.Bucket}/{key}").Split('/').Select(Uri.EscapeDataString)));
        var request = new HttpRequestMessage(method, new Uri($"{_options.Endpoint.GetLeftPart(UriPartial.Authority)}{path}"));
        if (method == HttpMethod.Put)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType ?? "application/octet-stream");
        }

        Sign(request, path, Hex(SHA256.HashData(body)), _options, _time.GetUtcNow());
        return _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }

    /// <summary>Signs a request with AWS Signature Version 4.</summary>
    internal static void Sign(HttpRequestMessage request, string path, string hash, S3Options options, DateTimeOffset now)
    {
        var time = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = time[..8];
        var uri = request.RequestUri!;
        var host = uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}";
        var headers = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["host"] = host, ["x-amz-content-sha256"] = hash, ["x-amz-date"] = time };
        foreach (var header in request.Headers)
        {
            headers[header.Key.ToLowerInvariant()] = string.Join(',', header.Value);
        }

        var names = string.Join(';', headers.Keys);
        var canonical = $"{request.Method}\n{path}\n{uri.Query.TrimStart('?')}\n{string.Concat(headers.Select(header => $"{header.Key}:{header.Value}\n"))}\n{names}\n{hash}";
        var scope = $"{day}/{options.Region}/s3/aws4_request";
        var text = $"AWS4-HMAC-SHA256\n{time}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = Encoding.UTF8.GetBytes("AWS4" + options.SecretKey);
        foreach (var part in new[] { day, options.Region, "s3", "aws4_request", text })
        {
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        }

        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", hash);
        request.Headers.TryAddWithoutValidation("x-amz-date", time);
        request.Headers.TryAddWithoutValidation(
            "Authorization", $"AWS4-HMAC-SHA256 Credential={options.AccessKey}/{scope},SignedHeaders={names},Signature={Hex(key)}");
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}
