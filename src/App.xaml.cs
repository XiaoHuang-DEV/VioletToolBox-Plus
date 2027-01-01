using System.IO;
using System.Threading;
using System.Windows;
using VioletToolBox.Bridge;
using VioletToolBox.Core.Host;
using System.Text;

namespace WpfApp1
{
    /// <summary>
    /// Interaction logic for App.xaml
    /// </summary>
    public partial class App : System.Windows.Application
    {
        // Held for the lifetime of the process: owning the named mutex is what keeps a
        // second instance from starting, so the field is never read on purpose.
        private static Mutex? _singleInstanceMutex;
        protected override void OnStartup(StartupEventArgs e)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

            // Global unhandled-exception guard: log first, then tell the user what happened.
            DispatcherUnhandledException += (s, args) =>
            {
                LogCrash("UI thread", args.Exception);
                var fatal = args.Exception is OutOfMemoryException
                    or StackOverflowException
                    or AccessViolationException;
                try
                {
                    System.Windows.MessageBox.Show(
                        $"程序发生未处理异常：\n{BridgeErrorText.Sanitize(args.Exception.Message)}\n\n详细信息已记录至 crash.log",
                        "VioletToolBox",
                        MessageBoxButton.OK,
                        fatal ? MessageBoxImage.Error : MessageBoxImage.Warning);
                }
                catch { }
                args.Handled = !fatal;
                if (fatal) Shutdown(1);
            };
            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                LogCrash("AppDomain(致命)", args.ExceptionObject as System.Exception ?? new InvalidOperationException("未知致命异常"));
            };
            TaskScheduler.UnobservedTaskException += (s, args) =>
            {
                LogCrash("未处理任务", args.Exception);
                args.SetObserved();
            };

            // ── MCP stdio mode: VioletToolBox.exe --mcp-stdio ──
            // No window is shown; the MCP server runs over stdio and exposes bridge-layer features as MCP tools.
            // Without this argument the normal GUI startup path runs (App.xaml has no StartupUri; the main window is created manually here).
            var mcpStdio = e.Args != null && Array.Exists(e.Args, a => a.Equals("--mcp-stdio", StringComparison.OrdinalIgnoreCase));

            base.OnStartup(e);

            // Keep both GUI and MCP stdio modes single-writer: the device gate is process-local.
            _singleInstanceMutex = new Mutex(true, @"Local\VioletToolBox.SingleInstance", out var createdNew);
            if (!createdNew)
            {
                if (mcpStdio)
                    Console.Error.WriteLine("VioletToolBox is already running; refusing to start a second device writer");
                else
                    System.Windows.MessageBox.Show("VioletToolBox 已在运行，请切换至已打开的窗口",
                        "VioletToolBox", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }

            if (mcpStdio)
            {
                // MCP has no consent UI. Refuse to expose device-writing tools until
                // the user has accepted the current disclaimer in the GUI once.
                if (!ConsentStore.IsAccepted())
                {
                    Console.Error.WriteLine(
                        "VioletToolBox: 尚未同意免责声明，已拒绝启动 MCP stdio；请先启动图形界面并选择“同意并继续”");
                    Shutdown(2);
                    return;
                }

                WebUIWindow? window = null;
                try
                {
                    window = new WebUIWindow();
                    WpfApp1.MCP.McpHost.RunStdioAsync(window.Bridge).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    LogCrash("MCP", ex);
                }
                finally
                {
                    // The window never shows in stdio mode, so its Closing event does not
                    // fire; run the same runtime cleanup explicitly before exiting.
                    window?.Bridge.ShutdownRuntime();
                }
                Shutdown();
            }
            else
            {
                // The shell can write device partitions, so the disclaimer must be accepted
                // before any window is created. OnExplicitShutdown keeps the process alive
                // between the consent dialog closing and the main window opening.
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
                // Warm WebView2 while the user reads the consent gate so the shell
                // does not wait for browser process startup after accepting.
                WebUIWindow.StartEnvironmentPrewarm();
                if (new DisclaimerWindow().ShowDialog() != true)
                {
                    Shutdown();
                    return;
                }

                // Persist a versioned record for the headless MCP gate. GUI consent
                // remains mandatory on every launch; only the record is reused.
                ConsentStore.TryAccept();

                // Normal GUI startup: create and show the main window manually.
                var window = new WebUIWindow();
                MainWindow = window;
                window.Show();
                ShutdownMode = System.Windows.ShutdownMode.OnLastWindowClose;
            }
        }

        /// <summary>Write the exception to %LocalAppData%\VioletToolBox\crash.log for troubleshooting.</summary>
        private static void LogCrash(string source, System.Exception ex)
        {
            try
            {
                if (ex == null) return;
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VioletToolBox");
                Directory.CreateDirectory(dir);
                var line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}: {3}\r\n{4}\r\n---\r\n",
                    DateTime.Now, source, ex.GetType().FullName, ex.Message, ex.StackTrace ?? "");
                File.AppendAllText(Path.Combine(dir, "crash.log"), line, Encoding.UTF8);
            }
            catch
            {
                // A log write failure must not affect program operation
            }
        }
    }

}
