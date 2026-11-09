using Shotgun.Core.Geometry;
using Windows.Win32;

namespace Shotgun.Platform.Windows;

/// <summary>
/// The real mouse cursor, in physical pixels. Moving it is a user feature (arrow-key nudge in the overlay,
/// V1.md 1.3) and is refused outright in automated processes: tests never inject synthetic global input,
/// so the harness drives a virtual cursor inside the overlay session instead.
/// </summary>
public static class NativeCursor
{
    private static volatile bool s_automated;

    /// <summary>Set once at startup for every harness mode (--selftest*, --measure children). Cannot be cleared.</summary>
    public static void DisableMovementForAutomation() => s_automated = true;

    public static bool MovementDisabled => s_automated;

    public static PxPoint GetPosition()
    {
        PInvoke.GetCursorPos(out var p);
        return new PxPoint(p.X, p.Y);
    }

    /// <summary>Moves the cursor in response to the user's own key press. Throws in automated processes.</summary>
    public static void MoveTo(PxPoint p)
    {
        if (s_automated) throw new InvalidOperationException("cursor movement is disabled in automated runs (no synthetic input)");
        PInvoke.SetCursorPos(p.X, p.Y);
    }
}
