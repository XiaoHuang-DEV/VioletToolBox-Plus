using VioletToolBox.Core.Host;

namespace VioletToolBox.Desktop;

/// <summary>
/// Bridge host used by the headless MCP stdio mode. There is no window or web
/// view: window-state calls and file dialogs are no-ops, and messages are
/// discarded because no page is attached.
/// </summary>
internal sealed class HeadlessWebHost : IWebUIHost
{
    public string WebRoot => Path.Combine(AppContext.BaseDirectory, "WebUIDist");

    public void PostJson(string json) { }

    public bool TryInvokeOnUiThread(Action action)
    {
        action();
        return true;
    }

    public void Minimize() { }

    public void ToggleMaximize() { }

    public void CloseWindow() { }

    public string? PickOpenFile(string title, string filter) => null;

    public string[]? PickOpenFiles(string title, string filter) => null;

    public string? PickFolder(string title) => null;

    public string? PickSaveFile(string title, string filter, string fileName) => null;
}
