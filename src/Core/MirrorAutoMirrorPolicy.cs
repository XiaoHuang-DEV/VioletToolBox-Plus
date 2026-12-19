namespace VioletToolBox.Core;

/// <summary>
/// Launch decision for the periodic mirror watchdog. Full auto-mirror (upstream
/// AutoMirrorCheckBox) waits for a connected ADB device while scrcpy is idle;
/// auto-reconnect keeps restarting the tracked process with its stored arguments
/// after exit. Auto-mirror takes precedence when both switches are enabled so the
/// reconnect watchdog does not relaunch before a device is available.
/// </summary>
public static class MirrorAutoMirrorPolicy
{
    public const string None = "none";
    public const string AutoMirror = "auto-mirror";
    public const string AutoReconnect = "auto-reconnect";

    public static string Decide(
        bool autoMirrorEnabled,
        bool autoReconnectEnabled,
        bool trackedProcessRunning,
        bool anyScrcpyRunning,
        bool deviceConnected)
    {
        if (autoMirrorEnabled)
        {
            if (trackedProcessRunning || anyScrcpyRunning || !deviceConnected)
                return None;
            return AutoMirror;
        }

        if (autoReconnectEnabled)
        {
            if (trackedProcessRunning)
                return None;
            return AutoReconnect;
        }

        return None;
    }
}