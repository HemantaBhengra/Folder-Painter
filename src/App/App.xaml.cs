using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Windows;

namespace FolderPainter.App;

/// <summary>One window per user. Later launches (such as the right-click item) hand their folders to it.</summary>
public partial class App : Application
{
    private static readonly string Id = "FolderPainter-" + WindowsIdentity.GetCurrent().User!.Value + "-" + System.Diagnostics.Process.GetCurrentProcess().SessionId;
    private Mutex? _single;

    [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int pid);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) =>
        {
            x.Handled = true;
            if (MainWindow is MainWindow w) w.ShowStatus("Something went wrong. " + x.Exception.Message, isError: true);
            else { MessageBox.Show(x.Exception.Message, "Folder Painter", MessageBoxButton.OK, MessageBoxImage.Error); Shutdown(1); }
        };

        _single = new Mutex(true, @"Local\" + Id, out var first);
        if (!first && SendToRunningApp(e.Args)) { Shutdown(); return; }

        var window = new MainWindow();
        MainWindow = window;
        if (first) _ = Listen(window);
        window.Show();
        window.AddFolders(e.Args);
    }

    private static bool SendToRunningApp(string[] args)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Id, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(8000);
            AllowSetForegroundWindow(-1);
            using var w = new StreamWriter(pipe);
            foreach (var a in args) w.WriteLine(a);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }

    private static async Task Listen(MainWindow window)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(Id, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var r = new StreamReader(pipe);
                var text = await r.ReadToEndAsync();
                window.AddFolders(text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries));
                window.BringToFront();
            }
            catch (IOException) { await Task.Delay(100); }
        }
    }
}
