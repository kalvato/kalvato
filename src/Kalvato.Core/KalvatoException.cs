namespace Kalvato;

/// <summary>A mistake in how the panel is set up. The message says what to change.</summary>
/// <param name="message">What is wrong and how to fix it.</param>
/// <param name="cause">The error behind it.</param>
public sealed class KalvatoConfigurationException(string message, Exception? cause = null) : InvalidOperationException(message, cause);

/// <summary>Why a request could not be completed.</summary>
public enum FailureReason
{
    /// <summary>The request itself is wrong.</summary>
    Invalid,

    /// <summary>The user may not do this.</summary>
    Forbidden,

    /// <summary>The record or resource does not exist for this user.</summary>
    NotFound,

    /// <summary>Someone else changed the record first, or other records depend on it.</summary>
    Conflict,
}

/// <summary>A request that failed for a reason the user may see.</summary>
public sealed class KalvatoException : Exception
{
    /// <summary>Creates an error with a message that is safe to show.</summary>
    /// <param name="reason">The kind of failure.</param>
    /// <param name="message">A message for the user.</param>
    /// <param name="errors">Messages for each field.</param>
    public KalvatoException(FailureReason reason, string message, IReadOnlyDictionary<string, string[]>? errors = null)
        : base(message)
    {
        Reason = reason;
        Errors = errors;
    }

    /// <summary>Keeps the error of the database, for the log and for tests. The browser only gets the message.</summary>
    internal KalvatoException(FailureReason reason, string message, Exception cause)
        : base(message, cause) => Reason = reason;

    /// <summary>The kind of failure.</summary>
    public FailureReason Reason { get; }

    /// <summary>Messages for each field, by path.</summary>
    public IReadOnlyDictionary<string, string[]>? Errors { get; }

    /// <summary>More information for the browser, such as the current values after a conflict.</summary>
    public object? Details { get; init; }

    internal static KalvatoException NotFound(string message = "This record does not exist or you cannot open it.") =>
        new(FailureReason.NotFound, message);

    internal static KalvatoException Forbidden(string message = "You are not allowed to do this.") =>
        new(FailureReason.Forbidden, message);

    internal static KalvatoException Invalid(string message) => new(FailureReason.Invalid, message);
}
