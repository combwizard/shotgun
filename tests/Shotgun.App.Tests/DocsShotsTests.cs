using Shotgun.App.Editor;
using Shotgun.App.Harness;
using Shotgun.Core.Geometry;

namespace Shotgun.App.Tests;

/// <summary>--docs-shots (Harness/DocsShots.cs): the flag, the file names the docs link, and the generated desktop's layout.</summary>
public sealed class DocsShotsTests
{
    private static readonly string[] Themes = ["light", "dark"];
    private static readonly string[] Screens = ["capture", "output", "editor", "general", "status"];

    [Fact]
    public void The_flag_is_an_automated_mode_that_needs_an_isolated_profile()
    {
        Assert.Throws<FormatException>(() => AppOptions.Parse(["--docs-shots", @"C:\out"]));
        Assert.Throws<FormatException>(() => AppOptions.Parse(["--docs-shots"]));
        var o = AppOptions.Parse(["--docs-shots", @"C:\out", "--profile-dir", @"C:\t", "--exit-after", "120"]);
        Assert.Equal(@"C:\out", o.DocsShotsDir);
        Assert.True(o.IsAutomated);
        Assert.Equal("docs-shots", o.Role);
    }

    [Fact]
    public void The_file_names_are_the_ones_the_docs_link()
    {
        var expected = new List<string>();
        foreach (var t in Themes)
        {
            expected.AddRange([$"editor-{t}.png", $"toolbar-{t}.png", $"onscreen-{t}.png", $"toast-saved-{t}.png", $"toast-retry-{t}.png"]);
            expected.AddRange(Screens.Select(s => $"settings-{s}-{t}.png"));
        }
        expected.AddRange(["overlay.png", "overlay-snap.png"]);
        Assert.Equal(expected.Order(), DocsShots.ExpectedFiles.Order());
        Assert.Equal(DocsShots.ExpectedFiles.Count, DocsShots.ExpectedFiles.Distinct().Count());
    }

    [Fact]
    public void The_generated_desktop_is_laid_out_for_the_pictures()
    {
        var mon = DocsDesktop.Monitor;
        Assert.Equal(new PxRect(0, 0, 3840, 2160), mon.Bounds);
        Assert.Equal(2.0, mon.Scale);
        var work = mon.WorkArea;
        foreach (var w in new[] { DocsDesktop.DocumentWindow, DocsDesktop.ChartWindow, DocsDesktop.TasksWindow })
        {
            Assert.True(work.Contains(DocsDesktop.ToPx(w)), $"{w} is not inside the work area");
        }
        // The editor picture shows the document and the chart whole; the on-screen region holds the chart and stays
        // clear of the toolbar at the top of the work area.
        Assert.True(DocsShots.EditorCapture.Contains(DocsDesktop.DocumentWindow) && DocsShots.EditorCapture.Contains(DocsDesktop.ChartWindow));
        Assert.True(DocsShots.OnScreenRegion.Contains(DocsDesktop.ChartWindow));
        var toolbar = OnScreenToolbarPlacement.RectFor(mon, ToolbarSpot.Top, new PxSize(2068, 98));
        Assert.False(toolbar.Intersects(DocsDesktop.ToPx(DocsShots.OnScreenRegion)));
    }
}
