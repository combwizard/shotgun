namespace Shotgun.App.Settings.Rendering;

/// <summary>
/// Which "On this page" entry is highlighted for a scroll position (docs/SETTINGS.md 2.4), pure so that it is
/// unit-tested: the last section whose top is at or above the scroll offset plus <see cref="Lead"/>; at the end of a
/// page that scrolls, the last entry wins (a short last section can never reach the top).
/// </summary>
internal static class AnchorSelection
{
    /// <summary>How far below the top of the viewport a section's top may be and still count as the current one.</summary>
    public const double Lead = 90;

    /// <summary>Where a revealed card's top is placed below the top of the viewport.</summary>
    public const double RevealGap = 20;

    /// <param name="sectionTops">Each section's top in the scrolled content, in order.</param>
    /// <returns>The index of the highlighted section, or -1 when there are none.</returns>
    public static int Select(IReadOnlyList<double> sectionTops, double offset, double viewport, double extent)
    {
        ArgumentNullException.ThrowIfNull(sectionTops);
        if (sectionTops.Count == 0) return -1;
        double maxOffset = extent - viewport;
        if (maxOffset > 0.5 && offset >= maxOffset - 0.5) return sectionTops.Count - 1;
        int index = 0;
        for (int i = 0; i < sectionTops.Count; i++)
        {
            if (sectionTops[i] <= offset + Lead) index = i;
        }
        return index;
    }

    /// <summary>The scroll offset that puts a card's top <see cref="RevealGap"/> below the top of the viewport, within
    /// the scroll range.</summary>
    public static double RevealOffset(double cardTop, double viewport, double extent) =>
        Math.Clamp(cardTop - RevealGap, 0, Math.Max(0, extent - viewport));
}
