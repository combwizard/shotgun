namespace Shotgun.Core.Settings.Schema;

/// <summary>
/// The default <see cref="IValueSource{T}"/>: a lens over <see cref="SettingsService"/>. Commits go through
/// <see cref="SettingsService.UpdateAsync"/>, so through the gates. <see cref="Changed"/> is raised (on the writer's
/// thread) only when this setting's value changed. It subscribes to the service only while something listens, so a
/// source that is no longer listened to holds nothing and needs no disposal.
/// </summary>
public sealed class SettingValueSource<T> : IValueSource<T>
{
    private readonly SettingsService _service;
    private readonly Lens<T> _lens;
    private Action? _changed;

    public SettingValueSource(SettingsService service, SettingKey key, Lens<T> lens)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(lens);
        _service = service;
        Key = key;
        _lens = lens;
    }

    public SettingKey Key { get; }

    public T Current => _lens.Get(_service.Current);

    public event Action? Changed
    {
        add
        {
            bool first = _changed == null;
            _changed += value;
            if (first && _changed != null) _service.Changed += OnServiceChanged;
        }
        remove
        {
            _changed -= value;
            if (_changed == null) _service.Changed -= OnServiceChanged;
        }
    }

    public ValueTask<CommitResult> CommitAsync(T value, ChangeOrigin origin) =>
        _service.UpdateAsync(s => _lens.Set(s, value), $"{Key} ({origin})", origin);

    private void OnServiceChanged(SettingsChange change)
    {
        if (!EqualityComparer<T>.Default.Equals(_lens.Get(change.Before), _lens.Get(change.After))) Diagnostics.SafeInvoke.Each(_changed, $"settings: {Key} Changed");
    }
}

public static class SettingDescriptorExtensions
{
    /// <summary>The default value source of a descriptor: its lens over <paramref name="service"/>.</summary>
    public static SettingValueSource<T> SourceIn<T>(this SettingDescriptor<T> descriptor, SettingsService service)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return new SettingValueSource<T>(service, descriptor.Key, descriptor.Lens);
    }
}
