using Shotgun.App.Settings;
using Shotgun.App.Shell;
using Shotgun.Core.Settings;

namespace Shotgun.App.Tests;

/// <summary>Launch at sign-in (docs/SETTINGS.md 3.3, 4.1): <see cref="StartupGate"/> and <see cref="LaunchAtSignInSource"/>
/// over a fake registration (never the real Run key) and a service on a temporary folder.</summary>
public sealed class LaunchAtSignInTests : IDisposable
{
    private const string Exe = @"C:\Apps\Shotgun\Shotgun.exe";

    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("shotgun-startup-");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _dir.Delete(recursive: true);

    /// <summary>A registration in memory; writes can be made not to take, or to fail.</summary>
    private sealed class FakeRegistration : IStartupRegistration
    {
        private int _queries;
        private int _writes;

        public string? Command { get; set; }

        /// <summary>False: a write returns without error but changes nothing (Windows did not keep it).</summary>
        public bool KeepWrites { get; set; } = true;

        public Exception? FailWrite { get; set; }

        public int Queries => Volatile.Read(ref _queries);

        public int Writes => Volatile.Read(ref _writes);

        public string Location => "test registration";

        public StartupState Query(string exePath)
        {
            Interlocked.Increment(ref _queries);
            return new StartupState(Command, IStartupRegistration.IsCommandFor(Command, exePath), false);
        }

        public void SetEnabled(bool enabled, string exePath)
        {
            Interlocked.Increment(ref _writes);
            if (FailWrite != null) throw FailWrite;
            if (KeepWrites) Command = enabled ? IStartupRegistration.CommandFor(exePath) : null;
        }
    }

    private static AppSettings With(bool on) => new() { General = new GeneralSettings { LaunchAtSignIn = on } };

    private SettingsService Service()
    {
        var service = new SettingsService(new SettingsStore(Path.Combine(_dir.FullName, "settings.json"), Core.IO.PhysicalFileSystem.Instance, Core.Time.SystemClock.Instance));
        service.Load();
        return service;
    }

    [Fact]
    public async Task The_gate_writes_nothing_when_the_registration_already_says_so()
    {
        var reg = new FakeRegistration { Command = IStartupRegistration.CommandFor(Exe) };
        var gate = new StartupGate(reg, () => Exe);
        Assert.True(gate.Applies(With(false), With(true)));
        Assert.False(gate.Applies(With(true), With(true) with { Output = new OutputSettings { CopyToClipboard = false } }));
        Assert.True((await gate.TryApplyAsync(With(false), With(true))).Applied);
        Assert.Equal(0, reg.Writes);
        reg.Command = null;
        Assert.True((await gate.TryApplyAsync(With(true), With(false))).Applied);
        Assert.Equal(0, reg.Writes);
    }

    [Fact]
    public async Task The_gate_refuses_when_the_write_does_not_take()
    {
        var reg = new FakeRegistration { KeepWrites = false };
        var gate = new StartupGate(reg, () => Exe);
        var on = await gate.TryApplyAsync(With(false), With(true));
        Assert.False(on.Applied);
        Assert.Equal("Windows did not keep the start-up entry.", on.Error);
        reg.Command = IStartupRegistration.CommandFor(Exe);
        var off = await gate.TryApplyAsync(With(true), With(false));
        Assert.False(off.Applied);
        Assert.Equal("The start-up entry could not be removed.", off.Error);
        Assert.Equal(2, reg.Writes);
    }

    [Fact]
    public async Task The_gate_refuses_with_the_error_when_the_write_fails()
    {
        var reg = new FakeRegistration { FailWrite = new UnauthorizedAccessException("Access is denied.") };
        var r = await new StartupGate(reg, () => Exe).TryApplyAsync(With(false), With(true));
        Assert.False(r.Applied);
        Assert.Equal("Could not change it: Access is denied.", r.Error);
    }

