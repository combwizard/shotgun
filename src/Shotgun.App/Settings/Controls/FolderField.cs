using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Shotgun.App.Output;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Settings.Rendering;
using Shotgun.App.Shell;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Settings.Controls;

/// <summary>
/// The save folder (docs/SETTINGS.md 6): a text box, <b>Browse</b> (the system folder picker, started in a local
/// folder only, never on a share: <see cref="SaveFolderEntry.SafePickerStartAsync"/>) and a button that opens the
/// folder in Explorer. It runs under the row's text across the row, so a long path has room. The box commits on Enter
/// or when it loses focus; empty means the default folder, which the box shows as its placeholder. An entry that is
/// not a usable full path stays in the box with its message under the row, and the setting keeps its last valid value;
/// Esc puts the folder in use back. Nothing here touches the folder: the reachability line under the row is checked on
/// a worker (the row's <see cref="FolderReachability"/>).
/// </summary>
internal sealed class FolderField : IRowEditor<string?>
{
    private readonly IRowBinding<string?> _binding;
    private readonly AppServices _services;
    private readonly Grid _view;

    public FolderField(IRowBinding<string?> binding, AppServices services)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Box = new TextBox
        {
            PlaceholderText = "Default folder: " + services.DefaultSaveFolder,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(Box, binding.Descriptor.Name);
        BrowseButton = new Button { Content = "Browse", Classes = { "text" }, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(BrowseButton, "Choose a folder or a network share");
        OpenButton = new Button { Classes = { "icon", "field" }, Content = Ui.Glyph("", 14, "TextPrimary"), Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(OpenButton, "Open the folder in Explorer");
        Avalonia.Automation.AutomationProperties.SetName(OpenButton, "Open the folder in Explorer");
        _view = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"),
            // Under the row's text, ending where every control column ends (before the reset button's column).
            Margin = new Thickness(0, 10, RowView.ResetColumnWidth, 0),
        };
        _view.Children.Add(Box);
        Grid.SetColumn(BrowseButton, 1);
        _view.Children.Add(BrowseButton);
        Grid.SetColumn(OpenButton, 2);
        _view.Children.Add(OpenButton);

        Show(binding.Value);
        // Tunnel: before the text box's own key handling.
        Box.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Pending = CommitTextAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && Box.Text != Text(_binding.Value))
            {
                Show(_binding.Value);
                _binding.ShowEntryMessage(null);
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Box.LostFocus += (_, _) => Pending = CommitTextAsync();
        BrowseButton.Click += async (_, _) => await BrowseAsync();
        OpenButton.Click += (_, _) => _services.OpenSaveFolder();
    }

    public TextBox Box { get; }

    public Button BrowseButton { get; }

    public Button OpenButton { get; }

    public Control View => _view;

    public Control FocusTarget => Box;

    public bool BelowText => true;

    /// <summary>Completes when the last commit (Enter, focus loss, a picked folder) has finished (harness).</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public void Show(string? value)
    {
        var text = Text(value);
        if (Box.Text == text) return;
        Box.Text = text;
        ToolTip.SetTip(Box, value);
    }

    /// <summary>The harness's entry point: types <paramref name="value"/> and presses Enter.</summary>
    public void Drive(string? value)
    {
        Box.Text = Text(value);
        Pending = CommitTextAsync();
    }

    /// <summary>What Browse does with the picked folder (also the harness's entry point: the dialog needs a person).</summary>
    public Task ApplyPickedAsync(string path)
    {
        Box.Text = path;
        return Pending = CommitTextAsync();
    }

    /// <summary>Takes the box's text: parsed here (no disk access); an error stays visible and changes nothing.</summary>
    public async Task CommitTextAsync()
    {
        var entry = SaveFolderEntry.Parse(Box.Text);
        if (!entry.IsValid)
        {
            _binding.ShowEntryMessage(new Validation(Severity.Error, entry.Error!));
            return;
        }
        if (entry.Folder == _binding.Value)
        {
            _binding.ShowEntryMessage(null);
            Show(_binding.Value); // "D:\Shots\" typed: the box shows "D:\Shots"
            return;
        }
        var r = await _binding.CommitAsync(entry.Folder);
        if (r.Applied) Show(entry.Folder);
    }

    private async Task BrowseAsync()
    {
        var top = TopLevel.GetTopLevel(_view);
        if (top == null) return;
        try
        {
            var startPath = await SaveFolderEntry.SafePickerStartAsync(_services.SaveFolder);
            var storage = top.StorageProvider;
            IStorageFolder? start = startPath != null
                ? await storage.TryGetFolderFromPathAsync(startPath)
                : await storage.TryGetWellKnownFolderAsync(WellKnownFolder.Pictures);
            var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Choose the folder screenshots are saved to",
                AllowMultiple = false,
                SuggestedStartLocation = start,
            });
            if (picked.Count == 0) return;
            var path = picked[0].TryGetLocalPath();
            if (path == null)
            {
                _binding.ShowEntryMessage(new Validation(Severity.Error, "That location has no folder path Shotgun can save to."));
                return;
            }
            await ApplyPickedAsync(path);
        }
        catch (Exception ex)
        {
            Log.Warn("settings: folder picker failed", ex);
            _binding.ShowEntryMessage(new Validation(Severity.Error, "The folder picker could not be opened: " + ex.Message));
        }
    }

    private static string Text(string? value) => value ?? "";
}
