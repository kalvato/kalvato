namespace Kalvato.Files;

/// <summary>Keeps uploaded files.</summary>
public interface IFileStore
{
    /// <summary>Stores a file.</summary>
    /// <param name="name">A unique name with folders, for example "photos/2026/3f2a.png".</param>
    /// <param name="content">The content.</param>
    /// <param name="contentType">The type.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    Task SaveAsync(string name, Stream content, string contentType, CancellationToken cancellationToken);

    /// <summary>Opens a file, or returns null when it does not exist.</summary>
    Task<Stream?> OpenAsync(string name, CancellationToken cancellationToken);

    /// <summary>Deletes a file. Nothing happens when it does not exist.</summary>
    Task DeleteAsync(string name, CancellationToken cancellationToken);
}

/// <summary>Signs the names of uploads, so that a form accepts only files that were uploaded through it.</summary>
public interface IUploadSigner
{
    /// <summary>Signs a name for one purpose.</summary>
    string Sign(string name, string purpose);

    /// <summary>Returns the name, or null when the signature is wrong or too old.</summary>
    string? Read(string signed, string purpose);
}

/// <summary>Makes stored HTML and Markdown safe to show.</summary>
public interface IHtmlCleaner
{
    /// <summary>Removes scripts and anything else that is not plain formatting.</summary>
    string Clean(string html);

    /// <summary>Turns Markdown into safe HTML.</summary>
    string FromMarkdown(string markdown);
}

/// <summary>Stores files in a folder on this computer.</summary>
/// <param name="folder">The folder. It must not be a folder that the web server serves.</param>
public sealed class LocalFileStore(string folder) : IFileStore
{
    private readonly string _root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;

    /// <summary>The full path of the folder.</summary>
    public string Folder => Path.GetFullPath(folder);

    /// <inheritdoc />
    public async Task SaveAsync(string name, Stream content, string contentType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = Resolve(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        await content.CopyToAsync(file, cancellationToken);
    }

    /// <inheritdoc />
    public Task<Stream?> OpenAsync(string name, CancellationToken cancellationToken)
    {
        var path = Resolve(name);
        return Task.FromResult<Stream?>(File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete) : null);
    }

    /// <inheritdoc />
    public Task DeleteAsync(string name, CancellationToken cancellationToken)
    {
        File.Delete(Resolve(name));
        return Task.CompletedTask;
    }

    /// <summary>Stored names come from the database, so a name like "../../secrets" must not leave the folder.</summary>
    private string Resolve(string name)
    {
        var path = Path.GetFullPath(Path.Combine(_root, name));
        return path.StartsWith(_root, StringComparison.Ordinal) ? path : throw KalvatoException.NotFound("This file does not exist.");
    }
}
