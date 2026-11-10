using Avalonia.Input;
using Shotgun.Core.Editor;
using Shotgun.Core.Settings;

namespace Shotgun.App.Editor;

/// <summary>What the shared editor key map needs from the host it runs in (the editor window, or the overlay).</summary>
internal interface IEditorKeyHost
{
    EditorController? Controller { get; }

    /// <summary>The inline "Discard your edits?" question is showing.</summary>
    bool IsPromptShown { get; }

    /// <summary>Esc while the question shows: discard and close.</summary>
    void DiscardFromPrompt();

    /// <summary>Any other key while the question shows: keep editing.</summary>
    void HidePrompt();

    /// <summary>Done (Enter), Copy (Ctrl+C), Save (Ctrl+S); started fire-and-forget.</summary>
    void Command(EditorCommand command);

    /// <summary>Esc with nothing in progress: close, or ask first when there are edits.</summary>
    void RequestClose();

    /// <summary>Host-only keys tried before the shared ones (the window's zoom keys); false when not handled.</summary>
    bool HandleHostKey(Key key, KeyModifiers modifiers);

    /// <summary>Tool, style or undo state changed: update the toolbar.</summary>
    void RefreshToolbar();
}

/// <summary>
/// The editor's keyboard, one implementation for both hosts (V1.md 1.4 and 1.4.1): undo / redo, Copy / Save / Done,
/// the controller's editing keys (text, nudges, Delete, Esc mid-drag), tool letters, Shift+1..8 and [ ] for colours,
/// 1 / 2 / 3 for stroke sizes, Enter for Done and Esc to close. Real key presses and the harness both come here.
/// </summary>
internal static class EditorKeyMap
{
    public static bool Handle(IEditorKeyHost host, Key key, KeyModifiers modifiers)
    {
        ArgumentNullException.ThrowIfNull(host);
        var c = host.Controller;
        if (c == null) return false;
        bool ctrl = modifiers.HasFlag(KeyModifiers.Control), shift = modifiers.HasFlag(KeyModifiers.Shift), alt = modifiers.HasFlag(KeyModifiers.Alt);

        if (host.IsPromptShown)
        {
            if (key == Key.Escape && !ctrl && !alt)
            {
                host.DiscardFromPrompt();
                return true;
            }
            if (IsModifierKey(key)) return false; // Shift on its own is not "another key": it does not answer the question
            host.HidePrompt();
        }

        if (host.HandleHostKey(key, modifiers)) return true;

        if (ctrl && !alt)
        {
            switch (key)
            {
                case Key.Z:
                    if (shift) c.Redo();
                    else c.Undo();
                    host.RefreshToolbar();
                    return true;
                case Key.Y:
                    c.Redo();
                    host.RefreshToolbar();
                    return true;
                case Key.C:
                    host.Command(EditorCommand.Copy);
                    return true;
                case Key.S:
                    host.Command(EditorCommand.Save);
                    return true;
            }
        }

        EditorKey? ek = key switch
        {
            Key.Enter => EditorKey.Enter,
            Key.Escape => EditorKey.Escape,
            Key.Back => EditorKey.Backspace,
            Key.Delete => EditorKey.Delete,
            Key.Left => EditorKey.Left,
            Key.Right => EditorKey.Right,
            Key.Up => EditorKey.Up,
            Key.Down => EditorKey.Down,
            Key.Home => EditorKey.Home,
            Key.End => EditorKey.End,
            _ => null,
        };
        var tm = (shift ? ToolModifiers.Shift : 0) | (ctrl ? ToolModifiers.Control : 0) | (alt ? ToolModifiers.Alt : 0);
        if (ek is { } k && c.KeyDown(k, tm))
        {
            host.RefreshToolbar();
            return true;
        }
        if (c.TextEdit != null) return false; // characters arrive as text input

        switch (key)
        {
            case Key.Enter when !ctrl && !alt:
                host.Command(EditorCommand.Done);
                return true;
            case Key.Escape:
                host.RequestClose();
                return true;
        }
        if (ctrl || alt) return false;
        if (key is >= Key.A and <= Key.Z && c.Tools.ByShortcut((char)('A' + (key - Key.A))) is { } tool)
        {
            c.SelectTool(tool);
            host.RefreshToolbar();
            return true;
        }
        // Colour from the keyboard: Shift+1..8 picks a swatch, [ and ] step through them (shown in the swatch tooltips).
        int digit = key is >= Key.D1 and <= Key.D9 ? key - Key.D1 + 1 : key is >= Key.NumPad1 and <= Key.NumPad9 ? key - Key.NumPad1 + 1 : 0;
        if (shift && digit is >= 1 && digit <= EditorPalette.Keys.Count)
        {
            c.SetColor(EditorPalette.Keys[digit - 1]);
            host.RefreshToolbar();
            return true;
        }
        if (key is Key.OemOpenBrackets or Key.OemCloseBrackets)
        {
            int i = Math.Max(0, EditorPalette.Keys.ToList().IndexOf(c.ColorKey));
            int n = EditorPalette.Keys.Count;
            c.SetColor(EditorPalette.Keys[(i + (key == Key.OemCloseBrackets ? 1 : n - 1)) % n]);
            host.RefreshToolbar();
            return true;
        }
        if (shift) return false;
        StrokeSize? stroke = key switch
        {
            Key.D1 or Key.NumPad1 => StrokeSize.Small,
            Key.D2 or Key.NumPad2 => StrokeSize.Medium,
            Key.D3 or Key.NumPad3 => StrokeSize.Large,
            _ => null,
        };
        if (stroke is { } st)
        {
            c.SetStroke(st);
            host.RefreshToolbar();
            return true;
        }
        return false;
    }

    public static bool IsModifierKey(Key key) => key is Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin;
}
