namespace Shotgun.Core.Capture;

/// <summary>
/// One Desktop Duplication output, seen only as far as acquiring a frame goes (the DXGI duplicator implements it; tests
/// use a scripted fake). Kept free of DXGI types so the loop below is unit-tested.
/// </summary>
public interface IDuplicationFrames
{
    /// <summary>
    /// AcquireNextFrame with <paramref name="timeoutMs"/>. Returns its HRESULT; on success <paramref name="hasImage"/>
    /// says whether the frame carries a desktop image (LastPresentTime != 0). A successful frame is held until
    /// <see cref="ReleaseEmpty"/> or until the caller has used it.
    /// </summary>
    int Acquire(uint timeoutMs, out bool hasImage);

    /// <summary>Releases a frame that had no image (ReleaseFrame and the resource), so the next one can be acquired.</summary>
    void ReleaseEmpty();
}

/// <summary>How <see cref="DuplicationAcquire.Run"/> ended.</summary>
/// <param name="Hr">S_OK with an image held, DXGI_ERROR_WAIT_TIMEOUT (no image within the budget, or a kept
/// duplication with nothing new), or another failure HRESULT.</param>
/// <param name="EmptyFrames">Frames without an image that were released while waiting.</param>
/// <param name="Timeouts">WAIT_TIMEOUTs inside the budget that were waited through.</param>
/// <param name="Calls">AcquireNextFrame calls.</param>
/// <param name="ElapsedMs">Time spent in the loop.</param>
public readonly record struct AcquireOutcome(int Hr, int EmptyFrames, int Timeouts, int Calls, double ElapsedMs)
{
    public bool GotImage => Hr >= 0;
}

/// <summary>
/// Getting one frame with a desktop image out of a duplication (V1.md 2.4, FRICTION P4-5, P5-9).
/// <para>A new duplication delivers nothing at first: its first frames are empty (no present yet) or AcquireNextFrame
/// reports WAIT_TIMEOUT until DWM presents the output again, about a refresh later. So while the duplication is fresh,
/// an empty frame is released and waited past and a WAIT_TIMEOUT inside the budget means "keep waiting"; only when the
/// budget is spent does the output fall back to GDI. (The first WAIT_TIMEOUT used to end the wait at once, so a fresh
/// duplication could fall back without having waited at all.)</para>
/// <para>The first call does not wait (a frame already there is taken at once); later calls wait at most
/// <see cref="MaxWaitSliceMs"/>. A waiting AcquireNextFrame holds the adapter's shared, multithread-protected device:
/// with the whole budget as the wait, creating the duplications of the other outputs took 100-220 ms behind it.</para>
/// <para>A frame only comes when DWM presents the output, and DWM presents only what changes: on a desktop where nothing
/// moves, a new duplication gets no frame within any budget and the output falls back to GDI (FRICTION P5-9).</para>
/// <para>A kept duplication is asked once without waiting: no new frame means the desktop has not changed since the
/// last capture, and the kept staging copy is the current image.</para>
/// </summary>
public static class DuplicationAcquire
{
    /// <summary>DXGI_ERROR_WAIT_TIMEOUT.</summary>
    public const int WaitTimeout = unchecked((int)0x887A0027);

    /// <summary>The longest single wait inside AcquireNextFrame (ms): under a refresh at 144 Hz, short enough that the
    /// outputs sharing a device are not held up behind it.</summary>
    public const uint MaxWaitSliceMs = 5;

    /// <param name="fresh">The duplication was created for this capture.</param>
    /// <param name="budgetMs">How long a fresh duplication may take to deliver an image.</param>
    /// <param name="elapsedMs">Milliseconds since the loop started (a clock the tests control).</param>
    public static AcquireOutcome Run(IDuplicationFrames frames, bool fresh, uint budgetMs, Func<double> elapsedMs)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentNullException.ThrowIfNull(elapsedMs);
        int empty = 0, timeouts = 0, calls = 0;
        while (true)
        {
            double left = budgetMs - elapsedMs();
            uint wait = fresh && calls > 0 ? (uint)Math.Clamp(Math.Ceiling(left), 0, MaxWaitSliceMs) : 0;
            calls++;
            int hr = frames.Acquire(wait, out bool hasImage);
            if (hr >= 0)
            {
                if (hasImage) return new AcquireOutcome(hr, empty, timeouts, calls, elapsedMs());
                frames.ReleaseEmpty();
                empty++;
                if (!fresh) return new AcquireOutcome(WaitTimeout, empty, timeouts, calls, elapsedMs()); // only the pointer moved
            }
            else if (hr == WaitTimeout)
            {
                if (!fresh) return new AcquireOutcome(hr, empty, timeouts, calls, elapsedMs());
                timeouts++;
            }
            else
            {
                return new AcquireOutcome(hr, empty, timeouts, calls, elapsedMs()); // access lost, or any other failure
            }
            if (elapsedMs() >= budgetMs) return new AcquireOutcome(WaitTimeout, empty, timeouts, calls, elapsedMs());
        }
    }
}
