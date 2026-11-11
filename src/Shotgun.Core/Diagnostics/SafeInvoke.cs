namespace Shotgun.Core.Diagnostics;

/// <summary>
/// Raises an event one subscriber at a time, so that a subscriber that throws cannot stop the ones after it (the theme
/// reactor, the value sources, the page views) or turn a change that already happened into a failure for the code that
/// raised it. A failure is logged and counted; the event goes on.
/// </summary>
public static class SafeInvoke
{
    /// <summary>Calls every handler of <paramref name="handlers"/>; returns how many threw.</summary>
    /// <param name="what">The event, for the log ("settings: Changed").</param>
    public static int Each(Action? handlers, string what)
    {
        if (handlers == null) return 0;
        int failed = 0;
        foreach (var d in handlers.GetInvocationList())
        {
            try
            {
                ((Action)d)();
            }
            catch (Exception ex)
            {
                failed++;
                Log.Error($"{what}: a subscriber threw; the other subscribers still run", ex);
            }
        }
        return failed;
    }

    /// <inheritdoc cref="Each(Action?, string)"/>
    public static int Each<T>(Action<T>? handlers, T argument, string what)
    {
        if (handlers == null) return 0;
        int failed = 0;
        foreach (var d in handlers.GetInvocationList())
        {
            try
            {
                ((Action<T>)d)(argument);
            }
            catch (Exception ex)
            {
                failed++;
                Log.Error($"{what}: a subscriber threw; the other subscribers still run", ex);
            }
        }
        return failed;
    }
}
