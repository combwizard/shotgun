using System.Text.Json.Nodes;

namespace Shotgun.Core.Settings.Migration;

/// <summary>
/// One step of the settings.json format: turns a file of <see cref="FromVersion"/> into one of
/// <c>FromVersion + 1</c>. It works on the JSON tree, before typed deserialization, so it can read members the typed
/// model no longer has. A step decides by content, not only by the version number: hand-written and early files may
/// have no <c>version</c> member and are read as version 1, so a step must leave a file that is already in the new
/// form unchanged.
/// </summary>
public interface ISettingsMigration
{
    int FromVersion { get; }

    /// <summary>Changes <paramref name="root"/> in place and says what it changed in <paramref name="issues"/>.</summary>
    void Apply(JsonObject root, ICollection<string> issues);
}

/// <summary>The ordered migration steps (docs/SETTINGS.md 3.1): one per version, from 1 to <see cref="AppSettings.CurrentVersion"/>.</summary>
public static class SettingsMigrations
{
    /// <summary>In order; step <c>i</c> migrates from version <c>i + 1</c>. Checked by a unit test.</summary>
    public static IReadOnlyList<ISettingsMigration> Steps { get; } = [new V1ToV2()];

    /// <summary>The version a file without a <c>version</c> member (or with one below 1) is read as.</summary>
    public const int ImplicitVersion = 1;

    /// <summary>
    /// Runs every step from <paramref name="fromVersion"/> up to <see cref="AppSettings.CurrentVersion"/> and sets
    /// <c>version</c> to the current one. A file of the current or a newer version is left alone.
    /// </summary>
    public static void Run(JsonObject root, int fromVersion, ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(issues);
        if (fromVersion >= AppSettings.CurrentVersion) return;
        foreach (var step in Steps)
        {
            if (step.FromVersion >= Math.Max(fromVersion, ImplicitVersion)) step.Apply(root, issues);
        }
        root["version"] = AppSettings.CurrentVersion;
    }
}
