using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Shotgun.App.Settings;
using Shotgun.App.Settings.Controls;
using Shotgun.App.Settings.Pages;
using Shotgun.App.Shell;
using Shotgun.Core.Diagnostics;
using Shotgun.Core.Output;
using Shotgun.Core.Output.Spool;
using Shotgun.Core.Settings;
using Shotgun.Core.Settings.Schema;

namespace Shotgun.App.Output;

/// <summary>
/// The Output page (docs/SETTINGS.md 4.3): the clipboard, and the folder with its file name, how long a move may take
/// and the images waiting on this PC. Its descriptors are declared once here. The folder, file name and give-up rows
/// are disabled while Save to a folder is off.
/// </summary>
internal static class OutputSettingsPage
{
    public const string Id = "output";

    /// <summary>The spool row's id; the hub's <c>output#spool</c> key puts its dot on the Folder entry.</summary>
    public const string SpoolRowId = "spool";

    private static bool Saving(AppSettings s) => s.Output.SaveToFolder;

    public static readonly SettingDescriptor<bool> CopyToClipboard = new(
        new("output.copyToClipboard"), "Copy to the clipboard",
        "Every capture goes to the clipboard as PNG and as a bitmap, so it pastes into any app.",
        EditorHint.Toggle,
        new(s => s.Output.CopyToClipboard, (s, v) => s with { Output = s.Output with { CopyToClipboard = v } }),
        true)
    {
        Keywords = ["clipboard", "copy", "paste"],
    };

    public static readonly SettingDescriptor<bool> SaveToFolder = new(
        new("output.saveToFolder"), "Save to a folder",
        "Every capture is also saved as a PNG file. It is written on this PC first and moved in the background, so a slow or offline share never holds you up.",
        EditorHint.Toggle,
        new(s => s.Output.SaveToFolder, (s, v) => s with { Output = s.Output with { SaveToFolder = v } }),
        true)
    {
        Keywords = ["save", "file", "disk", "png"],
    };

    public static readonly SettingDescriptor<string?> SaveFolder = new(
        new("output.saveFolder"), "Folder",
        "Where the files go. Leave it empty for the default folder. A network share works too.",
        EditorHint.Custom,
        new(s => s.Output.SaveFolder, (s, v) => s with { Output = s.Output with { SaveFolder = v } }),
        null)
    {
        EnabledWhen = Saving,
        Validate = v => SaveFolderEntry.Problem(v) is { } p ? new Validation(Severity.Error, p) : null,
        Format = v => v ?? "the default folder",
        Keywords = ["folder", "directory", "path", "share", "network", "nas"],
    };

    public static readonly SettingDescriptor<string> FileNamePattern = new(
        new("output.fileNamePattern"), "File name",
        "How each file is named. The words in braces are filled in when the image is saved; click one below to add it.",
        EditorHint.Custom,
        new(s => s.Output.FileNamePattern, (s, v) => s with { Output = s.Output with { FileNamePattern = v } }),
        OutputSettings.DefaultFileNamePattern)
    {
        EnabledWhen = Saving,
        Validate = v => Core.Output.FileNamePattern.Validate(v) is { IsValid: false } r ? new Validation(Severity.Error, r.Error + ". The last valid pattern stays in use.") : null,
        Keywords = ["name", "pattern", "date", "counter", "template"],
    };

    public static readonly SettingDescriptor<int> FolderTimeoutSeconds = new(
        new("output.folderTimeoutSeconds"), "Give up after",
        "How long a move to the folder may take. After that the image is kept on this PC and moved when the folder answers again.",
        EditorHint.Number,
        new(s => s.Output.FolderTimeoutSeconds, (s, v) => s with { Output = s.Output with { FolderTimeoutSeconds = v } }),
        10)
    {
        EnabledWhen = Saving,
        Range = new(OutputSettings.MinTimeoutSeconds, OutputSettings.MaxTimeoutSeconds, 1, "s"),
        Keywords = ["timeout", "slow", "network", "wait"],
    };

    public static IReadOnlyList<SettingDescriptor> Descriptors { get; } = [CopyToClipboard, SaveToFolder, SaveFolder, FileNamePattern, FolderTimeoutSeconds];

