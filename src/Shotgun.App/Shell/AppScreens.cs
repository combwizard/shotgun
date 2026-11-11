using Shotgun.App.Capture;
using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;

namespace Shotgun.App.Shell;

/// <summary>A settings page as the composition root registers it: its screen id, rail order and page factory.</summary>
/// <param name="Id">The screen id; the page the factory builds must have the same one (the registry checks it).</param>
internal sealed record PageRegistration(string Id, int Order, Func<SettingsPage> Build);

/// <summary>
/// The main window's screens in one table (docs/SETTINGS.md 2.3, 4.2). <c>AppHost.Compose</c> registers them as
/// factories (nothing is built before the window opens), and the coverage tests and the self-test read the same table,
/// so a new page is covered by them without other edits.
/// </summary>
internal static class AppScreens
{
    /// <summary>The settings pages, in rail order: Capture, Output, Editor, General.</summary>
    public static IReadOnlyList<PageRegistration> Pages { get; } =
    [
        new(CaptureSettingsPage.Id, 10, CaptureSettingsPage.Build),
        new(OutputSettingsPage.Id, 20, OutputSettingsPage.Build),
        new(EditorSettingsPage.Id, 30, EditorSettingsPage.Build),
        new(GeneralSettingsPage.Id, 40, GeneralSettingsPage.Build),
    ];

    /// <summary>Every page of <see cref="Pages"/>, then the Status screen at the bottom of the rail.</summary>
    public static void RegisterAll(ScreenRegistry registry, AttentionHub hub)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(hub);
        foreach (var page in Pages) RegisterPage(registry, hub, page);
        registry.Add(new ScreenRegistration(StatusScreen.Id, 100, AtBottom: true, () => new StatusScreen(hub)));
    }

    /// <summary>One settings page as a screen factory (also the self-test's lab page).</summary>
    public static void RegisterPage(ScreenRegistry registry, AttentionHub hub, PageRegistration page)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(page);
        registry.Add(new ScreenRegistration(page.Id, page.Order, AtBottom: false, () => new SettingsPageScreen(page.Build(), hub)));
    }
}
