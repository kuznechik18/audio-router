using Microsoft.Win32;

namespace AudioRouter;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        bool preview = args.Contains("--preview");
        bool background = args.Contains("--background");
        string? isolated = GetOption(args, "--data");
        string? exitName = GetOption(args, "--exit-signal");
        var storage = new Storage(isolated is null ? null : Path.GetFullPath(isolated));
        string suffix = isolated is null ? "" : "." + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(storage.Folder.ToUpperInvariant())));
        using var singleInstance = new Mutex(true, @"Local\AudioRouter.2a793fb7" + suffix, out bool firstInstance);
        if (!firstInstance) return 2;
        try
        {
            using var tray = new TrayApplication(storage, preview, background);
            using var signal = exitName is null ? null : EventWaitHandle.OpenExisting(exitName);
            var wait = signal is null ? null : ThreadPool.RegisterWaitForSingleObject(signal,
                (_, _) => tray.RequestExit(), null, Timeout.Infinite, true);
            try { Application.Run(tray); }
            finally { wait?.Unregister(null); }
            return 0;
        }
        catch (Exception ex)
        {
            storage.Log("Запуск Audio Router", ex);
            return 1;
        }
        finally { singleInstance.ReleaseMutex(); }
    }

    private static string? GetOption(string[] args, string name)
    {
        int position = Array.IndexOf(args, name);
        return position >= 0 && position + 1 < args.Length ? args[position + 1] : null;
    }
}

internal sealed class TrayApplication : ApplicationContext
{
    private readonly Dispatcher dispatch = new();
    private readonly Storage storage;
    private readonly AudioEngine engine;
    private readonly NotifyIcon tray;
    private readonly Icon icon;
    private readonly ContextMenuStrip menu;
    private Popup? popup;
    private SettingsWindow? settings;
    private Preferences preferences;
    private int updateQueued;
    private bool disposed;

    internal TrayApplication(Storage storage, bool preview, bool background)
    {
        this.storage = storage;
        preferences = storage.Load();
        _ = dispatch.Handle;
        engine = new AudioEngine(storage);
        engine.Changed += OnAudioChanged;
        engine.Message += OnMessage;

        icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? (Icon)SystemIcons.Application.Clone();
        menu = new ContextMenuStrip { Renderer = new DarkMenu(), ShowImageMargin = false };
        menu.Items.Add("Настройки", null, (_, _) => ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => ExitThread());
        tray = new NotifyIcon { Text = "Audio Router", Icon = icon, ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) TogglePopup(); };
        SystemEvents.PowerModeChanged += OnPower;
        if (preview)
            dispatch.BeginInvoke(() => ShowPopup(Cursor.Position, true));
        else if (!background && !preferences.Configured)
            dispatch.BeginInvoke(ShowSettings);
    }

    private void OnAudioChanged()
    {
        if (Interlocked.Exchange(ref updateQueued, 1) != 0) return;
        Queue(() =>
        {
            Interlocked.Exchange(ref updateQueued, 0);
            var view = engine.Current;
            if (popup?.Visible == true) popup.UpdateAudio(view, preferences);
            settings?.UpdateDevices(view.Devices);
        });
    }

    private void Queue(Action action)
    {
        try { if (!disposed) dispatch.BeginInvoke(action); }
        catch (InvalidOperationException) { }
    }

    internal void RequestExit() => Queue(ExitThread);

    private void OnMessage(string message) => Queue(() =>
        tray.ShowBalloonTip(4500, "Audio Router", message, ToolTipIcon.Info));

    private void OnPower(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) engine.Refresh(reconnect: true);
    }

    private void TogglePopup()
    {
        if (settings?.Visible == true) { settings.Activate(); return; }
        if (popup?.Visible == true) { popup.Hide(); return; }
        ShowPopup(Cursor.Position);
    }

    private void ShowPopup(Point location, bool hold = false)
    {
        popup ??= new Popup(engine, ShowSettings, ToggleVolume);
        popup.Present(location, engine.Current, preferences, hold);
        engine.Refresh();
    }

    private void ShowSettings()
    {
        if (settings is { IsDisposed: false }) { settings.Activate(); return; }
        popup?.Hide();
        settings = new SettingsWindow(preferences, engine.Current.Devices, Commit, ExitThread) { Icon = icon };
        settings.FormClosed += (_, _) => settings = null;
        Point anchor = Cursor.Position;
        Screen screen = Screen.FromPoint(anchor);
        // Place before Handle creation so a secondary monitor's scale is used.
        settings.Location = new Point(screen.WorkingArea.X + 32, screen.WorkingArea.Y + 32);
        settings.Load += (_, _) =>
        {
            if (settings is null) return;
            var bounds = screen.WorkingArea;
            settings.Location = new Point(bounds.Left + Math.Max(0, (bounds.Width - settings.Width) / 2),
                bounds.Top + Math.Max(0, (bounds.Height - settings.Height) / 2));
        };
        settings.Show();
        settings.Activate();
        engine.Refresh();
    }

    private void ToggleVolume() => Commit(preferences with { ShowVolume = !preferences.ShowVolume }, null);

    private bool Commit(Preferences next, bool? startup)
    {
        try
        {
            storage.Save(next);
            if (startup is bool requested)
            {
                try { Startup.Set(requested); }
                catch
                {
                    storage.Save(preferences);
                    throw;
                }
            }
            preferences = next;
            popup?.UpdateAudio(engine.Current, preferences);
            return true;
        }
        catch (Exception ex)
        {
            storage.Log("Сохранение настроек", ex);
            MessageBox.Show(settings as IWin32Window ?? popup, "Не удалось сохранить настройки Audio Router.",
                "Audio Router", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            SystemEvents.PowerModeChanged -= OnPower;
            engine.Changed -= OnAudioChanged;
            engine.Message -= OnMessage;
            tray.Visible = false;
            tray.Dispose();
            settings?.Dispose();
            popup?.Dispose();
            menu.Dispose();
            icon.Dispose();
            engine.Dispose();
            dispatch.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class Dispatcher : Control;
}
