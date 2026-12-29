using System.Globalization;

namespace Shotgun.Core.Capture;

/// <summary>
/// Environment switches for backend comparisons (docs/TESTING.md, "Comparison switches"): GDI threading mode and bands, the
/// backend <c>auto</c> uses for SDR outputs, what DXGI keeps between captures and its first-frame budget. They change
/// how the shipped exe captures, so they are honoured only in automated runs (<c>--selftest*</c>, <c>--measure</c> and
/// its children); a user's process ignores whatever happens to be in its environment.
/// </summary>
/// <param name="GdiMode">"parallel" (default), "serial" or "single".</param>
/// <param name="GdiBands">Bands per monitor above the band threshold (default 2, 1..8).</param>
/// <param name="SdrBackend">What <c>auto</c> uses for SDR outputs; null = the measured default.</param>
/// <param name="DxgiKeep">"nothing", "device" or "duplication"; null = the default (nothing).</param>
/// <param name="FirstFrameTimeoutMs">DXGI first-frame budget (0..2000 ms); null = the default.</param>
public sealed record CaptureComparisonSwitches(string GdiMode, int GdiBands, CaptureMethod? SdrBackend, string? DxgiKeep, uint? FirstFrameTimeoutMs)
{
    public static CaptureComparisonSwitches Defaults { get; } = new("parallel", 2, null, null, null);

    public const string ModeVariable = "SHOTGUN_CAPTURE_MODE";
    public const string BandsVariable = "SHOTGUN_CAPTURE_BANDS";
    public const string SdrBackendVariable = "SHOTGUN_SDR_BACKEND";
    public const string KeepVariable = "SHOTGUN_DXGI_KEEP";
    public const string FirstFrameVariable = "SHOTGUN_DXGI_FIRST_FRAME_MS";

    /// <summary>The switches from <paramref name="environment"/>, or <see cref="Defaults"/> when not <paramref name="allowed"/>.</summary>
    public static CaptureComparisonSwitches Read(Func<string, string?> environment, bool allowed)
    {
        ArgumentNullException.ThrowIfNull(environment);
        if (!allowed) return Defaults;
        return new CaptureComparisonSwitches(
            environment(ModeVariable) is "serial" or "single" ? environment(ModeVariable)! : "parallel",
            int.TryParse(environment(BandsVariable), NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) && b is >= 1 and <= 8 ? b : 2,
            environment(SdrBackendVariable) switch
            {
                "gdi" => CaptureMethod.Gdi,
                "dxgi" => CaptureMethod.Dxgi,
                _ => null,
            },
            environment(KeepVariable) is "nothing" or "device" or "duplication" ? environment(KeepVariable) : null,
            uint.TryParse(environment(FirstFrameVariable), NumberStyles.Integer, CultureInfo.InvariantCulture, out var t) && t <= 2000 ? t : null);
    }

    /// <summary>Any switch differs from the default (logged, so a measurement says what it measured).</summary>
    public bool IsCustom => this != Defaults;
}
