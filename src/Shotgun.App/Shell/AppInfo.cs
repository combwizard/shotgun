using System.Reflection;
using Avalonia.Controls;

namespace Shotgun.App.Shell;

/// <summary>The version strings the About row, the Status screen and the title bar show, worked out once, when first
/// asked for (not in a static initializer: none may touch Avalonia, docs/SETTINGS.md 7).</summary>
internal static class AppInfo
{
    private static string? s_version;
    private static string? s_build;
    private static string? s_stack;

    /// <summary>"0.1.0".</summary>
    public static string Version => s_version ??= typeof(AppInfo).Assembly.GetName().Version?.ToString(3) ?? "0.1.0";

    /// <summary>"Build 2026-11-12 14:03": when this exe was built (local time of the build machine), to tell builds of one
    /// version apart. Stamped by Shotgun.App.csproj.</summary>
    public static string Build => s_build ??= "Build " + (typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .FirstOrDefault(a => a.Key == "BuildStamp")?.Value ?? "unknown");

    /// <summary>--docs-shots only: the build as the pictures show it (the real one would date them). Set before the
    /// main window is opened.</summary>
    public static void PresentBuild(string build) => s_build = build;

    /// <summary>"Avalonia 12.1.6 · .NET 10.0.0".</summary>
    public static string StackVersions => s_stack ??= $"Avalonia {typeof(Window).Assembly.GetName().Version?.ToString(3) ?? "?"} · .NET {Environment.Version.ToString(3)}";
}
