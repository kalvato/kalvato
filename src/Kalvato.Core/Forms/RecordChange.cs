using System.Data.Common;
using System.Linq.Expressions;
using Kalvato.Data;

namespace Kalvato.Forms;

/// <summary>A record that is about to be saved, was just saved, or is about to be deleted. It runs inside the same transaction.</summary>
/// <typeparam name="T">The entity.</typeparam>
public sealed class RecordChange<T> where T : class
{
    private readonly FormState<T> _state;
    private readonly IDataSession _session;

    internal RecordChange(FormState state, IDataSession session, string? key)
    {
        _state = new(state);
        _session = session;
        Key = key;
    }

    /// <summary>Who makes the change.</summary>
    public KalvatoContext Context => _state.Context;

    /// <summary>True when a record is added.</summary>
    public bool IsNew => _state.IsNew;

    /// <summary>The key as text. Null before a new record is saved.</summary>
    public string? Key { get; }

    internal IDataSession Session => _session;

    /// <summary>The open connection, for your own SQL.</summary>
    public DbConnection Connection => _session.Connection;

    /// <summary>The current transaction. Pass it to your own commands.</summary>
    public DbTransaction? Transaction => _session.Transaction;

    /// <summary>Returns a value.</summary>
    public TValue? Get<TValue>(Expression<Func<T, TValue>> path) => _state.Get(path);

    /// <summary>Returns the value before the change.</summary>
    public TValue? Original<TValue>(Expression<Func<T, TValue>> path) => _state.Original(path);

    /// <summary>Changes a value before it is saved. The value does not have to be in the form.</summary>
    public void Set<TValue>(Expression<Func<T, TValue>> path, TValue? value) => _state.Set(path, value);

    /// <summary>True when the value is different from the stored one.</summary>
    public bool HasChanged<TValue>(Expression<Func<T, TValue>> path) => _state.HasChanged(path);

    /// <summary>Stops the change and shows a message.</summary>
    public KalvatoException Refuse(string message) => new(FailureReason.Invalid, message);
}
