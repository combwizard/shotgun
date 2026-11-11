namespace Shotgun.Core.Settings.Schema;

/// <summary>A setting's stable name, <c>"output.saveFolder"</c>: the JSON path in camel case. Used in deep links,
/// state.json and the history.</summary>
public readonly record struct SettingKey(string Path)
{
    public override string ToString() => Path ?? "";
}

/// <summary>
/// Reads and writes one value inside <see cref="AppSettings"/>. Explicit lambdas, no reflection (docs/SETTINGS.md
/// principle 5). Laws: <c>Get(Set(s, v)) == v</c>, and <c>Set(s, Get(s)) == s</c> (checked for every descriptor by
/// <see cref="SettingDescriptor.CheckLaws"/>).
/// </summary>
public sealed record Lens<T>(Func<AppSettings, T> Get, Func<AppSettings, T, AppSettings> Set);

public enum EditorHint
{
    Toggle,
    Choice,
    Number,
    Text,
    Custom,
}

public enum Severity
{
    Info,
    Warning,
    Error,
}

public sealed record Validation(Severity Severity, string Message);

public sealed record Choice<T>(T Value, string Label, string? Description);

public sealed record NumberRange(decimal Min, decimal Max, decimal Step, string? Unit);

/// <summary>
/// A setting declared once (docs/SETTINGS.md 4.1): name, description, default, range, validation and where it is
/// stored. Rows, reset to default, undo, deep links, the self-test and the coverage test all come from it.
/// </summary>
public abstract record SettingDescriptor(SettingKey Key, string Name, string Description, EditorHint Hint)
{
    /// <summary>e.g. the folder rows while Save to folder is off. Null: always enabled.</summary>
    public Func<AppSettings, bool>? EnabledWhen { get; init; }

    public bool RestartRequired { get; init; }

    /// <summary>Reserved: Simple / Full (docs/SETTINGS.md 8).</summary>
    public bool Advanced { get; init; }

    /// <summary>Reserved: search (docs/SETTINGS.md 8).</summary>
    public IReadOnlyList<string> Keywords { get; init; } = [];

    /// <summary>
    /// The schema laws for this descriptor, as a list of problems (empty when it holds them): its default equals the
    /// value in <c>new AppSettings()</c>; get after set returns the value; set of the current value changes nothing;
    /// setting a value and then the old one gives back the original settings. Checked on <paramref name="sample"/>
    /// with the default, the sample's own value, the choices, the range ends, and a toggled bool. Used by unit tests
    /// and the schema self-test; every descriptor of every page is fed through it.
    /// </summary>
    public abstract IReadOnlyList<string> CheckLaws(AppSettings sample);

    /// <summary>Calls back with the typed descriptor: how UI code reaches <c>SettingDescriptor&lt;T&gt;</c> without
    /// reflection (each row is built by a generic method for its own T).</summary>
    public abstract TResult Accept<TResult>(ISettingVisitor<TResult> visitor);
}

/// <summary>Receives a descriptor with its value type (<see cref="SettingDescriptor.Accept"/>).</summary>
public interface ISettingVisitor<out TResult>
{
    TResult Visit<T>(SettingDescriptor<T> descriptor);
}

public sealed record SettingDescriptor<T>(SettingKey Key, string Name, string Description, EditorHint Hint, Lens<T> Lens, T Default)
    : SettingDescriptor(Key, Name, Description, Hint)
{
    /// <summary>Null when the value is acceptable. An invalid entry stays in the control with its message and the
    /// setting keeps its last valid value.</summary>
    public Func<T, Validation?>? Validate { get; init; }

    public IReadOnlyList<Choice<T>>? Choices { get; init; }

    public NumberRange? Range { get; init; }

    /// <summary>How a value reads in words (the reset button's tooltip, "Reset to default (the default folder)");
    /// null: the choice's label, the number with its unit, or the value's own text.</summary>
    public Func<T, string>? Format { get; init; }

    /// <summary>
    /// Values of the setting's own domain that <see cref="Choices"/> and <see cref="Range"/> do not describe (a file
    /// name pattern, the palette's colours). The lens laws are checked on them, and the schema self-test sets each one
    /// through the row's control. Values that depend on where the app runs (a folder in the test profile, the probe
    /// chords of a test run) are not here: the self-test takes those from the row's editor type.
    /// </summary>
    public IReadOnlyList<T>? Samples { get; init; }

    public override TResult Accept<TResult>(ISettingVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return visitor.Visit(this);
    }

    public override IReadOnlyList<string> CheckLaws(AppSettings sample)
    {
        ArgumentNullException.ThrowIfNull(sample);
        var problems = new List<string>();
        var eq = EqualityComparer<T>.Default;
        var fresh = Lens.Get(new AppSettings());
        if (!eq.Equals(Default, fresh)) problems.Add($"{Key}: default {Default} differs from new AppSettings() ({fresh})");

        var current = Lens.Get(sample);
        if (Lens.Set(sample, current) != sample) problems.Add($"{Key}: setting the current value {current} changed the settings");
        foreach (var v in Candidates(current))
        {
            var set = Lens.Set(sample, v);
            var got = Lens.Get(set);
            if (!eq.Equals(got, v)) problems.Add($"{Key}: set {v} then get returned {got}");
            if (Lens.Set(set, current) != sample) problems.Add($"{Key}: set {v} then {current} did not give back the original settings");
        }
        return problems;
    }

    private IEnumerable<T> Candidates(T current)
    {
        yield return Default;
        yield return current;
        if (Choices != null)
        {
            foreach (var c in Choices) yield return c.Value;
        }
        if (Samples != null)
        {
            foreach (var s in Samples) yield return s;
        }
        if (current is bool b) yield return (T)(object)!b;
        if (Range is { } r)
        {
            if (typeof(T) == typeof(int))
            {
                yield return (T)(object)(int)r.Min;
                yield return (T)(object)(int)r.Max;
            }
            else if (typeof(T) == typeof(decimal))
            {
                yield return (T)(object)r.Min;
                yield return (T)(object)r.Max;
            }
            else if (typeof(T) == typeof(double))
            {
                yield return (T)(object)(double)r.Min;
                yield return (T)(object)(double)r.Max;
            }
        }
    }
}

/// <summary>
/// Where a row reads and writes its value (docs/SETTINGS.md 4.1). The default source is a lens over
/// <see cref="SettingsService"/> (<see cref="SettingValueSource{T}"/>); a setting whose real value lives elsewhere (the
/// Run key, a secret store) supplies its own. The descriptor is the same either way.
/// </summary>
public interface IValueSource<T>
{
    T Current { get; }

    /// <summary>Raised when <see cref="Current"/> changed, from any writer.</summary>
    event Action? Changed;

    ValueTask<CommitResult> CommitAsync(T value, ChangeOrigin origin);
}
