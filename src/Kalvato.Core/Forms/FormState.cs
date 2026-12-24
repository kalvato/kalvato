using System.Linq.Expressions;
using Kalvato.Data;

namespace Kalvato.Forms;

/// <summary>The values of a form while it is being filled in or saved.</summary>
public class FormState
{
    private readonly HashSet<string> _read;
    private readonly Dictionary<string, object?> _values;
    private readonly Dictionary<string, object?> _original;

    internal FormState(KalvatoContext context, FormDefinition form, FormMode mode, IReadOnlyDictionary<string, object?>? original)
    {
        Context = context;
        Form = form;
        Mode = mode;
        _original = new(original ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase);
        _values = new(_original, StringComparer.OrdinalIgnoreCase);
        _read = new(StringComparer.OrdinalIgnoreCase);
    }

    private protected FormState(FormState state)
    {
        (Context, Form, Mode) = (state.Context, state.Form, state.Mode);
        (_original, _values, _read) = (state._original, state._values, state._read);
    }

    /// <summary>Who is filling in the form.</summary>
    public KalvatoContext Context { get; }

    /// <summary>Whether a record is added or changed.</summary>
    public FormMode Mode { get; }

    /// <summary>True when a record is added.</summary>
    public bool IsNew => Mode == FormMode.Create;

    internal FormDefinition Form { get; }

    /// <summary>For a block: the files that the whole field already had.</summary>
    internal IReadOnlyList<string>? KnownFiles { get; set; }

    /// <summary>The names that rules have read. The browser asks again when one of them changes.</summary>
    internal IReadOnlyCollection<string> ReadNames => _read;

    /// <summary>The value of a field, or of a property that is not in the form.</summary>
    public object? this[string name]
    {
        get
        {
            _read.Add(Form.FindWriter(name)?.Name ?? name);
            return _values.GetValueOrDefault(name);
        }

        set => Write(name, value);
    }

    /// <summary>The value before the change. Null for a new record.</summary>
    public object? Original(string name) => _original.GetValueOrDefault(name);

    /// <summary>True when the value is different from the stored one.</summary>
    public bool HasChanged(string name) => !Equals(Peek(name), Original(name));

    /// <summary>The names of every value, whether it is on the form or not.</summary>
    internal IReadOnlyCollection<string> Names => [.. _values.Keys];

    /// <summary>Makes the current values the stored ones, after a save.</summary>
    internal void Accept()
    {
        foreach (var (name, value) in _values)
        {
            _original[name] = value;
        }
    }

    internal object? Peek(string name) => _values.GetValueOrDefault(name);

    /// <summary>Sets a value. A link and its foreign key always change together.</summary>
    internal void Write(string name, object? value)
    {
        _values[name] = value;
        if (Form.Find(name) is { Navigation: { HoldsForeignKey: true } navigation })
        {
            var key = value is string text ? ValueCodec.ReadKey(navigation.Target, text) : null;
            for (var index = 0; index < navigation.LocalKey.Count; index++)
            {
                _values[navigation.LocalKey[index]] = key?[index];
            }
        }
        else if (Form.Entity.FindProperty(name) is not null && Form.FindWriter(name) is { Navigation: { } link } field)
        {
            var key = link.LocalKey.Select(part => _values.GetValueOrDefault(part)).ToList();
            _values[field.Name] = key.Contains(null) ? null : ValueCodec.WriteKey(key);
        }
    }
}

/// <summary>The values of a form while it is being filled in or saved.</summary>
/// <typeparam name="T">The entity or input class.</typeparam>
public sealed class FormState<T> : FormState where T : class
{
    internal FormState(FormState state)
        : base(state)
    {
    }

    /// <summary>Returns the value of a property.</summary>
    public TValue? Get<TValue>(Expression<Func<T, TValue>> path) => Cast<TValue>(this[DataPath.FromExpression(path)]);

    /// <summary>Returns the value before the change.</summary>
    public TValue? Original<TValue>(Expression<Func<T, TValue>> path) => Cast<TValue>(Original(DataPath.FromExpression(path)));

    /// <summary>Sets the value of a property.</summary>
    public void Set<TValue>(Expression<Func<T, TValue>> path, TValue? value) => this[DataPath.FromExpression(path)] = value;

    /// <summary>True when the value is different from the stored one.</summary>
    public bool HasChanged<TValue>(Expression<Func<T, TValue>> path) => HasChanged(DataPath.FromExpression(path));

    private static TValue? Cast<TValue>(object? value) => value is TValue found ? found : default;
}

/// <summary>One record in a repeater.</summary>
/// <param name="Key">The key of a stored record, or null for a new one.</param>
/// <param name="Values">The values by field name.</param>
public sealed record RepeaterItem(string? Key, IReadOnlyDictionary<string, object?> Values);