    public static SettingsPage Build() => new(Id, "Output", "Clipboard and folder",
        "Where a capture goes when you are done with it. Every change applies at once; Undo takes it back while this window is open.",
        "", // Save
        [
            new SettingsSection("clipboard", "Clipboard", null, [new SettingRow(CopyToClipboard)]),
            new SettingsSection("folder", "Folder", "Saved on this PC first, then moved",
            [
                new SettingRow(SaveToFolder),
                new SettingRow(SaveFolder,
                    CustomEditor: ctx => new FolderField(ctx.Binding<string?>(), ctx.Services),
                    Status: ctx => new FolderReachability(ctx.Binding<string?>(), ctx.Services)),
                new SettingRow(FileNamePattern, CustomEditor: ctx => new PatternField(ctx.Binding<string>(), ctx.Services.PreviewFileName)),
                new SettingRow(FolderTimeoutSeconds),
                new InfoRow(SpoolRowId, "Waiting on this PC",
                    "When the folder cannot be reached, images wait here and are moved as soon as it is back.",
                    ctx => new SpoolStatusRow(ctx.Services)),
            ], Validate: s => !s.Output.CopyToClipboard && !s.Output.SaveToFolder
                ? [new Validation(Severity.Warning, "With both the clipboard and the folder off, a capture is not kept anywhere.")]
                : []),
        ]);
}

/// <summary>
/// The folder row's reachability line (docs/SETTINGS.md 6): the folder in use is checked off the UI thread, bounded
/// (it may be a share), when the row is built and after every change; the line goes under the row. An unreachable folder
/// is a warning there and on the Folder entry of "On this page" (the host also pushes <c>output#folder</c> to the hub).
/// </summary>
internal sealed class FolderReachability : IStatusProvider
{
    private readonly IRowBinding<string?> _binding;
    private readonly AppServices _services;
    private int _ticket;
    private bool _disposed;

    public FolderReachability(IRowBinding<string?> binding, AppServices services)
    {
        _binding = binding ?? throw new ArgumentNullException(nameof(binding));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _binding.ValueChanged += OnValueChanged;
        Checked = CheckAsync();
    }

    /// <summary>The last check's result (harness).</summary>
    public FolderStatus Status { get; private set; } = FolderStatus.Checking;

    /// <summary>Completes when the last check has finished (harness).</summary>
    public Task Checked { get; private set; }

    public Validation? Message { get; private set; }

    public Attention Attention => Status == FolderStatus.Unreachable ? Shell.Attention.Warning("The save folder cannot be reached right now") : Shell.Attention.None;

    public event Action? Changed;

    public void Dispose()
    {
        _disposed = true;
        _binding.ValueChanged -= OnValueChanged;
    }

    /// <summary>Checks again (after a change; the harness).</summary>
    public Task RecheckAsync() => Checked = CheckAsync();

    /// <summary>The line for a state of the folder in use: what happens to the images.</summary>
    public static Validation Describe(FolderStatus status, string folder, bool isDefault)
    {
        string prefix = isDefault ? "Default folder. " : "";
        return status switch
        {
            FolderStatus.Checking => new Validation(Severity.Info, prefix + "Checking the folder..."),
            FolderStatus.Reachable when SaveFolderEntry.IsNetworkPath(folder) => new Validation(Severity.Info, prefix + "Network folder, reachable. Images are saved on this PC first and then moved there."),
            FolderStatus.Reachable => new Validation(Severity.Info, prefix + "Images are saved here."),
            FolderStatus.WillBeCreated => new Validation(Severity.Info, prefix + "The folder does not exist yet; it is created at the first save."),
            FolderStatus.Unreachable => new Validation(Severity.Warning, prefix + "Not reachable right now. Images wait on this PC and are moved when it is back."),
            _ => new Validation(Severity.Error, "This is not a usable folder path."),
        };
    }

    private void OnValueChanged() => Checked = CheckAsync();

