using Kalvato.Resources;

namespace Kalvato;

/// <summary>A message in the inbox of a user.</summary>
/// <param name="Title">The first line.</param>
/// <param name="Body">More text.</param>
/// <param name="Tone">The color.</param>
/// <param name="Link">A path below the panel, or a web address.</param>
/// <param name="Icon">The name of a Lucide icon.</param>
public sealed record Notification(string Title, string? Body = null, Tone Tone = Tone.Info, string? Link = null, string? Icon = null);

/// <summary>Puts messages in the inbox of the panel. Ask for it in the constructor of your own services.</summary>
public interface IKalvatoNotifier
{
    /// <summary>Sends a message to one user.</summary>
    /// <param name="userId">The identifier of the user: the claim "sub" or NameIdentifier, or the name when there is neither.</param>
    /// <param name="notification">The message.</param>
    /// <param name="panel">The name of the panel.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task SendAsync(string userId, Notification notification, string panel = "default", CancellationToken cancellationToken = default);

    /// <summary>Sends a message to everyone who uses the panel. It stays in their inbox for 30 days.</summary>
    /// <param name="notification">The message.</param>
    /// <param name="panel">The name of the panel.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task SendToEveryoneAsync(Notification notification, string panel = "default", CancellationToken cancellationToken = default);
}
