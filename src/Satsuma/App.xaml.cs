using System.Windows;
using Satsuma.Core;
using Satsuma.Native;
using Satsuma.Overlay;
using Satsuma.UI;
using Satsuma.Wheel;

namespace Satsuma;

public static class Program
{
    /// <summary>Set by the command-line test modes (lets outputs land next to temp inputs).</summary>
    public static bool IsTestMode;
}

public partial class App : Application
{
    const string SignalName = @"Local\Satsuma.ShowSettings";
    static readonly string[] ShelfVerbs = { "--shelf", "--note", "--todo" };
    Mutex? _mutex;
    TrayIcon? _tray;
    HotKeys? _hotkeys;
    EventWaitHandle? _signal;

    public static HotKeys? Shortcuts => (Current as App)?._hotkeys;

    /// <summary>Turns the global shortcuts off while one is being recorded in Settings (otherwise pressing it would fire it).</summary>
    public static void SuspendShortcuts(bool suspend)
    {
        if (Current is not App app || app._hotkeys == null) return;
        if (suspend) app._hotkeys.Apply(Array.Empty<(string?, Action)>());
        else app.ApplyShortcuts();
    }

    void ApplyShortcuts()
    {
        var s = Settings.Current;
        _hotkeys?.Apply(new (string?, Action)[]
        {
            (s.SnipHotkey, Snipper.SnipToShelf),
            (s.TextSnipHotkey, Snipper.SnipText),
            (s.ShelfHotkey, FloatShelf.Toggle),
        });
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, ex) => Log.Error("Unhandled", ex.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, ex) => { Log.Error("UI exception", ex.Exception); ex.Handled = true; };
        TaskScheduler.UnobservedTaskException += (_, ex) => { Log.Error("Task exception", ex.Exception); ex.SetObserved(); };
        Settings.Load();

        if (Cli.Handles(e.Args))
        {
            int code = await Cli.RunAsync(e.Args);
            Shutdown(code);
            return;
        }

        // `Satsuma.exe --shelf <files>` (also --note, --todo): hand the request to the running instance through the
        // inbox folder. If Satsuma isn't running, this process becomes it and picks the request up on start.
        bool shelfRequest = e.Args.Length > 0 && ShelfVerbs.Contains(e.Args[0]);
        if (shelfRequest)
        {
            try { ShelfStore.WriteInboxRequest(e.Args); }
            catch (Exception ex) { Log.Error("Shelf request failed", ex); Shutdown(1); return; }
        }

        _mutex = new Mutex(true, @"Local\Satsuma.Instance", out bool created);
        if (!created)
        {
            // Already running: ask that instance to show its settings, then leave.
            if (!shelfRequest) try { EventWaitHandle.OpenExisting(SignalName).Set(); } catch { }
            Shutdown();
            return;
        }
        _signal = new EventWaitHandle(false, EventResetMode.AutoReset, SignalName);
        new Thread(() => { while (_signal.WaitOne()) Dispatcher.BeginInvoke(SettingsWindow.ShowSingle); }) { IsBackground = true, Name = "Satsuma signal" }.Start();

        OverlayThread.Instance.Start(WheelController.Create);
        InputMonitor.Instance.Start();
        _tray = new TrayIcon();
        _hotkeys = new HotKeys();
        ApplyShortcuts();
        Settings.Changed += () => Dispatcher.BeginInvoke(ApplyShortcuts);
        ShelfStore.Arrived += (project, tab) => { ShelfStore.SetActive(project); FloatShelf.ShowPassive(tab); };
        ShelfStore.Start(Dispatcher);

        if (!Settings.Current.FirstRunDone && !e.Args.Contains("--background") && !shelfRequest) WelcomeWindow.ShowSingle();
        Log.Info($"Satsuma {typeof(App).Assembly.GetName().Version} started");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        InputMonitor.Instance.Stop();
        _hotkeys?.Dispose();
        ShelfStore.SaveNow();
        _tray?.Dispose();
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