    private async Task CheckAsync()
    {
        int ticket = ++_ticket;
        bool isDefault = _binding.Value == null;
        var folder = _services.SaveFolder;
        Status = FolderStatus.Checking;
        Message = Describe(FolderStatus.Checking, folder, isDefault);
        Changed?.Invoke();
        FolderStatus status;
        try
        {
            status = await _services.CheckFolderAsync(folder); // on a worker, bounded
        }
        catch (Exception ex)
        {
            Log.Warn("settings: the folder check failed", ex);
            status = FolderStatus.Unreachable;
        }
        if (ticket != _ticket || _disposed) return;
        Status = status;
        Message = Describe(status, folder, isDefault);
        Changed?.Invoke();
    }
}

/// <summary>
/// The spool's state on the Output page (docs/SETTINGS.md 4.3): <b>Open spool folder</b> and <b>Retry now</b>, enabled
/// while images wait, and a warning under the row with how many, when the next try is and the last error. Listens to
/// the spool while the row exists (the window is open).
/// </summary>
internal sealed class SpoolStatusRow : StackPanel, IStatusProvider
{
    private readonly AppServices _services;
    private bool _retrying;
    private int _pending;

    public SpoolStatusRow(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Center;
        OpenButton = new Button { Content = "Open spool folder", Classes = { "text" } };
        ToolTip.SetTip(OpenButton, "The folder on this PC where images wait until the save folder can be reached");
        OpenButton.Click += (_, _) => _services.OpenSpoolFolder();
        RetryButton = new Button { Content = "Retry now", Classes = { "text", "accent" }, MinWidth = 96 };
        ToolTip.SetTip(RetryButton, "Try to move every waiting image now");
        RetryButton.Click += (_, _) => _ = RetryNowAsync();
        Children.Add(OpenButton);
        Children.Add(RetryButton);
        _services.SpoolChanged += OnSpoolChanged;
        Refresh();
    }

    public Button OpenButton { get; }

    public Button RetryButton { get; }

    /// <summary>Images waiting now.</summary>
    public int PendingCount => _pending;

    public Validation? Message { get; private set; }

    public Attention Attention => _pending > 0 ? Shell.Attention.Warning(Message?.Message ?? "Images are waiting") : Shell.Attention.None;

    public event Action? Changed;

    /// <summary>Retry now: every waiting image is tried at once (also the harness's entry point).</summary>
    public async Task<IReadOnlyList<SpoolAttemptResult>> RetryNowAsync()
    {
        _retrying = true;
        Refresh();
        try
        {
            return await _services.RetryNowAsync();
        }
        finally
        {
            _retrying = false;
            Refresh();
        }
    }

    public void Dispose() => _services.SpoolChanged -= OnSpoolChanged;

    private void OnSpoolChanged(SpoolEvent e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSpoolChanged(e));
            return;
        }
        Refresh();
    }

    private void Refresh()
    {
        var items = _services.PendingItems;
        _pending = items.Count;
        RetryButton.IsEnabled = _pending > 0 && !_retrying;
        RetryButton.Content = _retrying ? "Retrying..." : "Retry now";
        OpenButton.IsEnabled = _pending > 0;
        Message = _pending == 0 ? null : new Validation(Severity.Warning, Describe(items));
        Changed?.Invoke();
    }

    /// <summary>"1 image is waiting to be saved to D:\Shots. Next try at 14:03:22. Last error: ..."</summary>
    public static string Describe(IReadOnlyList<SpoolItemInfo> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        int n = items.Count;
        var targets = items.Select(i => i.TargetFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string head = (n == 1 ? "1 image is waiting" : $"{n} images are waiting") + (targets.Count == 1 ? $" to be moved to {targets[0]}." : $" to be moved to {targets.Count} folders.");
        var next = items.Where(i => i.NextAttemptUtc != null).Select(i => i.NextAttemptUtc!.Value).DefaultIfEmpty().Min();
        string when = items.Any(i => i.State is SpoolItemState.Moving or SpoolItemState.MovingTimedOut) ? "Trying now."
            : next != default ? "Next try at " + next.ToLocalTime().ToString("T", CultureInfo.CurrentCulture) + "."
            : "Trying soon.";
        var error = items.Select(i => i.LastError).LastOrDefault(e => e != null);
        return error != null ? $"{head} {when} Last error: {error.TrimEnd('.')}." : $"{head} {when}";
    }
}
