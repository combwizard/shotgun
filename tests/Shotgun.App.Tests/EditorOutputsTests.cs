using Shotgun.App.Editor;
using Shotgun.App.Output;
using Shotgun.Core.Output;
using Shotgun.Core.Settings;

namespace Shotgun.App.Tests;

/// <summary>Where Copy, Save and Done deliver, and the editor window's note (V1.md 1.4).</summary>
public sealed class EditorOutputsTests
{
    private static string Selected(OutputSettings s, bool copy) =>
        EditorOutputs.From(s).SelectionFor(copy ? EditorCommand.Copy : EditorCommand.Save).ToString();

    [Theory]
    [InlineData(false, false, "clipboard", "folder")]
    [InlineData(true, false, "clipboard+folder", "folder")]
    [InlineData(false, true, "clipboard", "clipboard+folder")]
    [InlineData(true, true, "clipboard+folder", "clipboard+folder")]
    public void Copy_and_save_deliver_to_their_own_destination_and_the_other_when_asked(bool copyAlsoSaves, bool saveAlsoCopies, string copy, string save)
    {
        // Whether Done's own switches are on makes no difference to Copy and Save.
        foreach (bool done in new[] { true, false })
        {
            var s = new OutputSettings { CopyToClipboard = done, SaveToFolder = done, CopyAlsoSaves = copyAlsoSaves, SaveAlsoCopies = saveAlsoCopies };
            Assert.Equal(copy, Selected(s, copy: true));
            Assert.Equal(save, Selected(s, copy: false));
            Assert.Same(OutputSelection.AllEnabled, EditorOutputs.From(s).SelectionFor(EditorCommand.Done));
        }
    }

    [Fact]
    public void The_note_has_a_sentence_per_destination()
    {
        var copied = OutputResult.Ok(OutputIds.Clipboard);
        var saved = OutputResult.Ok(OutputIds.Folder, @"D:\Shots\a.png");
        var deferred = OutputResult.Failed(OutputIds.Folder, "offline") with { IsDeferred = true };
        Assert.Equal("Copied to clipboard", Note(copied));
        Assert.Equal("Copy failed", Note(OutputResult.Failed(OutputIds.Clipboard, "busy")));
        Assert.Equal("Saved a.png", Note(saved));
        Assert.Equal("Saved locally, will retry", Note(deferred));
        Assert.Equal("Save failed", Note(OutputResult.Failed(OutputIds.Folder, "disk full")));
        Assert.Equal("Copied to clipboard. Saved a.png", Note(copied, saved));
        Assert.Equal("Copied to clipboard. Saved locally, will retry", Note(copied, deferred));
        Assert.Equal("Copy failed. Saved a.png", Note(OutputResult.Failed(OutputIds.Clipboard, "busy"), saved));
    }

    [Fact]
    public void The_note_says_saving_while_the_move_is_running()
    {
        var move = new TaskCompletionSource<OutputResult>();
        var accepted = OutputResult.Ok(OutputIds.Folder, @"C:\spool\a.png") with { Completion = move.Task };
        Assert.Equal("Copied to clipboard. Saving...", Note(OutputResult.Ok(OutputIds.Clipboard), accepted));
    }

    private static string Note(params OutputResult[] results) => EditorOutputs.Note(new OutputReport(results));
}
