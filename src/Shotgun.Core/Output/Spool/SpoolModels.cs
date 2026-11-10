using System.Text.Json;
using System.Text.Json.Serialization;

namespace Shotgun.Core.Output.Spool;

/// <summary>Timing of the spool (V1.md 1.5). The harness may shorten the backoff in-process; users cannot.</summary>
public sealed record SpoolOptions
{
    /// <summary>How long one move may take before the image is reported as "saved locally, will retry".</summary>
    public TimeSpan MoveTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Delay before the n-th retry (after the n-th failure); the last entry repeats: 30 s, 2 min, 10 min, 10 min...</summary>
    public IReadOnlyList<TimeSpan> Backoff { get; init; } = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)];

    public TimeSpan DelayAfterFailure(int failures)
    {
        if (failures <= 0 || Backoff.Count == 0) return TimeSpan.Zero;
        return Backoff[Math.Min(failures, Backoff.Count) - 1];
    }
}

/// <summary>
/// The sidecar written next to every spooled image (<c>&lt;id&gt;.json</c> beside <c>&lt;id&gt;.png</c>): where the image is
/// going and how the attempts went. Plain data, System.Text.Json source generation, no polymorphism.
/// </summary>
public sealed record SpoolSidecar
{
    public const int CurrentVersion = 1;

    public int Version { get; set; } = CurrentVersion;

    /// <summary>Folder the image is moved to (local or UNC).</summary>
    public string TargetFolder { get; set; } = "";

    /// <summary>Sanitized base name; collisions at the target get <c>-1</c>, <c>-2</c>...</summary>
    public string BaseName { get; set; } = "";

    public string Extension { get; set; } = ".png";

    public DateTimeOffset CreatedUtc { get; set; }

    /// <summary>Attempts started (incremented and persisted before each attempt, so recovery knows a move may have happened).</summary>
    public int Attempts { get; set; }

    public int Failures { get; set; }

    public DateTimeOffset? NextAttemptUtc { get; set; }

    public string? LastError { get; set; }

    /// <summary>The target was not known (the sidecar was missing or corrupt) and the save folder at recovery time was used.</summary>
    public bool Recovered { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(SpoolSidecar))]
public sealed partial class SpoolJsonContext : JsonSerializerContext
{
    /// <summary>Relaxed escaping: target paths stay readable (UNC backslashes, non-ASCII folder names).</summary>
    public static SpoolJsonContext File => s_file ??= new(new JsonSerializerOptions(Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    private static SpoolJsonContext? s_file;
}

public enum SpoolItemState
{
    /// <summary>In the spool, waiting for its first (or a "retry now" / startup) attempt.</summary>
    Queued,

    /// <summary>A move attempt is running.</summary>
    Moving,

    /// <summary>An attempt exceeded the timeout and is still running in the background (a hung network call). The
    /// item is not retried until it ends; it may still succeed.</summary>
    MovingTimedOut,

    /// <summary>The last attempt failed; the next one is scheduled with backoff.</summary>
    WaitingRetry,
}

/// <summary>A pending item as the UI sees it.</summary>
public sealed record SpoolItemInfo(
    string Id,
    string ImagePath,
    string TargetFolder,
    string FileName,
    SpoolItemState State,
    int Attempts,
    int Failures,
    DateTimeOffset? NextAttemptUtc,
    string? LastError,
    DateTimeOffset CreatedUtc,
    bool Recovered);

public enum SpoolOutcome
{
    /// <summary>Moved into the target folder; spool file and sidecar deleted.</summary>
    Delivered,

    /// <summary>Still in the spool; it will be retried.</summary>
    Pending,

    /// <summary>The spooled image disappeared (deleted outside Shotgun): the item and its sidecar were dropped and it
    /// will never be delivered. A failure, not "will retry".</summary>
    Lost,
}

/// <summary>Result of one attempt for one item.</summary>
/// <param name="FinalPath">Path at the target (Delivered only).</param>
/// <param name="Late">Delivered by an attempt that had already been reported as timed out.</param>
public sealed record SpoolAttemptResult(string ItemId, SpoolOutcome Outcome, string SpoolPath, string TargetFolder, string? FinalPath, string? Error, bool Late);

/// <summary>Accepted into the spool (the image is safe on local disk).</summary>
/// <param name="FirstAttempt">Completes when the first move attempt has a result, at most about one timeout later.</param>
public sealed record SpoolTicket(SpoolItemInfo Item, Task<SpoolAttemptResult> FirstAttempt);

public enum SpoolEventKind
{
    Spooled,
    Delivered,
    AttemptFailed,
    TimedOut,
    Recovered,
    Removed,

    /// <summary>An item was dropped because its spool image no longer exists (<see cref="SpoolOutcome.Lost"/>).</summary>
    Dropped,
}

/// <param name="IsRetry">For <see cref="SpoolEventKind.Delivered"/>: not the item's first attempt (a scheduled, startup or
/// "retry now" attempt, or a late finish after a timeout).</param>
public sealed record SpoolEvent(SpoolEventKind Kind, SpoolItemInfo? Item, string? FinalPath, string? Error, bool IsRetry, int PendingCount);
