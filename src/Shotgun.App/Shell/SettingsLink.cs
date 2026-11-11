namespace Shotgun.App.Shell;

/// <summary>
/// A deep link into the main window (docs/SETTINGS.md 2.4): <c>screen</c> or <c>screen#key</c>, where the key is a
/// setting key (<c>capture.hotkey</c>) or the id of a section or row (<c>about</c>, <c>spool</c>). Used by
/// <c>--open-settings</c>, toast actions and the harness. Pure: whether the link names a real screen and row is decided
/// by the window when it follows it (an unknown one opens the first screen and logs a warning).
/// </summary>
internal static class SettingsLink
{
    /// <summary>The link to <paramref name="screen"/>, scrolled to <paramref name="key"/> when one is given.</summary>
    public static string To(string screen, string? key = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(screen);
        return string.IsNullOrEmpty(key) ? screen : screen + "#" + key;
    }

    /// <summary>The screen and the key of a link; the key is null when the link has none (or nothing after the '#').</summary>
    public static (string Screen, string? Key) Parse(string link)
    {
        ArgumentNullException.ThrowIfNull(link);
        link = link.Trim();
        int hash = link.IndexOf('#', StringComparison.Ordinal);
        if (hash < 0) return (link, null);
        string key = link[(hash + 1)..];
        return (link[..hash], key.Length == 0 ? null : key);
    }
}
