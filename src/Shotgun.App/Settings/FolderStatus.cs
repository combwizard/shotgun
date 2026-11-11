namespace Shotgun.App.Settings;

/// <summary>Result of a reachability check of the save folder (always run on a worker, bounded: it may be a share).</summary>
internal enum FolderStatus
{
    Checking,
    Reachable,
    WillBeCreated,
    Unreachable,
    Invalid,
}
