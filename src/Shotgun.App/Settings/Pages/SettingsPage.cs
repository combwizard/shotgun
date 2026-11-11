using Avalonia.Controls;
using Shotgun.App.Shell;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Pages;

/// <summary>
/// A settings page (docs/SETTINGS.md 4.2): plain data, declared once per feature next to the feature
/// (<c>Editor/EditorSettingsPage.cs</c>, <c>Shell/GeneralSettingsPage.cs</c>), built by a static <c>Build</c> that the
/// composition root registers as a factory. The generic renderer turns it into the header, the cards, the rows and
/// the "On this page" list; nothing is built until the window opens and the page is first visited.
/// </summary>
/// <param name="Id">The screen id: deep links and state.json.</param>
/// <param name="Glyph">A Segoe Fluent Icons code point, for the rail.</param>
internal sealed record SettingsPage(string Id, string Title, string Subtitle, string Intro, string Glyph, IReadOnlyList<SettingsSection> Sections)
{
    /// <summary>Every descriptor on the page, in order.</summary>
    public IEnumerable<SettingDescriptor> Descriptors => Sections.SelectMany(s => s.Rows).OfType<SettingRow>().Select(r => r.Descriptor);
}

/// <summary>A card of a settings page: one "On this page" entry.</summary>
/// <param name="Id">Stable within the page: deep links (<c>general#startup</c>) and attention keys.</param>
/// <param name="Heading">Shown in upper case on the card and as the "On this page" entry.</param>
/// <param name="Validate">Checks across the section's rows (two shortcuts on the same key); shown under the card.</param>
internal sealed record SettingsSection(string Id, string Heading, string? Caption, IReadOnlyList<PageRow> Rows,
    Func<Shotgun.Core.Settings.AppSettings, IReadOnlyList<Validation>>? Validate = null);

/// <summary>A row of a card. Every row has the same two-column style (docs/SETTINGS.md 5.3).</summary>
/// <param name="Id">The setting key for a setting row; a stable id for an information row.</param>
internal abstract record PageRow(string Id);

/// <summary>How a choice setting is drawn: cards with a title and a description, or a row of segments.</summary>
internal enum ChoiceLayout
{
    /// <summary>A grid of cards under the row's text (choices with descriptions).</summary>
    Cards,

    /// <summary>A segmented control in the row's control column (short labels, no descriptions).</summary>
    Segments,
}

/// <summary>
/// A row for one setting (docs/SETTINGS.md 4.2). The editor comes from the descriptor's hint: Toggle, Choice, Number
/// and Text have generic editors; Custom needs <see cref="CustomEditor"/> (a bespoke control from
/// <c>Settings/Controls/</c>), which returns the control as an <see cref="IRowEditor"/> (its view and what takes the
/// focus after a deep link or an undo; an <see cref="IRowEditor{T}"/> can also be driven by the harness). The value is read and written through the descriptor's lens over the settings service,
/// unless the row supplies its own source (<see cref="WithSource{T}"/>: launch at sign-in reads the Run key).
/// </summary>
internal sealed record SettingRow(SettingDescriptor Descriptor,
    Func<RowContext, IRowEditor>? CustomEditor = null,
    Func<RowContext, IStatusProvider>? Status = null) : PageRow(Descriptor.Key.Path)
{
    /// <summary>A <c>Func&lt;RowContext, IValueSource&lt;T&gt;&gt;</c> for the descriptor's T, or null for the default
    /// source. Set it through <see cref="WithSource{T}"/>, which checks the type.</summary>
    public Delegate? SourceFactory { get; init; }

    /// <summary>For a Choice setting; null: cards when any choice has a description, segments otherwise.</summary>
    public ChoiceLayout? Layout { get; init; }

    /// <summary>A row whose value lives outside settings.json (the Run key, later a secret store).</summary>
    public static SettingRow WithSource<T>(SettingDescriptor<T> descriptor, Func<RowContext, IValueSource<T>> source) =>
        new(descriptor) { SourceFactory = source };

    public ChoiceLayout EffectiveLayout<T>(SettingDescriptor<T> descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return Layout ?? (descriptor.Choices?.Any(c => !string.IsNullOrEmpty(c.Description)) == true ? ChoiceLayout.Cards : ChoiceLayout.Segments);
    }
}

/// <summary>
/// A row that is not a setting but sits among them in the same style (About: the version and Open logs folder; later
/// the spool's status with Retry now). Its control is built by <see cref="Create"/> when the page's view is built.
/// </summary>
internal sealed record InfoRow(string Id, string Name, string Description, Func<ScreenContext, Control> Create) : PageRow(Id);

/// <summary>A row's live message and attention, from a service that owns the state (the folder's reachability).</summary>
internal interface IStatusProvider : IDisposable
{
    Validation? Message { get; }

    Attention Attention { get; }

    event Action? Changed;
}
