using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace VioletToolBox.Desktop;

/// <summary>
/// Wraps the Avalonia <see cref="IStorageProvider"/> pickers so the bridge gets
/// plain local paths back, matching the contract of the WPF host dialogs.
/// </summary>
/// <remarks>
/// The bridge calls these methods from a background thread. The provider picker
/// is started on the UI thread through <see cref="Dispatcher.Invoke"/>; the
/// returned picker task is awaited on the caller thread, so the UI dispatcher
/// stays free while the dialog is open.
/// </remarks>
internal static class FilePickers
{
    public static IReadOnlyList<string>? OpenFile(IStorageProvider provider, Dispatcher dispatcher, string title, string filter, bool allowMultiple)
    {
        try
        {
            var files = InvokeOnUiThread(dispatcher, () => provider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title,
                AllowMultiple = allowMultiple,
                FileTypeFilter = ParseFilter(filter),
            })).GetAwaiter().GetResult();

            var paths = new List<string>(files.Count);
            foreach (var file in files)
                paths.Add(file.Path.LocalPath);
            return paths;
        }
        catch
        {
            return null;
        }
    }

    public static string? OpenFolder(IStorageProvider provider, Dispatcher dispatcher, string title)
    {
        try
        {
            var folders = InvokeOnUiThread(dispatcher, () => provider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title }))
                .GetAwaiter().GetResult();
            return folders.Count > 0 ? folders[0].Path.LocalPath : null;
        }
        catch
        {
            return null;
        }
    }

    public static string? SaveFile(IStorageProvider provider, Dispatcher dispatcher, string title, string filter, string fileName)
    {
        try
        {
            var file = InvokeOnUiThread(dispatcher, () => provider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title,
                SuggestedFileName = fileName,
                FileTypeChoices = ParseFilter(filter),
            })).GetAwaiter().GetResult();
            return file?.Path.LocalPath;
        }
        catch
        {
            return null;
        }
    }

    private static Task<T> InvokeOnUiThread<T>(Dispatcher dispatcher, Func<Task<T>> func)
    {
        return dispatcher.Invoke(func);
    }

    private static FilePickerFileType[] ParseFilter(string filter)
    {
        // WPF filter form: "Name (*.ext;*.ext)|*.ext;*.ext" or "所有文件 (*.*)|*.*".
        var segments = filter.Split('|', StringSplitOptions.RemoveEmptyEntries);
        var patternSegment = segments.Length >= 2 ? segments[^1] : segments[^0];
        var patterns = patternSegment
            .Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => t.Length > 0)
            .ToList();
        if (patterns.Count == 0) patterns.Add("*.*");
        return new[] { new FilePickerFileType("All files") { Patterns = patterns } };
    }
}
