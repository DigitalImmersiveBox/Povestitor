using System.IO.Pipes;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Povestitor.Services;

namespace Povestitor;

public partial class App : Application
{
    private const string InstanceName = "Povestitor.AudiobookPlayer";
    private Mutex? _mutex;
    private MainWindow? _window;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // "--data <folder>" keeps the library somewhere else (used for testing).
        var dataArg = Array.IndexOf(e.Args, "--data");
        var isolated = dataArg >= 0 && dataArg + 1 < e.Args.Length;
        if (isolated) LibraryStore.DataDir = Path.GetFullPath(e.Args[dataArg + 1]);
        var args = isolated ? e.Args.Where((_, i) => i != dataArg && i != dataArg + 1).ToArray() : e.Args;

        // One window only: a second start hands its files to the running app and exits.
        if (!isolated)
        {
            _mutex = new Mutex(true, InstanceName + ".Mutex", out var first);
            if (!first)
            {
                SendToRunningInstance(args);
                Shutdown();
                return;
            }
            _ = ListenForOtherInstancesAsync();
        }

        DispatcherUnhandledException += OnUnhandledException;

        _window = new MainWindow(args);
        MainWindow = _window;
        _window.Show();
    }

    private static void SendToRunningInstance(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", InstanceName + ".Pipe", PipeDirection.Out);
            pipe.Connect(1500);
            var payload = Encoding.UTF8.GetBytes(string.Join("\n", args.Select(a => File.Exists(a) || Directory.Exists(a) ? Path.GetFullPath(a) : a)));
            pipe.Write(payload, 0, payload.Length);
        }
        catch
        {
            // The other instance is busy or closing; nothing more to do.
        }
    }

    private async Task ListenForOtherInstancesAsync()
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(InstanceName + ".Pipe", PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe, Encoding.UTF8);
                var text = await reader.ReadToEndAsync();
                var args = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                await Dispatcher.InvokeAsync(async () =>
                {
                    if (_window == null) return;
                    _window.BringToFront();
                    await _window.HandleArgumentsAsync(args);
                });
            }
            catch
            {
                await Task.Delay(500);
            }
        }
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(LibraryStore.DataDir);
            File.AppendAllText(Path.Combine(LibraryStore.DataDir, "error.log"), $"{DateTime.Now:u}\n{e.Exception}\n\n");
        }
        catch { }

        MessageBox.Show("Something went wrong:\n\n" + e.Exception.Message +
                        "\n\nYour library is safe. Details were written to Data\\error.log.",
            "Povestitor", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
