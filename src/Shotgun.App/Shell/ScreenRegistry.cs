namespace Shotgun.App.Shell;

/// <summary>
/// The main window's screens (docs/SETTINGS.md 2.3, 7), registered in <c>AppHost.Compose</c> as factories only:
/// nothing is built before the window opens. Rejects duplicate ids and counts factory calls, which the idle
/// measurement requires to be 0.
/// </summary>
internal sealed class ScreenRegistry
{
    private readonly List<ScreenRegistration> _registrations = [];
    private int _factoryCalls;

    /// <summary>How often a screen factory has run in this process.</summary>
    public int FactoryCalls => Volatile.Read(ref _factoryCalls);

    /// <summary>Rail order: the top group by <see cref="ScreenRegistration.Order"/>, then the bottom group.</summary>
    public IReadOnlyList<ScreenRegistration> Registrations =>
        [.. _registrations.Where(r => !r.AtBottom).OrderBy(r => r.Order), .. _registrations.Where(r => r.AtBottom).OrderBy(r => r.Order)];

    public void Add(ScreenRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentException.ThrowIfNullOrWhiteSpace(registration.Id);
        if (registration.Id.Contains('#', StringComparison.Ordinal)) throw new ArgumentException($"screen id '{registration.Id}' contains '#', which separates a deep link's screen from its key");
        if (_registrations.Any(r => string.Equals(r.Id, registration.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"a screen with the id '{registration.Id}' is already registered");
        _registrations.Add(registration);
    }

    /// <summary>Runs one factory (counted). The screen's id must be the registered one.</summary>
    public IScreen Create(ScreenRegistration registration)
    {
        ArgumentNullException.ThrowIfNull(registration);
        Interlocked.Increment(ref _factoryCalls);
        var screen = registration.Create();
        if (!string.Equals(screen.Id, registration.Id, StringComparison.Ordinal))
        {
            screen.Dispose();
            throw new InvalidOperationException($"the factory registered as '{registration.Id}' made the screen '{screen.Id}'");
        }
        return screen;
    }
}
