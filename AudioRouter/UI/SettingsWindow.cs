namespace AudioRouter;

internal sealed class SettingsWindow : Form
{
    private readonly ComboBox headphones = Picker();
    private readonly ComboBox speakers = Picker();
    private readonly CheckBox volume = new() { Text = "Показывать регуляторы громкости", AutoSize = true };
    private readonly CheckBox startup = new() { Text = "Запускать вместе с Windows", AutoSize = true };
    private readonly Button save = ActionButton("Сохранить", true);
    private readonly Button reset = ActionButton("Сбросить");
    private readonly Button exit = ActionButton("Выйти");
    private readonly Label explanation = Caption("Выберите устройства для двух кнопок в меню трея.");
    private readonly Func<Preferences, bool?, bool> commit;
    private readonly Action quit;
    private Endpoint[] currentDevices = [];
    private bool initialStartup;
    private bool loaded;
    private bool suggestWhenConnected;

    internal SettingsWindow(Preferences existing, Endpoint[] devices, Func<Preferences, bool?, bool> commit, Action quit)
    {
        this.commit = commit;
        this.quit = quit;
        Text = "Настройки Audio Router";
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        BackColor = Theme.Back;
        ForeColor = Theme.Text;
        Font = SystemFonts.MessageBoxFont ?? SystemFonts.DefaultFont;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;

        try { initialStartup = Startup.Enabled; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            startup.Enabled = false;
        }
        startup.Checked = initialStartup;
        volume.Checked = existing.ShowVolume;
        explanation.ForeColor = Theme.Secondary;

        var table = new TableLayoutPanel
        {
            ColumnCount = 1, RowCount = 9, Dock = DockStyle.Fill,
            Padding = new Padding(17, 15, 17, 14), BackColor = Theme.Back
        };
        table.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (int height in new[] { 36, 24, 37, 24, 39, 29, 34, 13 })
            table.RowStyles.Add(new(SizeType.Absolute, height));
        table.RowStyles.Add(new(SizeType.Percent, 100));
        table.Controls.Add(explanation, 0, 0);
        table.Controls.Add(Caption("Наушники"), 0, 1);
        table.Controls.Add(headphones, 0, 2);
        table.Controls.Add(Caption("Колонки"), 0, 3);
        table.Controls.Add(speakers, 0, 4);
        table.Controls.Add(volume, 0, 5);
        table.Controls.Add(startup, 0, 6);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        buttons.Controls.AddRange([save, reset, exit]);
        table.Controls.Add(buttons, 0, 8);
        Controls.Add(table);
        ClientSize = new Size(420, 312);
        AcceptButton = save;

        var suggested = existing.Configured ? (existing.Headphones, existing.Speakers) : Suggest(devices);
        Populate(headphones, devices, suggested.Item1, existing.HeadphonesName);
        Populate(speakers, devices, suggested.Item2, existing.SpeakersName);
        currentDevices = devices;
        suggestWhenConnected = !existing.Configured && !devices.Any(x => x.Available);
        headphones.SelectionChangeCommitted += (_, _) => suggestWhenConnected = false;
        speakers.SelectionChangeCommitted += (_, _) => suggestWhenConnected = false;
        loaded = true;

        save.Click += (_, _) => Save();
        reset.Click += (_, _) =>
        {
            var answer = MessageBox.Show(this, "Сбросить выбор устройств и параметры Audio Router?",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes && commit(new(), initialStartup ? false : null)) Close();
        };
        exit.Click += (_, _) => quit();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Window(Handle); }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        if (keyData == Keys.Escape) { Close(); return true; }
        return base.ProcessDialogKey(keyData);
    }

    internal void UpdateDevices(Endpoint[] devices)
    {
        if (!loaded || currentDevices.SequenceEqual(devices)) return;
        var left = headphones.SelectedItem as Choice;
        var right = speakers.SelectedItem as Choice;
        if (suggestWhenConnected && devices.Any(x => x.Available))
        {
            var suggested = Suggest(devices);
            Populate(headphones, devices, suggested.Item1, null);
            Populate(speakers, devices, suggested.Item2, null);
            suggestWhenConnected = false;
        }
        else
        {
            Populate(headphones, devices, left?.Id, left?.Name);
            Populate(speakers, devices, right?.Id, right?.Name);
        }
        currentDevices = devices;
    }

    private void Save()
    {
        var left = headphones.SelectedItem as Choice;
        var right = speakers.SelectedItem as Choice;
        if (left?.Id is not null && Endpoint.Same(left.Id, right?.Id))
        {
            MessageBox.Show(this, "Для кнопок выберите два разных устройства.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var config = new Preferences(left?.Id, right?.Id, left?.Name, right?.Name, volume.Checked, true);
        bool? auto = startup.Enabled && startup.Checked != initialStartup ? startup.Checked : null;
        if (commit(config, auto)) Close();
    }

    internal static (string?, string?) Suggest(Endpoint[] devices)
    {
        var active = devices.Where(x => x.Available).ToArray();
        var headphones = active.FirstOrDefault(x => x.Form is 3 or 5 ||
            Match(x.Name, "headphone", "headset", "наушник", "гарнитур", "earbuds", "airpods"));
        var speakers = active.FirstOrDefault(x => !Endpoint.Same(x.Id, headphones?.Id) &&
            (x.Form == 1 || Match(x.Name, "speaker", "динамик", "колонк")));
        return (headphones?.Id, speakers?.Id);
    }

    private static bool Match(string name, params string[] choices) =>
        choices.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase));

    private static void Populate(ComboBox picker, Endpoint[] devices, string? id, string? previousName)
    {
        picker.BeginUpdate();
        try
        {
            picker.Items.Clear();
            picker.Items.Add(new Choice(null, null, true));
            foreach (var device in devices)
                picker.Items.Add(new Choice(device.Id, device.Name, device.Available));
            if (id is not null && !devices.Any(x => Endpoint.Same(x.Id, id)))
                picker.Items.Add(new Choice(id, previousName ?? "Сохранённое устройство", false));
            picker.SelectedIndex = picker.Items.Cast<Choice>().ToList().FindIndex(x => Endpoint.Same(x.Id, id));
        }
        finally { picker.EndUpdate(); }
    }

    private static ComboBox Picker()
    {
        var picker = new ComboBox
        {
            Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat, BackColor = Theme.Button, ForeColor = Theme.Text,
            DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false, DropDownHeight = 210, Margin = new Padding(0)
        };
        picker.DrawItem += (_, e) =>
        {
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using var brush = new SolidBrush(selected ? Theme.Selected : Theme.Button);
            e.Graphics.FillRectangle(brush, e.Bounds);
            if (e.Index < 0 || e.Index >= picker.Items.Count || picker.Items[e.Index] is not Choice choice) return;
            var area = Rectangle.Inflate(e.Bounds, -5, 0);
            TextRenderer.DrawText(e.Graphics, choice.ToString(), e.Font ?? picker.Font, area,
                choice.Available ? Theme.Text : Theme.Secondary, TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        };
        return picker;
    }

    private static Label Caption(string text) => new()
    {
        Text = text, AutoSize = false, Dock = DockStyle.Fill, Margin = new Padding(0),
        TextAlign = ContentAlignment.MiddleLeft
    };

    private static Button ActionButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text, Width = primary ? 112 : 80, Height = 32, FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Theme.Selected : Theme.Button, ForeColor = primary ? Theme.Blue : Theme.Text,
            Margin = new Padding(5, 0, 0, 0)
        };
        button.FlatAppearance.BorderColor = Theme.Line;
        button.FlatAppearance.MouseOverBackColor = Theme.Hover;
        return button;
    }

    private sealed record Choice(string? Id, string? Name, bool Available)
    {
        public override string ToString() => Id is null ? "Не назначено" : Name + (Available ? "" : " · недоступно");
    }
}
