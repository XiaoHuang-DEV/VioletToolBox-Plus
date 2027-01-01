using System;

namespace VioletToolBox.Core.Host;

/// <summary>
/// Surface a desktop shell has to provide to <c>WebUIBridge</c>. The WPF window and the
/// Avalonia window both implement it, so the bridge never references a window toolkit,
/// a web view control or a platform dialog API.
/// </summary>
public interface IWebUIHost
{
    /// <summary>Absolute path of the folder that serves the built frontend.</summary>
    string WebRoot { get; }

    /// <summary>Pushes one JSON payload to the page. Ignored while no page is attached.</summary>
    void PostJson(string json);

    /// <summary>Runs the action on the shell thread. Returns false when the shell is gone.</summary>
    bool TryInvokeOnUiThread(Action action);

    /// <summary>Minimizes the main window.</summary>
    void Minimize();

    /// <summary>Toggles the main window between maximized and restored.</summary>
    void ToggleMaximize();

    /// <summary>Closes the main window and lets the shell end the session.</summary>
    void CloseWindow();

    /// <summary>Shows a file picker. Returns null when the user cancels.</summary>
    string? PickOpenFile(string title, string filter);

    /// <summary>Shows a multi-select file picker. Returns null when the user cancels.</summary>
    string[]? PickOpenFiles(string title, string filter);

    /// <summary>Shows a folder picker. Returns null when the user cancels.</summary>
    string? PickFolder(string title);

    /// <summary>Shows a save dialog. Returns null when the user cancels.</summary>
    string? PickSaveFile(string title, string filter, string fileName);
}