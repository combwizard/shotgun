using Shotgun.App.Output;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;

namespace Shotgun.App.Editor;

/// <summary>
/// Where the editor's commands deliver with the current settings: the one rule both editors, the toolbar's tooltips and
/// the editor window's note follow (V1.md 1.4). Done goes to every enabled destination. Copy and Save go to their own
/// destination whether it is on or not, and to the other one too when Copy also saves / Save also copies is on.
/// </summary>
internal sealed record EditorOutputs(bool Copy, bool Save, bool CopyAlsoSaves = false, bool SaveAlsoCopies = false)
{
    public static EditorOutputs From(OutputSettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return new(s.CopyToClipboard, s.SaveToFolder, s.CopyAlsoSaves, s.SaveAlsoCopies);
    }

    /// <summary>The destinations Copy or Save delivers to, its own first.</summary>
    public string[] IdsFor(EditorCommand command) => command switch
    {
        EditorCommand.Copy => CopyAlsoSaves ? [OutputIds.Clipboard, OutputIds.Folder] : [OutputIds.Clipboard],
        EditorCommand.Save => SaveAlsoCopies ? [OutputIds.Folder, OutputIds.Clipboard] : [OutputIds.Folder],
        _ => throw new ArgumentOutOfRangeException(nameof(command), command, "only Copy and Save name their destinations"),
    };

    /// <summary>What a command that delivers (Done, Copy, Save) selects.</summary>
    public OutputSelection SelectionFor(EditorCommand command) =>
        command == EditorCommand.Done ? OutputSelection.AllEnabled : OutputSelection.Only(IdsFor(command));

    /// <summary>
    /// The editor window's note after Copy or Save: a sentence per destination, the clipboard first (it finishes first).
    /// A folder result that is still being moved (<see cref="OutputResult.Completion"/>) reads "Saving...".
    /// </summary>
    public static string Note(OutputReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var parts = new List<string>(2);
        if (report.For(OutputIds.Clipboard) is { } clip) parts.Add(clip.Success ? "Copied to clipboard" : "Copy failed");
        if (report.For(OutputIds.Folder) is { } folder)
        {
            parts.Add(folder.Completion is { IsCompleted: false } ? "Saving..."
                : folder.Success ? "Saved " + Path.GetFileName(folder.Location)
                : folder.IsDeferred ? "Saved locally, will retry"
                : "Save failed");
        }
        return string.Join(". ", parts);
    }
}
