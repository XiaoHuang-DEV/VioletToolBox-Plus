using System;
using System.Text;
using Avalonia;
using VioletToolBox.Bridge;
using VioletToolBox.Core.Host;
using WpfApp1.MCP;

namespace VioletToolBox.Desktop;

/// <summary>
/// Application entry point for the Avalonia shell. Keeps the same command-line
/// semantics as the WPF host: <c>--page=&lt;route&gt;</c> picks the initial SPA
/// route, <c>--mcp-stdio</c> starts the headless MCP server over stdio.
/// </summary>
internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\VioletToolBox.SingleInstance";

    [STAThread]
    public static void Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

        var mcpStdio = Array.Exists(args, a => a.Equals("--mcp-stdio", StringComparison.OrdinalIgnoreCase));
        App.StartPage = ParsePage(args);

        using var mutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            if (mcpStdio)
            {
                Console.Error.WriteLine(
                    "VioletToolBox is already running; refusing to start a second device writer");
            }
            return;
        }

        if (mcpStdio)
        {
            RunMcpStdio();
            return;
        }

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    private static string? ParsePage(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg.StartsWith("--page=", StringComparison.OrdinalIgnoreCase))
                return arg["--page=".Length..].Trim();
        }
        return null;
    }

    private static void RunMcpStdio()
    {
        // The headless gate mirrors the WPF host: device-writing tools stay locked
        // until the user has accepted the disclaimer once in the GUI.
        if (!ConsentStore.IsAccepted())
        {
            Console.Error.WriteLine(
                "VioletToolBox: 尚未同意免责声明，已拒绝启动 MCP stdio；请先启动图形界面并选择“同意并继续”");
            Environment.ExitCode = 2;
            return;
        }

        WebUIBridge? bridge = null;
        try
        {
            bridge = new WebUIBridge(new HeadlessWebHost());
            McpHost.RunStdioAsync(bridge).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            CrashLog.Write("MCP", ex);
        }
        finally
        {
            bridge?.ShutdownRuntime();
        }
    }
}
