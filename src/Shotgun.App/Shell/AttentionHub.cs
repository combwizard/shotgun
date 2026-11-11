namespace Shotgun.App.Shell;

/// <summary>
/// Where the services that own a state push what needs action (docs/SETTINGS.md 2.5), so the main window's rail and
/// "On this page" dots, and later the tray, can show it. Keys are a screen id ("capture") or a screen and a section
/// ("output#folder"). Costs nothing until something pushes; UI thread only.
/// </summary>
internal sealed class AttentionHub
{
    private readonly Dictionary<string, Attention> _states = new(StringComparer.Ordinal);

    /// <summary>Raised with the key whose state changed.</summary>
    public event Action<string>? Changed;

    /// <summary>Sets the state of a key; <see cref="Attention.None"/> clears it. Nothing is raised when it is unchanged.</summary>
    public void Set(string key, Attention attention)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(attention);
        var old = Get(key);
        if (old == attention) return;
        if (attention.IsNone) _states.Remove(key);
        else _states[key] = attention;
        Changed?.Invoke(key);
    }

    public Attention Get(string key) => _states.TryGetValue(key, out var a) ? a : Attention.None;

    /// <summary>The worst state of a screen: its own key and every one of its sections.</summary>
    public Attention ForScreen(string screenId)
    {
        var worst = Get(screenId);
        string prefix = screenId + "#";
        foreach (var (key, a) in _states)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal)) worst = Attention.Worst(worst, a);
        }
        return worst;
    }

    /// <summary>The screen a key belongs to ("output#folder" -> "output").</summary>
    public static string ScreenOf(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        int hash = key.IndexOf('#', StringComparison.Ordinal);
        return hash < 0 ? key : key[..hash];
    }
}
