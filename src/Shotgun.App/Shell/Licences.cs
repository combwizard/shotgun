using System.Text;
using Shotgun.Core.IO;

namespace Shotgun.App.Shell;

/// <summary>
/// Shotgun's own licence and those of the software inside the exe (Notices.targets composes and embeds them), so a copy
/// of the exe on its own still carries them and they can be read offline.
/// </summary>
internal static class Licences
{
    /// <summary>LICENSE, then THIRD-PARTY-NOTICES.txt.</summary>
    public static string ReadText() => $"Shotgun {AppInfo.Version}\r\n\r\n{Read("LICENSE").Trim()}\r\n\r\n{Read("THIRD-PARTY-NOTICES.txt")}";

    /// <summary>Writes the text to <paramref name="path"/> (replacing one from another version). Call it on a worker.</summary>
    public static void WriteTo(IFileSystem fs, string path)
    {
        ArgumentNullException.ThrowIfNull(fs);
        fs.CreateDirectory(Path.GetDirectoryName(path)!);
        AtomicFile.Write(fs, path, Encoding.UTF8.GetBytes(ReadText()));
    }

    private static string Read(string resource)
    {
        using var s = typeof(Licences).Assembly.GetManifestResourceStream(resource) ?? throw new InvalidOperationException($"{resource} is not embedded");
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }
}
