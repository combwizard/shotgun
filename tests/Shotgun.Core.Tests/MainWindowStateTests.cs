using System.Text;
using Shotgun.Core.Profiles;
using Shotgun.Core.Settings;

namespace Shotgun.Core.Tests;

/// <summary>state.json (docs/SETTINGS.md 3.5): the settings store's rules, defaults when missing or corrupt.</summary>
public sealed class MainWindowStateTests
{
    private const string File = @"C:\profile\local\Shotgun\state.json";

    [Fact]
    public void Round_trip_keeps_the_last_screen_and_the_size()
    {
        var fs = new FakeFileSystem();
        var store = new MainWindowStateStore(File, fs);
        var state = new MainWindowState { LastScreen = "general", Width = 1234.5, Height = 801 };
        Assert.True(store.Save(state));
        Assert.Equal(state, store.Load());
        Assert.Contains("\"lastScreen\": \"general\"", fs.Text(File), StringComparison.Ordinal);
        Assert.DoesNotContain(fs.Files, f => f.EndsWith(".tmp", StringComparison.Ordinal)); // written atomically, no temp left
    }

    [Fact]
    public void A_missing_file_gives_defaults() =>
        Assert.Equal(new MainWindowState(), new MainWindowStateStore(File, new FakeFileSystem()).Load());

    [Theory]
    [InlineData("{ not json")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[1, 2]")]
    [InlineData("{\"width\": \"wide\"}")]
    public void A_corrupt_file_gives_defaults_and_the_next_save_replaces_it(string content)
    {
        var fs = new FakeFileSystem();
        fs.Put(File, content);
        var store = new MainWindowStateStore(File, fs);
        Assert.Equal(new MainWindowState(), store.Load());
        Assert.True(store.Save(new MainWindowState { LastScreen = "status", Width = 900, Height = 600 }));
        Assert.Equal("status", store.Load().LastScreen);
    }

    [Fact]
    public void Bad_values_are_repaired()
    {
        var fs = new FakeFileSystem();
        fs.Put(File, "{\"lastScreen\": \"   \", \"width\": -5, \"height\": 1e300, \"unknown\": 1}");
        var s = new MainWindowStateStore(File, fs).Load();
        Assert.Null(s.LastScreen);
        Assert.Equal(0, s.Width);
        Assert.Equal(0, s.Height);
        fs.Put(File, "{\"lastScreen\": \"" + new string('x', MainWindowState.MaxScreenIdLength + 1) + "\"}");
        Assert.Null(new MainWindowStateStore(File, fs).Load().LastScreen);
    }

    [Fact]
    public void A_bom_is_accepted()
    {
        var fs = new FakeFileSystem();
        fs.Put(File, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{\"lastScreen\": \"editor\"}")]);
        Assert.Equal("editor", new MainWindowStateStore(File, fs).Load().LastScreen);
    }

    [Fact]
    public void An_unwritable_file_is_logged_not_thrown()
    {
        var fs = new FakeFileSystem { FailMove = new IOException("locked") };
        Assert.False(new MainWindowStateStore(File, fs).Save(new MainWindowState { LastScreen = "general" }));
    }

    [Fact]
    public void The_state_file_is_next_to_the_logs_folder()
    {
        Assert.Equal(@"C:\t\local\Shotgun\state.json", ProfilePaths.Isolated(@"C:\t").StateFile);
        Assert.Equal(@"C:\Users\u\AppData\Local\Shotgun\state.json",
            ProfilePaths.ForUser(@"C:\Users\u\AppData\Roaming", @"C:\Users\u\AppData\Local", @"C:\Users\u\Pictures").StateFile);
    }
}
