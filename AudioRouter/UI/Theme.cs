using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.ComponentModel;

namespace AudioRouter;

internal enum Glyph { Logo, Headphones, Speakers, Volume, Muted, Settings, Sliders, App }

internal static class Theme
{
    internal static readonly Color Back = Color.FromArgb(29, 31, 35);
    internal static readonly Color Panel = Color.FromArgb(37, 40, 45);
    internal static readonly Color Button = Color.FromArgb(46, 49, 56);
    internal static readonly Color Hover = Color.FromArgb(58, 63, 72);
    internal static readonly Color Line = Color.FromArgb(49, 53, 60);
    internal static readonly Color Text = Color.FromArgb(242, 245, 249);
    internal static readonly Color Secondary = Color.FromArgb(171, 181, 195);
    internal static readonly Color Inactive = Color.FromArgb(100, 107, 119);
    internal static readonly Color Blue = Color.FromArgb(140, 199, 255);
    internal static readonly Color Selected = Color.FromArgb(43, 68, 96);

    internal static void Window(nint window)
    {
        int dark = 1, corner = 2;
        DwmSetWindowAttribute(window, 20, ref dark, 4);
        DwmSetWindowAttribute(window, 33, ref corner, 4);
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    internal static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        float size = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        path.AddArc(rect.X, rect.Y, size, size, 180, 90);
        path.AddArc(rect.Right - size, rect.Y, size, size, 270, 90);
        path.AddArc(rect.Right - size, rect.Bottom - size, size, size, 0, 90);
        path.AddArc(rect.X, rect.Bottom - size, size, size, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static void Draw(Graphics graphics, Glyph icon, RectangleF area, Color color, float weight = 1.65f)
    {
        var state = graphics.Save();
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TranslateTransform(area.Left, area.Top);
        graphics.ScaleTransform(area.Width / 24f, area.Height / 24f);
        using var pen = new Pen(color, weight) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void Lines(params PointF[] points) => graphics.DrawLines(pen, points);
        switch (icon)
        {
            case Glyph.Logo:
                graphics.DrawLine(pen, 4, 10, 4, 14);
                graphics.DrawLine(pen, 8, 7, 8, 17);
                graphics.DrawLine(pen, 12, 4, 12, 20);
                graphics.DrawLine(pen, 16, 8, 16, 16);
                graphics.DrawLine(pen, 20, 10, 20, 14);
                break;
            case Glyph.Headphones:
                graphics.DrawArc(pen, 3.5f, 4, 17, 18, 180, 180);
                using (var left = Rounded(new RectangleF(3.5f, 12, 4.5f, 7.5f), 1.6f))
                using (var right = Rounded(new RectangleF(16, 12, 4.5f, 7.5f), 1.6f))
                { graphics.DrawPath(pen, left); graphics.DrawPath(pen, right); }
                break;
            case Glyph.Speakers:
                using (var speaker = Rounded(new RectangleF(6, 2.8f, 12, 18.4f), 2)) graphics.DrawPath(pen, speaker);
                graphics.DrawEllipse(pen, 9.2f, 11.6f, 5.6f, 5.6f);
                graphics.DrawLine(pen, 11.9f, 7, 12.1f, 7);
                break;
            case Glyph.Volume:
            case Glyph.Muted:
                Lines(new(3.5f, 10), new(7, 10), new(12, 6), new(12, 18), new(7, 14), new(3.5f, 14), new(3.5f, 10));
                if (icon == Glyph.Volume)
                {
                    graphics.DrawArc(pen, 10, 7, 10, 10, -48, 96);
                    graphics.DrawArc(pen, 6, 3.5f, 17, 17, -45, 90);
                }
                else
                {
                    graphics.DrawLine(pen, 16, 9.5f, 21, 14.5f);
                    graphics.DrawLine(pen, 21, 9.5f, 16, 14.5f);
                }
                break;
            case Glyph.Settings:
                graphics.DrawPolygon(pen, Gear());
                graphics.DrawEllipse(pen, 9, 9, 6, 6);
                break;
            case Glyph.Sliders:
                graphics.DrawLine(pen, 4, 6, 20, 6);
                graphics.DrawLine(pen, 4, 12, 20, 12);
                graphics.DrawLine(pen, 4, 18, 20, 18);
                using (var handle = new Pen(color, 2.6f))
                {
                    graphics.DrawLine(handle, 9, 3.5f, 9, 8.5f);
                    graphics.DrawLine(handle, 15, 9.5f, 15, 14.5f);
                    graphics.DrawLine(handle, 8, 15.5f, 8, 20.5f);
                }
                break;
            case Glyph.App:
                using (var window = Rounded(new RectangleF(3, 5, 18, 14), 2)) graphics.DrawPath(pen, window);
                graphics.DrawLine(pen, 3, 9, 21, 9);
                break;
        }
        graphics.Restore(state);
    }

    private static PointF[] Gear()
    {
        var points = new PointF[32];
        for (int i = 0; i < points.Length; i++)
        {
            double angle = (i - 0.5) * Math.PI / 16;
            double radius = i % 4 is 0 or 3 ? 8.1 : 9.6;
            points[i] = new(12 + (float)(radius * Math.Cos(angle)), 12 + (float)(radius * Math.Sin(angle)));
        }
        return points;
    }
}

internal sealed class IconButton : Button
{
    private bool hover;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Glyph Icon { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Selected { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool Bare { get; init; }

    internal IconButton(Glyph icon, string label)
    {
        Icon = icon;
        AccessibleName = label;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; Invalidate(); }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent?.BackColor ?? Theme.Back);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        Color surface = Selected && Enabled ? Theme.Selected : hover && Enabled ? Theme.Hover : Bare ? BackColor : Theme.Button;
        if (Width < 2 || Height < 2) return;
        using var shape = Theme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 8 * DeviceDpi / 96f);
        using var background = new SolidBrush(surface);
        e.Graphics.FillPath(background, shape);
        if (Focused && ShowFocusCues)
        {
            using var outline = new Pen(Theme.Blue);
            e.Graphics.DrawPath(outline, shape);
        }
        float size = Math.Min(Math.Min(Width, Height) - 2, (Bare ? 16 : 20) * DeviceDpi / 96f);
        Theme.Draw(e.Graphics, Icon, new((Width - size) / 2, (Height - size) / 2, size, size),
            !Enabled ? Theme.Inactive : Selected ? Theme.Blue : Theme.Secondary);
    }
}

internal sealed class VolumeSlider : Control
{
    private int value;
    internal bool Dragging { get; private set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal bool IsMuted { get; set; }
    internal event Action<int>? UserChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal int Value
    {
        get => value;
        set { if (this.value == value) return; this.value = Math.Clamp(value, 0, 100); Invalidate(); }
    }

    internal VolumeSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.Slider;
        AccessibleName = "Громкость";
    }