    [Fact]
    public async Task A_change_the_registration_does_not_show_is_refused_even_after_the_service_applied_it()
    {
        // No gate: the service applies the flag and writes nothing outside; the registration then does not say so.
        using var service = Service();
        var reg = new FakeRegistration();
        var source = new LaunchAtSignInSource(service, reg, Exe);
        var r = await source.CommitAsync(true, ChangeOrigin.Ui);
        Assert.False(r.Applied);
        Assert.Equal("Windows did not keep the change.", r.Error);
        Assert.False(source.Current);
        Assert.False(service.Current.General.LaunchAtSignIn); // synced back to what the registration says
        service.Flush(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_sync_has_its_own_origin_and_starts_no_further_refresh()
    {
        using var service = Service();
        var reg = new FakeRegistration { Command = IStartupRegistration.CommandFor(Exe) }; // registered outside Shotgun
        service.AddGate(new StartupGate(reg, () => Exe));
        var origins = new List<ChangeOrigin>();
        service.Changed += c => origins.Add(c.Origin);
        var source = new LaunchAtSignInSource(service, reg, Exe);
        int changed = 0;
        source.Changed += () => changed++; // the first listener starts a refresh
        await source.Refreshed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await Task.Delay(100, Ct);
        await source.Refreshed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(source.Current);
        Assert.True(service.Current.General.LaunchAtSignIn);
        Assert.Equal([ChangeOrigin.Sync], origins);
        Assert.Equal(2, reg.Queries); // the refresh, and the gate's check (which writes nothing)
        Assert.Equal(0, reg.Writes);
        Assert.Equal(1, changed);
        service.Flush(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task A_toggle_reads_the_registration_before_and_after_and_its_own_commit_starts_no_third_refresh()
    {
        using var service = Service();
        var reg = new FakeRegistration();
        service.AddGate(new StartupGate(reg, () => Exe));
        var source = new LaunchAtSignInSource(service, reg, Exe);
        source.Changed += () => { };
        await source.Refreshed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        int before = reg.Queries;
        Assert.True((await source.CommitAsync(true, ChangeOrigin.Ui)).Applied);
        await source.Refreshed.WaitAsync(TimeSpan.FromSeconds(5), Ct); // a refresh started by the commit itself would be this one
        Assert.True(source.Current);
        Assert.Equal(IStartupRegistration.CommandFor(Exe), reg.Command);
        Assert.Equal(4, reg.Queries - before); // refresh, the gate's check before and after its write, refresh
        Assert.Equal(1, reg.Writes);
        service.Flush(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Another_writer_changing_the_flag_reads_the_registration_again()
    {
        using var service = Service();
        var reg = new FakeRegistration();
        service.AddGate(new StartupGate(reg, () => Exe));
        var source = new LaunchAtSignInSource(service, reg, Exe);
        int changed = 0;
        source.Changed += () => changed++;
        await source.Refreshed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True((await service.UpdateAsync(s => s with { General = s.General with { LaunchAtSignIn = true } }, "harness", ChangeOrigin.Harness)).Applied);
        await source.Refreshed.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(source.Current);
        Assert.Equal(1, changed);
        service.Flush(TimeSpan.FromSeconds(5));
    }
}

/// <summary>The Status screen's attention comes from the hub (docs/SETTINGS.md 2.5).</summary>
public sealed class StatusAttentionTests
{
    [Fact]
    public void The_status_screen_shows_the_hubs_state_for_the_settings_file()
    {
        var hub = new AttentionHub();
        using var screen = new StatusScreen(hub);
        int raised = 0;
        screen.AttentionChanged += () => raised++;
        Assert.True(screen.Attention.IsNone);
        hub.Set(StatusScreen.SettingsAttentionKey, Attention.Error("Settings could not be saved: disk full"));
        Assert.Equal(AttentionLevel.Error, screen.Attention.Level);
        hub.Set("output#folder", Attention.Warning("unreachable")); // another screen's
        Assert.Equal(1, raised);
        hub.Set(StatusScreen.SettingsAttentionKey, Attention.None);
        Assert.True(screen.Attention.IsNone);
        Assert.Equal(2, raised);
    }
}
