using Shotgun.Core.Diagnostics;
using Shotgun.Core.Geometry;
using Shotgun.Core.Imaging;
using Shotgun.Core.IO;
using Shotgun.Core.Profiles;

namespace Shotgun.Core.Tests;

public sealed class AtomicFileTests
{
    private const string Dir = @"D:\shots";

    [Fact]
    public void Collisions_get_numbered_suffixes_and_nothing_is_overwritten()
    {
        var fs = new FakeFileSystem();
        fs.Put(Dir + @"\2026-11-09_12-00-00.png", "first");
        fs.Put(Dir + @"\2026-11-09_12-00-00-1.png", "second");
        var path = AtomicFile.WriteUnique(fs, Dir, "2026-11-09_12-00-00", ".png", "third"u8);
        Assert.Equal(Dir + @"\2026-11-09_12-00-00-2.png", path);
        Assert.Equal("first", fs.Text(Dir + @"\2026-11-09_12-00-00.png"));
        Assert.Equal("second", fs.Text(Dir + @"\2026-11-09_12-00-00-1.png"));
        Assert.Equal("third", fs.Text(path));
        Assert.Equal(3, fs.Files.Count); // no temp file left behind
    }

    [Fact]
    public void Free_name_is_used_as_is_via_a_temp_file()
    {
        var fs = new FakeFileSystem();
        var path = AtomicFile.WriteUnique(fs, Dir, "a", ".png", [1, 2, 3]);
        Assert.Equal(Dir + @"\a.png", path);
        Assert.StartsWith("write .a.", fs.Operations[0], StringComparison.Ordinal);
        Assert.Equal("move " + Path.GetFileName(fs.Operations[0]["write ".Length..]) + " -> a.png", fs.Operations[1]);
    }

    [Fact]
    public void Failure_removes_the_temp_file()
    {
        var fs = new FakeFileSystem { FailMove = new UnauthorizedAccessException("denied") };
        Assert.Throws<UnauthorizedAccessException>(() => AtomicFile.WriteUnique(fs, Dir, "a", ".png", [1]));
        Assert.Empty(fs.Files);
    }
}

public sealed class LogFilesTests
{
    [Fact]
    public void Names_parse_back()
    {
        var d = new DateOnly(2026, 11, 9);
        Assert.Equal("shotgun-2026-11-09.log", LogFiles.FileNameFor(d));
        Assert.Equal(d, LogFiles.DateOf("shotgun-2026-11-09.log"));
        Assert.Null(LogFiles.DateOf("other-2026-11-09.log"));
        Assert.Null(LogFiles.DateOf("shotgun-2026-13-40.log"));
    }

    [Fact]
    public void Seven_days_are_kept()
    {
        var today = new DateOnly(2026, 11, 9);
        var names = Enumerable.Range(0, 10).Select(i => LogFiles.FileNameFor(today.AddDays(-i))).Append("notes.txt").ToList();
        var expired = LogFiles.Expired(names, today).ToList();
        Assert.Equal(["shotgun-2026-11-02.log", "shotgun-2026-11-01.log", "shotgun-2026-10-31.log"], expired);
    }

    [Fact]
    public void Window_titles_are_hidden_unless_allowed()
    {
        Log.AllowWindowTitles = false;
        Assert.Equal("<title hidden>", Log.WindowTitle("Secret project - Cursor"));
    }
}

public sealed class ProfilePathsTests
{
    [Fact]
    public void Isolated_profile_keeps_everything_under_its_root()
    {
        var p = ProfilePaths.Isolated(@"C:\temp\shotgun-test-1");
        Assert.True(p.IsIsolated);
        foreach (var path in new[] { p.SettingsFile, p.LogsDirectory, p.SpoolDirectory, p.DefaultSaveFolder })
            Assert.StartsWith(@"C:\temp\shotgun-test-1\", path, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(p.DefaultSaveFolder, p.SaveFolder(null));
        Assert.Equal(@"\\nas\x", p.SaveFolder(@"\\nas\x"));
    }

    [Fact]
    public void User_profile_follows_the_spec()
    {
        var p = ProfilePaths.ForUser(@"C:\Users\u\AppData\Roaming", @"C:\Users\u\AppData\Local", @"C:\Users\u\Pictures");
        Assert.False(p.IsIsolated);
        Assert.Equal(@"C:\Users\u\AppData\Roaming\Shotgun\settings.json", p.SettingsFile);
        Assert.Equal(@"C:\Users\u\AppData\Local\Shotgun\logs", p.LogsDirectory);
        Assert.Equal(@"C:\Users\u\AppData\Local\Shotgun\spool", p.SpoolDirectory);
        Assert.Equal(@"C:\Users\u\Pictures\Shotgun", p.DefaultSaveFolder);
    }
}

public sealed class PixelBufferTests
{
    [Fact]
    public void Copy_fill_and_compare()
    {
        using var a = PixelBuffer.Allocate(new PxSize(8, 6));
        a.Fill(new PxRect(0, 0, 8, 6), 0xFF000000);
        a.Fill(new PxRect(2, 1, 3, 2), 0xFF112233);
        Assert.Equal(0xFF112233u, a.GetPixel(4, 2));
        Assert.Equal(0xFF000000u, a.GetPixel(5, 2));
        using var c = a.Copy(new PxRect(2, 1, 3, 2));
        Assert.Equal(new PxSize(3, 2), c.Size);
        Assert.All(Enumerable.Range(0, 6), i => Assert.Equal(0xFF112233u, c.GetPixel(i % 3, i / 3)));
        using var d = a.Copy(new PxRect(0, 0, 8, 6));
        Assert.True(a.ContentEquals(d));
        d.SetPixel(7, 5, 0xFFFFFFFF);
        Assert.Equal(1, a.CountDifferentPixels(d));
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Copy(new PxRect(6, 0, 3, 1)));
    }

    [Fact]
    public void Disposed_buffer_refuses_access()
    {
        var a = PixelBuffer.Allocate(new PxSize(2, 2));
        a.Dispose();
        Assert.True(a.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => a.GetPixel(0, 0));
        a.Dispose(); // idempotent
    }
}