    private int Pad => Math.Max(5, 6 * DeviceDpi / 96);

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (Width <= Pad * 2) return;
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        float dpi = DeviceDpi / 96f;
        float y = Height / 2f, x = Pad + (Width - Pad * 2) * value / 100f;
        using var track = new Pen(Theme.Hover, 3 * dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var fill = new Pen(IsMuted ? Theme.Inactive : Theme.Blue, 3 * dpi) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var thumb = new SolidBrush(fill.Color);
        e.Graphics.DrawLine(track, Pad, y, Width - Pad, y);
        if (value > 0) e.Graphics.DrawLine(fill, Pad, y, x, y);
        float radius = 4 * dpi;
        e.Graphics.FillEllipse(thumb, x - radius, y - radius, radius * 2, radius * 2);
        if (Focused)
        {
            using var focus = new Pen(Theme.Blue);
            e.Graphics.DrawEllipse(focus, x - radius - 2, y - radius - 2, radius * 2 + 4, radius * 2 + 4);
        }
    }

    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Home or Keys.End or Keys.PageUp or Keys.PageDown ||
        base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        int? next = e.KeyCode switch
        {
            Keys.Left or Keys.Down => Value - 1, Keys.Right or Keys.Up => Value + 1,
            Keys.Home => 0, Keys.End => 100, Keys.PageDown => Value - 10, Keys.PageUp => Value + 10, _ => null
        };
        if (next.HasValue) { Apply(next.Value); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        Focus();
        Capture = Dragging = true;
        FromPoint(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (Dragging) FromPoint(e.X); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button == MouseButtons.Left && Dragging)
        {
            FromPoint(e.X);
            Capture = false;
            Dragging = false;
        }
    }

    protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) Dragging = false; }
    private void FromPoint(int x) => Apply((int)Math.Round((x - Pad) * 100d / Math.Max(1, Width - Pad * 2)));

    private void Apply(int next)
    {
        next = Math.Clamp(next, 0, 100);
        if (next == Value) return;
        Value = next;
        UserChanged?.Invoke(next);
        AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
    }

    protected override AccessibleObject CreateAccessibilityInstance() => new SliderAccessibility(this);

    private sealed class SliderAccessibility(VolumeSlider slider) : ControlAccessibleObject(slider)
    {
        public override string? Value
        {
            get => slider.Value + "%";
            set { if (int.TryParse(value?.TrimEnd('%'), out int parsed)) slider.Apply(parsed); }
        }
    }
}

internal sealed class AppIcon : Control
{
    private Bitmap? bitmap;
    private byte[]? data;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Glyph Fallback { get; init; } = Glyph.App;

    internal AppIcon() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);

    internal void UpdateImage(byte[]? next)
    {
        if (ReferenceEquals(data, next)) return;
        data = next;
        bitmap?.Dispose();
        bitmap = null;
        if (next is not null)
        {
            using var stream = new MemoryStream(next);
            using var image = Image.FromStream(stream);
            bitmap = new Bitmap(image);
        }
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (bitmap is not null)
        {
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.DrawImage(bitmap, ClientRectangle);
        }
        else Theme.Draw(e.Graphics, Fallback, new RectangleF(2, 2, Width - 4, Height - 4),
            Fallback == Glyph.Logo ? Theme.Blue : Theme.Secondary);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) bitmap?.Dispose();
        base.Dispose(disposing);
    }
}
