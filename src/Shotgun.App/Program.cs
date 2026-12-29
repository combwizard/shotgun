using Avalonia;
using Shotgun.App.Harness;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Profiles;
using Shotgun.Platform.Windows;

namespace Shotgun.App;

/// <summary>What Main hands to the Avalonia application.</summary>
internal sealed record StartupContext(AppOptions Options, ProfilePaths Profile, SingleInstance Instance);

internal static class Program
{
    public const int ExitOk = 0;
    public const int ExitFailure = 1;
    public const int ExitUsage = 2;

    public static StartupContext Startup { get; private set; } = null!;

    public static int ExitCode { get; set; }

    [STAThread]
    public static int Main(string[] args)
    {
        Timing.MarkMain();
        AppOptions options;
        try
        {
            options = AppOptions.Parse(args);
        }
        catch (FormatException ex) // includes numbers out of range (AppOptions turns OverflowException into one)
        {
            // WinExe: no console. Nothing is written anywhere before we know which profile to use.
            System.Diagnostics.Debug.WriteLine("Shotgun: " + ex.Message);
            return ExitUsage;
        }

        var profile = options.ProfileDir != null
            ? ProfilePaths.Isolated(options.ProfileDir)
            : ProfilePaths.ForUser(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));

        using var sink = new FileLogSink(profile.LogsDirectory, options.Role);
        Log.SetSink(sink);
        Log.AllowWindowTitles = options.DebugLogTitles;
        if (options.IsAutomated) NativeCursor.DisableMovementForAutomation();
        Log.Info($"start: Shotgun {Shell.AppInfo.Version}, {Shell.AppInfo.Build}; process start -> Main {Timing.PreMainMs:F1} ms; args: {string.Join(' ', args)}; profile: {(profile.IsIsolated ? profile.IsolatedRoot : "user")}");

        // Every run with an isolated profile uses the profile-file fake for "launch at sign-in"; nothing here may
        // write the real HKCU Run key (CLAUDE.md rule 5). Automated runs prove it: the value is read before and after.
        string? runKeyBefore = options.IsAutomated ? RunKeyStartupRegistration.ReadValue() : null;
        try
        {
            int code = RunApp(options, profile, args);
            if (options.IsAutomated)
            {
                var runKeyAfter = RunKeyStartupRegistration.ReadValue();
                if (runKeyAfter != runKeyBefore)
                {
                    Log.Error($"RUN KEY CHANGED during an automated run: before {(runKeyBefore == null ? "no Shotgun value" : "a Shotgun value")}, after {(runKeyAfter == null ? "none" : "a Shotgun value")}");
                    return ExitFailure;
                }
                if (runKeyAfter == null) Log.Info("real Run key: no Shotgun value before or after this run");
                else Log.Warn("real Run key: a Shotgun value exists (the user's own registration), unchanged by this run");
            }
            return code;
        }
        catch (Exception ex)
        {
            Log.Error("FATAL", ex);
            return ExitFailure;
        }
        finally
        {
            Log.SetSink(null);
        }
    }

    private static int RunApp(AppOptions options, ProfilePaths profile, string[] args)
    {
        if (options.MeasureOut != null) return MeasureHarness.Run(options, profile);

        var scope = SingleInstance.ScopeFor(profile.IsolatedRoot);
        using var instance = SingleInstance.TryAcquire(scope);
        if (instance == null)
        {
            // This process was just started by the user, so it may take the foreground: it hands that right to the
            // running instance before it signals, so the Settings window can come to the front (docs/SETTINGS.md 2.4).
            var signal = SingleInstance.SignalRunningInstance(scope);
            Log.Info($"another instance is running (scope {scope}); asked it to open Settings: {signal}; exiting");
            return ExitOk;
        }

        Startup = new StartupContext(options, profile, instance);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
        Log.Info($"exit code {ExitCode}");
        return ExitCode;
    }

    // Also used by the XAML previewer.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseWin32()
            .UseSkia()
            .UseHarfBuzz()
            .With(new Win32PlatformOptions
            {
                // ANGLE first, software as the fallback; the composition mode stays the default (WinUI composition),
                // which every window's timing and the WYSIWYG pixel checks were measured with.
                RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software],
            });
}
