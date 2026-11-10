using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shotgun.Core.Settings;

/// <summary>
/// Reads a settings enum by name (any case) and writes its name, like <see cref="JsonStringEnumConverter{TEnum}"/>,
/// but an unknown word ("theme": "Purple", or a value a newer version added) does not fail the whole file. It reads
/// as <see cref="UnknownEnumValue.Of{TEnum}"/>, an undefined value that the section's <c>Normalize</c> replaces with the default, and the
/// word is reported through <see cref="SettingsLoadIssues"/> (docs/SETTINGS.md 3.1). A number is read as that value,
/// as before; an undefined number is repaired by <c>Normalize</c> too. Source-generated and trim-safe: one closed
/// instance per enum, listed in <see cref="SettingsJsonContext"/>.
/// </summary>
public sealed class LenientEnumConverter<TEnum> : JsonConverter<TEnum>
    where TEnum : struct, Enum
{
    public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                var word = reader.GetString() ?? "";
                // Enum.TryParse also takes "7" and "A, B"; neither is a name.
                if (word.Length > 0 && !char.IsAsciiDigit(word[0]) && word[0] is not '-' and not '+' && !word.Contains(',', StringComparison.Ordinal)
                    && Enum.TryParse<TEnum>(word, ignoreCase: true, out var named) && Enum.IsDefined(named))
                {
                    return named;
                }
                SettingsLoadIssues.Report($"unknown {typeof(TEnum).Name} '{word}', using the default");
                return UnknownEnumValue.Of<TEnum>();
            case JsonTokenType.Number when reader.TryGetInt32(out int n) && n != int.MinValue:
                return (TEnum)Enum.ToObject(typeof(TEnum), n);
            default:
                SettingsLoadIssues.Report($"unreadable {typeof(TEnum).Name} ({reader.TokenType}), using the default");
                reader.Skip();
                return UnknownEnumValue.Of<TEnum>();
        }
    }

    public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (Enum.IsDefined(value)) writer.WriteStringValue(value.ToString());
        else writer.WriteNumberValue(Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture));
    }
}

/// <summary>The value <see cref="LenientEnumConverter{TEnum}"/> reads an unknown word as.</summary>
public static class UnknownEnumValue
{
    /// <summary>Never a defined value (the settings enums are int-based and start at 0); <c>Normalize</c> replaces it
    /// with the default.</summary>
    public static TEnum Of<TEnum>()
        where TEnum : struct, Enum => (TEnum)Enum.ToObject(typeof(TEnum), int.MinValue);

    public static bool Is<TEnum>(TEnum value)
        where TEnum : struct, Enum => EqualityComparer<TEnum>.Default.Equals(value, Of<TEnum>());
}

/// <summary>
/// Collects what converters repaired while <see cref="SettingsStore"/> deserializes (a converter cannot return
/// issues). Per thread, and only while a <see cref="Collect"/> scope is open; outside one, reports are dropped and the
/// repaired value is still repaired.
/// </summary>
public static class SettingsLoadIssues
{
    [ThreadStatic]
    private static List<string>? t_issues;

    public static Scope Collect(List<string> into)
    {
        var previous = t_issues;
        t_issues = into;
        return new Scope(previous);
    }

    public static void Report(string issue) => t_issues?.Add(issue);

    public readonly struct Scope : IDisposable
    {
        private readonly List<string>? _previous;

        internal Scope(List<string>? previous) => _previous = previous;

        public void Dispose() => t_issues = _previous;
    }
}
