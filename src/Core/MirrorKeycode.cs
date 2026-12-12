namespace VioletToolBox.Core;

/// <summary>
/// Whitelist for scrcpy virtual navigation keys. Only the three Android keycodes
/// exposed by the mirror control bar may be sent through the dedicated bridge;
/// every other keycode (including raw injection macros) is rejected before adb
/// is invoked.
/// </summary>
public static class MirrorKeycode
{
    public const int Home = 3;
    public const int Back = 4;
    public const int Recents = 187;

    private static readonly HashSet<int> Allowed = new() { Home, Back, Recents };

    public static bool IsAllowed(int keycode) => Allowed.Contains(keycode);

    public static string Label(int keycode) => keycode switch
    {
        Home => "主页键",
        Back => "返回键",
        Recents => "多任务键",
        _ => $"按键 {keycode}"
    };
}
