namespace AudioRouter;

internal sealed class Popup : Form
{
    private readonly AudioEngine engine;
    private readonly AppIcon logo = new() { Fallback = Glyph.Logo };
    private readonly Label title = new() { Text = "Audio Router", AutoEllipsis = true };
    private readonly IconButton sliders = new(Glyph.Sliders, "Регуляторы громкости");
    private readonly IconButton settings = new(Glyph.Settings, "Настройки");
    private readonly Panel separator = new() { BackColor = Theme.Line };
    private readonly Panel scroll = new() { AutoScroll = true };
    private readonly Label empty = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter };
    private readonly ToolTip tip = new() { InitialDelay = 430, ReshowDelay = 150, AutoPopDelay = 8500, ShowAlways = true };
    private readonly Dictionary<string, AppRow> rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Windows.Forms.Timer dismissal = new() { Interval = 200 };
    private readonly Font heading = new("Segoe UI", 13, FontStyle.Bold);
    private Point anchor;
    private Preferences preferences = new();
    private AppRow[] sorted = [];
    private bool layingOut;
    private bool showing;
    private bool keepOpen;

    internal Popup(AudioEngine engine, Action settingsAction, Action toggleSliders)
    {
        this.engine = engine;
        Text = "Audio Router";
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        DoubleBuffered = true;
        MinimumSize = new Size(190, 90);
        title.Font = heading;
        empty.ForeColor = Theme.Secondary;
        sliders.Click += (_, _) => toggleSliders();
        settings.Click += (_, _) => settingsAction();
        tip.SetToolTip(settings, "Настройки");
        scroll.Controls.Add(empty);
        Controls.AddRange([logo, title, sliders, settings, separator, scroll]);
        dismissal.Tick += (_, _) =>
        {
            dismissal.Stop();
            if (Visible && !ContainsFocus && !sorted.Any(x => x.MenuVisible)) Hide();
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x80; // WS_EX_TOOLWINDOW
            parameters.Style |= 0x00800000; // WS_BORDER lets DWM round the popup.
            return parameters;
        }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Window(Handle); }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        if (Visible) BeginInvoke(LayoutPopup);
    }

    internal void Present(Point point, AudioSnapshot snapshot, Preferences next, bool hold = false)
    {
        dismissal.Stop();
        anchor = point;
        keepOpen = hold;
        showing = true;
        try
        {
            Location = point; // Establish the target monitor's DPI before laying out controls.
            if (!IsHandleCreated) _ = Handle;
            UpdateAudio(snapshot, next);
            LayoutPopup();
            TopMost = true;
            Show();
            LayoutPopup();
            Activate();
        }
        finally { showing = false; }
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!showing && !keepOpen)
        {
            TopMost = false;
            dismissal.Start();
        }
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        dismissal.Stop();
        if (!keepOpen) TopMost = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Hide(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Hide(); }
        base.OnFormClosing(e);
    }

    internal void UpdateAudio(AudioSnapshot snapshot, Preferences next)
    {
        if (!Visible && !showing) return;
        bool geometryChanged = preferences.ShowVolume != next.ShowVolume;
        preferences = next;
        sliders.Selected = preferences.ShowVolume;
        sliders.Invalidate();
        tip.SetToolTip(sliders, preferences.ShowVolume ? "Скрыть регуляторы громкости" : "Показать регуляторы громкости");
        empty.Text = snapshot.Connected ? "Нет аудиосессий. Включите звук в приложении." : "Подключение к службе Windows Audio…";
        var keys = snapshot.Apps.Select(x => x.Details.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string key in rows.Keys.Where(key => !keys.Contains(key)).ToArray())
        {
            var row = rows[key];
            rows.Remove(key);
            row.Dispose();
            geometryChanged = true;
        }

        var ordered = new List<AppRow>(snapshot.Apps.Length);
        foreach (var app in snapshot.Apps)
        {
            if (!rows.TryGetValue(app.Details.Key, out var row))
            {
                row = new AppRow(engine, tip, app.Details.Key);
                row.MenuClosed += () => { if (!ContainsFocus && !keepOpen) dismissal.Start(); };
                rows.Add(app.Details.Key, row);
                scroll.Controls.Add(row);
                geometryChanged = true;
            }
            row.UpdateAudio(app, snapshot, preferences);
            ordered.Add(row);
        }
        if (!ordered.SequenceEqual(sorted)) geometryChanged = true;
        sorted = ordered.ToArray();
        empty.Visible = sorted.Length == 0;
        if (geometryChanged) LayoutPopup();
    }

    private int D(int logical) => (int)Math.Round(logical * DeviceDpi / 96d);

    private void LayoutPopup()
    {
        if (layingOut || !IsHandleCreated) return;
        layingOut = true;
        SuspendLayout();
        scroll.SuspendLayout();
        var oldOffset = scroll.AutoScrollPosition;
        try
        {
            var screen = Screen.FromPoint(anchor);
            var usable = screen.WorkingArea;
            int width = Math.Min(D(390), usable.Width - D(16));
            int header = D(55);
            int rowHeight = D(preferences.ShowVolume ? 62 : 54);
            int bodyHeight = sorted.Length == 0 ? D(52) : rowHeight * sorted.Length;
            int height = Math.Min(header + bodyHeight + D(8), Math.Min(D(525), usable.Height - D(16)));
            ClientSize = new(width, height);
            int padding = D(12);
            logo.SetBounds(padding + D(1), D(14), D(28), D(28));
            title.SetBounds(D(49), D(17), Math.Max(0, width - D(140)), D(27));
            settings.SetBounds(width - padding - D(34), D(11), D(34), D(34));
            sliders.SetBounds(settings.Left - D(41), D(11), D(34), D(34));
            separator.SetBounds(padding, header - 1, width - padding * 2, 1);
            scroll.SetBounds(D(3), header, width - D(6), Math.Max(1, height - header - D(5)));

            scroll.AutoScrollPosition = Point.Empty;
            bool scrollbar = bodyHeight > scroll.Height;
            int contentWidth = scroll.Width - (scrollbar ? D(18) : 0);
            for (int i = 0; i < sorted.Length; i++)
            {
                var row = sorted[i];
                row.TabIndex = i;
                row.SetBounds(0, i * rowHeight, contentWidth, rowHeight);
                row.Arrange(preferences.ShowVolume, i < sorted.Length - 1);
            }
            empty.SetBounds(D(5), 0, scroll.Width - D(10), Math.Min(scroll.Height, D(52)));
            scroll.AutoScrollMinSize = new Size(0, sorted.Length == 0 ? 0 : bodyHeight);

            int margin = D(7);
            bool taskbarAbove = anchor.Y < usable.Top;
            bool taskbarLeft = anchor.X < usable.Left;
            bool taskbarRight = anchor.X >= usable.Right;
            int x = taskbarLeft ? usable.Left + margin : taskbarRight ? usable.Right - Width - margin : anchor.X - Width + D(26);
            int y = taskbarAbove ? usable.Top + margin : anchor.Y >= usable.Bottom ? usable.Bottom - Height - margin :
                anchor.Y - Height - margin;
            Location = new(Math.Clamp(x, usable.Left, Math.Max(usable.Left, usable.Right - Width)),
                Math.Clamp(y, usable.Top, Math.Max(usable.Top, usable.Bottom - Height)));
        }
        finally
        {
            scroll.ResumeLayout(true);
            scroll.AutoScrollPosition = new Point(0, -oldOffset.Y);
            ResumeLayout(false);
            layingOut = false;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            dismissal.Dispose();
            foreach (var row in rows.Values) row.Dispose();
            rows.Clear();
            tip.Dispose();
            heading.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class AppRow : Panel
{
    private readonly AppIcon icon = new();
    private readonly Label name = new() { AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, UseMnemonic = false };
    private readonly Label percent = new() { ForeColor = Theme.Secondary, TextAlign = ContentAlignment.MiddleRight };
    private readonly IconButton mute = new(Glyph.Volume, "Отключить звук") { Bare = true };
    private readonly VolumeSlider slider = new();
    private readonly IconButton headphones = new(Glyph.Headphones, "Наушники");
    private readonly IconButton speakers = new(Glyph.Speakers, "Колонки");
    private readonly Panel divider = new() { BackColor = Theme.Line };
    private readonly ContextMenuStrip menu;
    private string? headphonesId;
    private string? speakersId;

    internal bool MenuVisible => menu.Visible;
    internal event Action? MenuClosed;

    internal AppRow(AudioEngine engine, ToolTip tip, string key)
    {
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Controls.AddRange([icon, name, mute, slider, percent, headphones, speakers, divider]);
        menu = new ContextMenuStrip { Renderer = new DarkMenu(), ShowImageMargin = false };
        var reset = menu.Items.Add("Использовать системное устройство", null, (_, _) => engine.Route(key, null));
        menu.Opening += (_, _) => reset.Enabled = headphones.Enabled || speakers.Enabled || CanReset;
        menu.Closed += (_, _) => MenuClosed?.Invoke();
        ContextMenuStrip = menu;
        foreach (Control control in Controls) control.ContextMenuStrip = menu;
        headphones.Click += (_, _) => { if (headphonesId is not null) engine.Route(key, headphonesId); };
        speakers.Click += (_, _) => { if (speakersId is not null) engine.Route(key, speakersId); };
        mute.Click += (_, _) => engine.ToggleMute(key);
        slider.UserChanged += level => { percent.Text = level + "%"; engine.SetLevel(key, level); };
        Tips = tip;
    }

    private ToolTip Tips { get; }
    private bool CanReset { get; set; }
    private int D(int logical) => (int)Math.Round(logical * DeviceDpi / 96d);

    internal void Arrange(bool volume, bool dividerVisible)
    {
        int pad = D(11);
        int size = D(36);
        int gap = D(7);
        int center = (Height - size) / 2;
        speakers.SetBounds(Width - pad - size, center, size, size);
        headphones.SetBounds(speakers.Left - gap - size, center, size, size);
        int start = D(55);
        int end = headphones.Left - D(13);
        icon.SetBounds(D(12), (Height - D(29)) / 2, D(29), D(29));
        name.SetBounds(start, volume ? D(8) : (Height - D(26)) / 2, Math.Max(1, end - start), D(24));
        mute.SetBounds(start - D(4), D(31), D(24), D(23));
        percent.SetBounds(end - D(41), D(31), D(41), D(23));
        slider.SetBounds(start + D(23), D(31), Math.Max(1, percent.Left - start - D(25)), D(23));
        slider.Visible = mute.Visible = percent.Visible = volume;
        divider.SetBounds(pad, Height - 1, Math.Max(1, Width - pad * 2), 1);
        divider.Visible = dividerVisible;
    }

    internal void UpdateAudio(AppAudio app, AudioSnapshot snapshot, Preferences preferences)
    {
        name.Text = app.Details.Name;
        icon.UpdateImage(app.Details.Icon);
        mute.Icon = app.Muted ? Glyph.Muted : Glyph.Volume;
        mute.AccessibleName = app.Muted ? "Восстановить звук" : "Отключить звук";
        Tips.SetToolTip(mute, mute.AccessibleName);
        mute.Invalidate();
        if (!slider.Dragging) slider.Value = (int)Math.Round(app.Volume * 100);
        slider.IsMuted = app.Muted;
        slider.Invalidate();
        percent.Text = slider.Value + "%";
        CanReset = app.CanRoute && snapshot.RoutingAvailable;

        headphonesId = preferences.Headphones;
        speakersId = preferences.Speakers;
        SetOutput(headphones, headphonesId, preferences.HeadphonesName, "Наушники", app, snapshot);
        SetOutput(speakers, speakersId, preferences.SpeakersName, "Колонки", app, snapshot);
        string? selected = snapshot.Devices.FirstOrDefault(x => Endpoint.Same(x.Id, app.PreferredEndpoint))?.Name;
        var hint = new List<string> { app.Details.Name };
        if (app.ActiveEndpoints.Length > 1) hint.Add("Активные сессии используют несколько выходов.");
        if (selected is not null) hint.Add("Сохранённое назначение — " + selected);
        if (app.AwaitingRoute is not null) hint.Add(app.AwaitingRoute);
        Tips.SetToolTip(name, string.Join(Environment.NewLine, hint));
    }

    private void SetOutput(IconButton button, string? id, string? rememberedName, string label, AppAudio app, AudioSnapshot snapshot)
    {
        var device = snapshot.Devices.FirstOrDefault(x => Endpoint.Same(x.Id, id));
        button.Enabled = CanReset && device?.Available == true;
        button.Selected = id is not null && Endpoint.Same(app.ActualEndpoint, id);
        string description = device?.Name ?? rememberedName ?? label + " · устройство не назначено";
        if (id is not null && device?.Available != true) description += " · недоступно";
        if (app.AwaitingRoute is not null && Endpoint.Same(id, app.PreferredEndpoint))
            description += Environment.NewLine + app.AwaitingRoute;
        button.AccessibleDescription = description;
        Tips.SetToolTip(button, description);
        button.Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (Control control in Controls) Tips.SetToolTip(control, null);
            menu.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class DarkMenu : ToolStripProfessionalRenderer
{
    internal DarkMenu() : base(new Palette()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? Theme.Text : Theme.Inactive;
        base.OnRenderItemText(e);
    }

    private sealed class Palette : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => Theme.Panel;
        public override Color MenuBorder => Theme.Line;
        public override Color MenuItemSelected => Theme.Selected;
        public override Color MenuItemBorder => Theme.Selected;
        public override Color SeparatorDark => Theme.Line;
        public override Color SeparatorLight => Theme.Line;
    }
}
