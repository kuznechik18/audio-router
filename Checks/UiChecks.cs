using AudioRouter;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

internal static class UiChecks
{
    internal static int Run(string imagePath)
    {
        int result = 1;
        var thread = new Thread(() =>
        {
            try { result = Test(imagePath); }
            catch (Exception ex) { Console.WriteLine("FAIL " + ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    private static int Test(string imagePath)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        int passed = 0;
        int failed = 0;
        void Check(string title, bool value)
        {
            Console.WriteLine((value ? "PASS " : "FAIL ") + title);
            if (value) passed++; else failed++;
        }

        string path = Path.Combine(Path.GetTempPath(), "AudioRouter-ui-" + Guid.NewGuid().ToString("N"));
        var store = new Storage(path);
        string? leftId = null, rightId = null;
        try
        {
            using (var app = new TrayApplication(store, false, false))
            {
                var timer = new System.Windows.Forms.Timer { Interval = 200 };
                timer.Tick += (_, _) =>
                {
                    if (Application.OpenForms.OfType<SettingsWindow>().FirstOrDefault() is not { Visible: true } settings)
                        return;
                    timer.Stop();
                    try
                    {
                        Check("на первом запуске открылись настройки", settings.Visible);
                        var pickers = Controls(settings).OfType<ComboBox>().ToArray();
                        var active = pickers[0].Items.Cast<object>()
                            .Select((item, index) => (Text: item.ToString()!, Index: index))
                            .Where(x => x.Index > 0 && !x.Text.EndsWith(" · недоступно")).ToArray();
                        if (active.Length >= 2)
                        {
                            pickers[0].SelectedIndex = active[0].Index;
                            pickers[1].SelectedIndex = active[1].Index;
                            Controls(settings).OfType<Button>().Single(x => x.Text == "Сохранить").PerformClick();
                            Pump(150);
                            var saved = store.Load();
                            leftId = saved.Headphones;
                            rightId = saved.Speakers;
                            Check("два реальных выхода сохранены после выбора в настройках",
                                leftId is not null && rightId is not null && !Endpoint.Same(leftId, rightId));
                            Check("повторная загрузка настроек сохраняет назначения", new Storage(path).Load() == saved);
                        }
                        else
                        {
                            Check("доступны два выхода в выпадающих списках", false);
                            settings.Close();
                        }

                        var tray = (NotifyIcon)Field(app, "tray")!;
                        var window = (NativeWindow)Field(tray, "_window")!;
                        uint id = Convert.ToUInt32(Field(tray, "_id"));
                        var icon = new NotifyIdentifier { Size = (uint)Marshal.SizeOf<NotifyIdentifier>(), Window = window.Handle, Id = id };
                        int hr = Shell_NotifyIconGetRect(in icon, out _);
                        Check("Windows Shell знает о зарегистрированном значке Audio Router", hr == 0);

                        SendMessage(window.Handle, 0x800, id, 0x202);
                        Pump(160);
                        var popup = Application.OpenForms.OfType<Popup>().Single();
                        Check("сообщение трея открывает окно без отдельной кнопки панели задач", popup.Visible && !popup.ShowInTaskbar);
                        var sliders = Controls(popup).OfType<IconButton>().Single(x => x.Icon == Glyph.Sliders);
                        sliders.PerformClick();
                        Check("кнопка скрыла ползунки и записала выбор", !new Storage(path).Load().ShowVolume);
                        sliders.PerformClick();
                        Check("кнопка вернула ползунки", new Storage(path).Load().ShowVolume);
                        SendMessage(window.Handle, 0x800, id, 0x202);
                        Check("повторное сообщение трея скрывает окно", !popup.Visible);
                        SendMessage(window.Handle, 0x800, id, 0x202);
                        Pump(100);
                        using (var other = new Form { ShowInTaskbar = false, Size = new Size(200, 150) })
                        {
                            other.Show();
                            other.Activate();
                            Pump(460);
                            Check("потеря фокуса скрывает окно", !popup.Visible);
                        }
                        SendMessage(window.Handle, 0x800, id, 0x202);
                        Check("после скрытия значок снова открывает окно", popup.Visible);
                        popup.Hide();
                    }
                    catch (Exception ex) { Check(ex.ToString(), false); }
                    finally { app.ExitThread(); }
                };
                using (timer)
                using (var deadline = new System.Windows.Forms.Timer { Interval = 8000 })
                {
                    deadline.Tick += (_, _) => { Check("нормальный запуск окна настроек в отведённое время", false); app.ExitThread(); };
                    deadline.Start();
                    timer.Start();
                    Application.Run(app);
                }
            }

            var prefs = new Preferences(leftId ?? "head", rightId ?? "speaker", "Наушники USB", "Колонки USB", true, true);
            Endpoint[] endpoints = [new(prefs.Headphones!, "Наушники USB", 3, true), new(prefs.Speakers!, "Колонки USB", 1, true)];
            var entries = Enumerable.Range(0, 25).Select(i =>
            {
                string name = i switch { 0 => "Музыкальный плеер", 1 => "Браузер", 2 => "Голосовой чат", _ => $"Приложение {i}" };
                return new AppAudio(new AppDetails(i.ToString(), name, null), (70 - i) / 100f, i == 2,
                    i % 2 == 0 ? [prefs.Headphones!] : [prefs.Speakers!], true, 1, [(uint)i + 1], null, null);
            }).ToArray();
            using var engine = new AudioEngine(store);
            using var view = new Popup(engine, () => { }, () => { });
            var location = Screen.PrimaryScreen!.WorkingArea.Location + new Size(650, 540);
            view.Present(location, new(endpoints, entries[..4], true, true), prefs, true);
            Pump(100);
            Check($"видимое окно на дисплее с DPI {view.DeviceDpi}", view.Visible);
            var appRow = Controls(view).OfType<AppRow>().First();
            var controls = Controls(appRow).ToArray();
            var outputButtons = controls.OfType<IconButton>().Where(x => x.Icon is Glyph.Headphones or Glyph.Speakers).ToArray();
            Check("две одинаковые кнопки справа с иконками без текста", outputButtons.Length == 2 &&
                outputButtons.All(x => x.Text == "" && x.Left > controls.OfType<VolumeSlider>().Single().Right) &&
                outputButtons[0].Size == outputButtons[1].Size && outputButtons[0].Selected);
            using (var image = new Bitmap(view.Width, view.Height))
            {
                view.DrawToBitmap(image, new Rectangle(0, 0, image.Width, image.Height));
                image.Save(imagePath, System.Drawing.Imaging.ImageFormat.Png);
            }
            view.UpdateAudio(new(endpoints, entries, true, true), prefs);
            Pump(120);
            Check("при 25 строках список прокручивается", Controls(view).OfType<Panel>().Any(x => x.AutoScroll && x.VerticalScroll.Visible));
            view.UpdateAudio(new([endpoints[0], endpoints[1] with { Available = false }], entries, true, true), prefs);
            Check("кнопка отключённого устройства недоступна", !outputButtons[1].Enabled);
            view.Hide();
            Console.WriteLine($"PASS={passed} FAIL={failed}");
            return failed == 0 ? 0 : 1;
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }

    private static IEnumerable<Control> Controls(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(child => new[] { child }.Concat(Controls(child)));

    private static object? Field(object value, string name) =>
        value.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(value);

    private static void Pump(int milliseconds)
    {
        var elapsed = Stopwatch.StartNew();
        do { Application.DoEvents(); Thread.Sleep(12); }
        while (elapsed.ElapsedMilliseconds < milliseconds);
    }

    [StructLayout(LayoutKind.Sequential)] private struct NotifyIdentifier
    {
        internal uint Size;
        internal nint Window;
        internal uint Id;
        internal Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect
    {
        internal int Left, Top, Right, Bottom;
    }

    [DllImport("shell32.dll")] private static extern int Shell_NotifyIconGetRect(in NotifyIdentifier identifier, out NativeRect rectangle);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint SendMessage(nint hwnd, uint msg, nuint wParam, nint lParam);
}
