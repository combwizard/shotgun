namespace Shotgun.Core.Capture;

/// <summary>What <c>--capture-backend</c> asks for (V1.md 2.4).</summary>
public enum CaptureBackendRequest
{
    /// <summary>Per output: DXGI for HDR outputs, the measured faster backend for SDR outputs (the default).</summary>
    Auto,

    /// <summary>GDI BitBlt for every output (HDR outputs then come out as Windows' own SDR conversion).</summary>
    Gdi,

    /// <summary>DXGI Desktop Duplication for every output that supports it; GDI for the rest.</summary>
    Dxgi,
}

/// <summary>How one output is read.</summary>
public enum CaptureMethod
{
    Gdi,
    Dxgi,
}

/// <summary>What the selection needs to know about one output.</summary>
/// <param name="DeviceName">GDI device name (the key shared by GDI monitors and DXGI outputs).</param>
/// <param name="IsHdr">The output's colour space is RGB_FULL_G2084_NONE_P2020 (HDR10 / advanced colour on).</param>
/// <param name="DxgiAvailable">A DXGI output with this device name exists and duplication is not known to fail.</param>
public sealed record OutputCaptureCaps(string DeviceName, bool IsHdr, bool DxgiAvailable);

/// <summary>
/// The backend decision rule (V1.md 2.4), pure so it is unit-tested: <c>gdi</c> forces GDI, <c>dxgi</c> forces DXGI
/// wherever it is available, <c>auto</c> uses DXGI for every HDR output (GDI cannot see HDR) and, for SDR outputs,
/// <paramref name="sdrPreference"/>: the backend that measured faster and pixel-identical (docs/MEASUREMENTS.md, "GDI against
/// DXGI Desktop Duplication"). An output DXGI cannot duplicate always falls back to GDI.
/// </summary>
public static class CaptureBackendSelection
{
    /// <summary>The measured default for SDR outputs (see docs/MEASUREMENTS.md).</summary>
    public const CaptureMethod DefaultSdrPreference = CaptureMethod.Gdi;

    public static CaptureMethod Choose(CaptureBackendRequest request, OutputCaptureCaps output, CaptureMethod sdrPreference = DefaultSdrPreference)
    {
        ArgumentNullException.ThrowIfNull(output);
        return request switch
        {
            CaptureBackendRequest.Gdi => CaptureMethod.Gdi,
            CaptureBackendRequest.Dxgi => output.DxgiAvailable ? CaptureMethod.Dxgi : CaptureMethod.Gdi,
            _ when !output.DxgiAvailable => CaptureMethod.Gdi,
            _ when output.IsHdr => CaptureMethod.Dxgi,
            _ => sdrPreference,
        };
    }

    /// <summary><see cref="Choose"/> for every output, keyed by device name.</summary>
    public static IReadOnlyDictionary<string, CaptureMethod> Plan(CaptureBackendRequest request, IEnumerable<OutputCaptureCaps> outputs, CaptureMethod sdrPreference = DefaultSdrPreference)
    {
        ArgumentNullException.ThrowIfNull(outputs);
        var plan = new Dictionary<string, CaptureMethod>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in outputs) plan[o.DeviceName] = Choose(request, o, sdrPreference);
        return plan;
    }

    /// <summary>True when the request could need DXGI on this layout (so its device is worth warming up).</summary>
    public static bool NeedsDxgi(CaptureBackendRequest request, IEnumerable<OutputCaptureCaps> outputs, CaptureMethod sdrPreference = DefaultSdrPreference) =>
        Plan(request, outputs, sdrPreference).Values.Any(m => m == CaptureMethod.Dxgi);

    public static CaptureBackendRequest Parse(string value) => value.ToUpperInvariant() switch
    {
        "AUTO" => CaptureBackendRequest.Auto,
        "GDI" => CaptureBackendRequest.Gdi,
        "DXGI" => CaptureBackendRequest.Dxgi,
        _ => throw new FormatException($"--capture-backend expects gdi|dxgi|auto, got '{value}'"),
    };

    public static string ToFlag(CaptureBackendRequest r) => r switch
    {
        CaptureBackendRequest.Gdi => "gdi",
        CaptureBackendRequest.Dxgi => "dxgi",
        _ => "auto",
    };
}
