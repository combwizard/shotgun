namespace Shotgun.Core.Settings.Schema;

/// <summary>
/// Facts about the settings model that are not one descriptor's (docs/SETTINGS.md 3.4): which members are state the
/// app writes rather than settings the user sets, and checks over a whole set of descriptors.
/// </summary>
public static class SettingsSchema
{
    /// <summary>
    /// Members of <see cref="AppSettings"/> that the app writes for itself and that have no row, with the reason.
    /// Reset-all leaves them alone, the history never sees them, and the coverage test accepts them without a
    /// descriptor. The one explicit table: add a member here or give it a descriptor, never both.
    /// </summary>
    /// <remarks>
    /// A member that has a row and is also written elsewhere is a setting, not state: the editor's colour and stroke
    /// (the editor remembers the last ones picked) and launch at sign-in (its row reads the Run key through its own
    /// value source). The history's stale check covers the other writer.
    /// </remarks>
    public static IReadOnlyDictionary<SettingKey, string> StateKeys { get; } = new Dictionary<SettingKey, string>
    {
        [new("output.nextCounter")] = "the {counter} token's next value; taken by every save that uses it",
    };

    public static bool IsState(SettingKey key) => StateKeys.ContainsKey(key);

    /// <summary>Keys declared more than once (each listed once).</summary>
    public static IReadOnlyList<SettingKey> DuplicateKeys(IEnumerable<SettingDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        return descriptors.GroupBy(d => d.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
    }
}
