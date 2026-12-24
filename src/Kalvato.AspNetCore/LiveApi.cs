using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Kalvato.AspNetCore;

/// <summary>Keeps a page informed about changes, with server-sent events.</summary>
internal sealed class LiveApi(PanelRequest request) : IResult
{
    // The browser connects again after this. That checks the user and the rights again.
    private static readonly TimeSpan Longest = TimeSpan.FromMinutes(5);

    // A proxy closes a connection that says nothing. This also notices a page that is gone.
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(20);

    public static Task<object?> OpenAsync(PanelRequest request) => Task.FromResult<object?>(request.Engine.Panel.Options.LiveUpdates
        ? new LiveApi(request) : throw new KalvatoException(FailureReason.NotFound, "This panel does not send live updates."));

    public async Task ExecuteAsync(HttpContext http)
    {
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers["X-Accel-Buffering"] = "no";

        // An open page must not keep the app from stopping.
        using var end = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, http.RequestServices.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping);
        end.CancelAfter(Longest);
        var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
        try
        {
            await SendAsync("retry: 1000\n\n");
            await foreach (var names in request.Engine.WatchAsync(request.Context, InScopeAsync, Quiet, end.Token))
            {
                await SendAsync(names.Count == 0 ? ":\n\n" : $"data: {JsonSerializer.Serialize(names)}\n\n");
            }
        }
        catch (OperationCanceledException) when (end.IsCancellationRequested)
        {
        }

        async Task InScopeAsync(Func<IServiceProvider, Task> work)
        {
            await using var scope = scopes.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }

        async Task SendAsync(string text)
        {
            await http.Response.WriteAsync(text, end.Token);
            await http.Response.Body.FlushAsync(end.Token);
        }
    }
}
