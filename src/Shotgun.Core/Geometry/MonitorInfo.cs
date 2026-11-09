namespace Shotgun.Core.Geometry;

/// <summary>A monitor as seen by a per-monitor-DPI-aware process: everything in physical pixels.</summary>
/// <param name="DeviceName">GDI device name, e.g. <c>\\.\DISPLAY1</c>.</param>
/// <param name="Bounds">Monitor rectangle in virtual-screen pixels.</param>
/// <param name="WorkArea">Monitor rectangle minus the taskbar and app bars.</param>
/// <param name="Dpi">Effective DPI (96 = 100 %).</param>
/// <param name="IsPrimary">The primary monitor (its top-left is the virtual-screen origin).</param>
public sealed record MonitorInfo(string DeviceName, PxRect Bounds, PxRect WorkArea, int Dpi, bool IsPrimary)
{
    /// <summary>Scale factor relative to 96 DPI (1.5 = 150 %).</summary>
    public double Scale => Dpi / 96.0;

    /// <summary>Short name for logs and the <c>--on-monitor</c> flag, e.g. <c>DISPLAY1</c>.</summary>
    public string ShortName => DeviceName.StartsWith(@"\\.\", StringComparison.Ordinal) ? DeviceName[4..] : DeviceName;

    public override string ToString() =>
        $"{ShortName} bounds={Bounds} work={WorkArea} dpi={Dpi} ({Scale * 100:F0}%){(IsPrimary ? " primary" : "")}";
}
