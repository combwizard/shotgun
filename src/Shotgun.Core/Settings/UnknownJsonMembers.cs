using System.Text.Json;

namespace Shotgun.Core.Settings;

/// <summary>
/// The members of a settings.json object that this version does not know (<c>[JsonExtensionData]</c>), kept so that
/// a load and a save never drop them (a setting of a newer version, a hand-written note). Settings records compare by
/// value, and <see cref="SettingsService"/> relies on that (an update that changes nothing is no change; the harness
/// compares the reloaded file with the live settings), so this dictionary compares by content too: the same names
/// with <see cref="JsonElement.DeepEquals"/> values. A plain <c>Dictionary</c> would compare by reference and make
/// every two loads of the same file unequal.
/// </summary>
/// <remarks>Treat it as immutable once loaded, like the records that hold it: <c>with</c> copies share it.</remarks>
#pragma warning disable CA1710 // the name says what it holds; "Dictionary" would say how
public sealed class UnknownJsonMembers : Dictionary<string, JsonElement>, IEquatable<UnknownJsonMembers>
#pragma warning restore CA1710
{
    public UnknownJsonMembers()
        : base(StringComparer.Ordinal)
    {
    }

    public bool Equals(UnknownJsonMembers? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || other.Count != Count) return false;
        foreach (var (name, value) in this)
        {
            if (!other.TryGetValue(name, out var theirs) || !JsonElement.DeepEquals(value, theirs)) return false;
        }
        return true;
    }

    public override bool Equals(object? obj) => obj is UnknownJsonMembers other && Equals(other);

    /// <summary>Order-independent and consistent with <see cref="Equals(UnknownJsonMembers)"/>: names only.</summary>
    public override int GetHashCode()
    {
        int h = Count;
        foreach (var name in Keys) h ^= StringComparer.Ordinal.GetHashCode(name);
        return h;
    }

    /// <summary>Null for null or empty, so a record without unknown members always compares equal to a fresh one.</summary>
    public static UnknownJsonMembers? NullIfEmpty(UnknownJsonMembers? members) => members is { Count: > 0 } ? members : null;
}
