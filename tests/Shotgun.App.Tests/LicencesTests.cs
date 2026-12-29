using System.Text;
using Shotgun.App.Shell;
using Shotgun.Core.IO;

namespace Shotgun.App.Tests;

/// <summary>The licence texts that Notices.targets composes and embeds.</summary>
public sealed class LicencesTests
{
    [Theory]
    [InlineData("The Shotgun authors")]
    [InlineData("AvaloniaUI O\u00dc")]
    [InlineData("Nikita Tsukanov")]
    [InlineData("The ANGLE Project Authors")]
    [InlineData("Yann Collet")]
    [InlineData("# HarfBuzz")]
    [InlineData("# skia")]
    [InlineData("# zlib")]
    public void The_text_names_what_the_exe_contains(string expected) => Assert.Contains(expected, Licences.ReadText(), StringComparison.Ordinal);

    [Fact]
    public void Every_heading_with_a_package_has_its_version()
    {
        var text = Licences.ReadText();
        foreach (var name in new[] { "Avalonia", "MicroCom.Runtime", "SkiaSharp", "HarfBuzzSharp", "Avalonia.Angle.Windows.Natives" })
            Assert.Matches($@"(?m)^(ANGLE \()?{System.Text.RegularExpressions.Regex.Escape(name)} \d+\.\d+", text);
    }

    [Fact]
    public void Writing_replaces_the_file_of_another_version()
    {
        var dir = Directory.CreateTempSubdirectory("shotgun-licences-");
        try
        {
            var file = Path.Combine(dir.FullName, "new", "licences.txt");
            Licences.WriteTo(PhysicalFileSystem.Instance, file);
            File.WriteAllText(file, "old");
            Licences.WriteTo(PhysicalFileSystem.Instance, file);
            Assert.Equal(Licences.ReadText(), File.ReadAllText(file, Encoding.UTF8));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
