using System.Text.Json;
using System.Text.Json.Nodes;

namespace Shotgun.Core.Settings.Migration;

/// <summary>
/// Version 1 to 2: the bool <c>capture.openEditorAfterCapture</c> became <c>capture.annotate</c>
/// (true: <c>"Window"</c>, false: <c>"Off"</c>). Version 2 never writes the old key, so a file that has both is
/// hand-edited: an <c>annotate</c> other than the default (<c>"Window"</c>) then wins. The old key is removed either
/// way. Moved here unchanged from <c>AppSettings.Normalize</c>.
/// </summary>
public sealed class V1ToV2 : ISettingsMigration
{
    private const string LegacyKey = "openEditorAfterCapture";

    public int FromVersion => 1;

    public void Apply(JsonObject root, ICollection<string> issues)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(issues);
        if (root["capture"] is not JsonObject capture || !capture.TryGetPropertyValue(LegacyKey, out var legacyNode)) return;
        capture.Remove(LegacyKey);
        if (legacyNode is null) return; // "openEditorAfterCapture": null meant "not set"
        var kind = legacyNode.GetValueKind();
        if (kind is not (JsonValueKind.True or JsonValueKind.False))
        {
            issues.Add($"ignored openEditorAfterCapture: {kind}, not true or false");
            return;
        }
        bool legacy = kind == JsonValueKind.True;
        if (!AnnotateIsDefault(capture)) return;
        var migrated = legacy ? AnnotateMode.Window : AnnotateMode.Off;
        capture["annotate"] = migrated.ToString();
        issues.Add($"migrated openEditorAfterCapture {(legacy ? "true" : "false")} to annotate {migrated}");
    }

    /// <summary>Missing, <c>"Window"</c> in any case, or 0: what the typed model reads as <see cref="AnnotateMode.Window"/>.</summary>
    private static bool AnnotateIsDefault(JsonObject capture)
    {
        if (!capture.TryGetPropertyValue("annotate", out var node) || node is null) return true;
        if (node is not JsonValue value) return false;
        if (value.TryGetValue(out string? word)) return string.Equals(word, nameof(AnnotateMode.Window), StringComparison.OrdinalIgnoreCase);
        return value.TryGetValue(out int number) && number == (int)AnnotateMode.Window;
    }
}
