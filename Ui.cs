// Тёмная тема и самодельные элементы: кнопки, переключатели, карточка, логотип.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

static class Theme
{
    public static readonly Color Bg = Color.FromArgb(18, 15, 16);
    public static readonly Color Card = Color.FromArgb(29, 24, 25);
    public static readonly Color CardHover = Color.FromArgb(40, 32, 31);
    public static readonly Color Border = Color.FromArgb(62, 48, 42);
    public static readonly Color Text = Color.FromArgb(244, 236, 230);
    public static readonly Color Muted = Color.FromArgb(160, 146, 137);
    public static readonly Color Accent = Color.FromArgb(255, 138, 31);
    public static readonly Color Accent2 = Color.FromArgb(255, 183, 77);
    public static readonly Color AccentDeep = Color.FromArgb(226, 92, 12);
    public static readonly Color Green = Color.FromArgb(120, 210, 130);

    public static GraphicsPath Round(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr hwnd, string app, string idList);

    // Тёмный заголовок окна (Windows 10/11) и цвет рамки под тему
    public static void DarkTitleBar(Form f)
    {
        try
        {
            int on = 1;
            DwmSetWindowAttribute(f.Handle, 20, ref on, 4);
            int caption = Bg.R | (Bg.G << 8) | (Bg.B << 16);
            DwmSetWindowAttribute(f.Handle, 35, ref caption, 4);
            int border = Border.R | (Border.G << 8) | (Border.B << 16);
            DwmSetWindowAttribute(f.Handle, 34, ref border, 4);
        }
        catch { }
    }
}

class FlatButton : Control
{
    public bool Primary;
    bool hover, down;

    public FlatButton(string text, bool primary)
    {
        Text = text; Primary = primary;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        Font = new Font("Segoe UI Semibold", 10f);
        Cursor = Cursors.Hand;
        BackColor = Theme.Bg;
        var sz = TextRenderer.MeasureText(text, Font);
        Size = new Size(sz.Width + 30, 40);
    }

    // Для экранного диктора и автоматизации: это кнопка, и её можно «нажать»
    protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
    class Acc : ControlAccessibleObject
    {
        readonly FlatButton b;
        public Acc(FlatButton owner) : base(owner) { b = owner; }
        public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
        public override string DefaultAction { get { return "Нажать"; } }
        public override void DoDefaultAction() { if (b.Enabled) b.InvokeOnClick(b, EventArgs.Empty); }
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        var r = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
        if (down) r.Offset(0, 1);
        using (var path = Theme.Round(r, 9))
        {
            Color textColor;
            if (Primary)
            {
                Color a = hover ? Theme.Accent2 : Theme.Accent, b = Theme.AccentDeep;
                if (!Enabled) { a = Color.FromArgb(90, 70, 55); b = Color.FromArgb(70, 52, 42); }
                using (var br = new LinearGradientBrush(new RectangleF(0, 0, Width, Height), a, b, 90f)) g.FillPath(br, path);
                textColor = Enabled ? Color.FromArgb(28, 14, 4) : Color.FromArgb(150, 130, 115);
            }
            else
            {
                using (var br = new SolidBrush(hover && Enabled ? Theme.CardHover : Theme.Card)) g.FillPath(br, path);
                using (var pen = new Pen(hover && Enabled ? Theme.Accent : Theme.Border, 1f)) g.DrawPath(pen, path);
                textColor = Enabled ? Theme.Text : Color.FromArgb(95, 85, 80);
            }
            TextRenderer.DrawText(g, Text, Font, Rectangle.Round(r), textColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}

class ToggleSwitch : Control
{
    bool on;
    float knob;
    readonly Timer anim = new Timer();
    public event EventHandler CheckedChanged;

    public ToggleSwitch(string text)
    {
        Text = text;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = new Font("Segoe UI", 10.5f);
        Cursor = Cursors.Hand;
        Height = 28;
        Width = 54 + TextRenderer.MeasureText(text, Font).Width + 10;
        anim.Interval = 15;
        anim.Tick += delegate
        {
            float target = on ? 1f : 0f;
            knob += (target - knob) * 0.35f;
            if (Math.Abs(target - knob) < 0.01f) { knob = target; anim.Stop(); }
            Invalidate();
        };
    }

    public bool Checked
    {
        get { return on; }
        set { if (on == value) return; on = value; anim.Start(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }
    }

    // Установить без события (при обновлении состояния из файла)
    public void SetSilently(bool value) { on = value; knob = value ? 1 : 0; Invalidate(); }

    protected override void OnClick(EventArgs e) { if (Enabled) Checked = !Checked; base.OnClick(e); }

    protected override AccessibleObject CreateAccessibilityInstance() { return new Acc(this); }
    class Acc : ControlAccessibleObject
    {
        readonly ToggleSwitch t;
        public Acc(ToggleSwitch owner) : base(owner) { t = owner; }
        public override AccessibleRole Role { get { return AccessibleRole.CheckButton; } }
        public override AccessibleStates State { get { return base.State | (t.Checked ? AccessibleStates.Checked : AccessibleStates.None); } }
        public override string DefaultAction { get { return t.Checked ? "Выключить" : "Включить"; } }
        public override void DoDefaultAction() { if (t.Enabled) t.InvokeOnClick(t, EventArgs.Empty); }
    }
    protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Card);
        var track = new RectangleF(1, (Height - 22) / 2f, 42, 22);
        Color off = Color.FromArgb(70, 60, 56);
        Color tc = Color.FromArgb(
            (int)(off.R + (Theme.Accent.R - off.R) * knob),
            (int)(off.G + (Theme.Accent.G - off.G) * knob),
            (int)(off.B + (Theme.Accent.B - off.B) * knob));
        if (!Enabled) tc = Color.FromArgb(55, 48, 45);
        using (var p = Theme.Round(track, 11)) using (var b = new SolidBrush(tc)) g.FillPath(b, p);
        float kx = track.X + 3 + knob * (track.Width - 22);
        using (var b = new SolidBrush(Color.FromArgb(250, 244, 238))) g.FillEllipse(b, kx, track.Y + 3, 16, 16);
        TextRenderer.DrawText(g, Text, Font, new Point(54, (Height - Font.Height) / 2), Enabled ? Theme.Text : Theme.Muted);
    }
}

class Card : Panel
{
    public Card()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Theme.Card;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        using (var p = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), 12))
        {
            using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, p);
            using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, p);
        }
    }
}

class ImageBox : Control
{
    readonly Image img;
    public ImageBox(Image image)
    {
        img = image;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        e.Graphics.DrawImage(img, 0, 0, Width, Height);
    }
}

// Список результатов в тёмной теме
class DarkList : ListView
{
    public DarkList()
    {
        View = View.Details; FullRowSelect = true; OwnerDraw = true; HeaderStyle = ColumnHeaderStyle.Nonclickable;
        BackColor = Theme.Card; ForeColor = Theme.Text; BorderStyle = BorderStyle.None;
        Font = new Font("Segoe UI", 10f);
        SmallImageList = new ImageList { ImageSize = new Size(1, 30) };
        DoubleBuffered = true;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.SetWindowTheme(Handle, "DarkMode_Explorer", null);
    }

    protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
    {
        using (var b = new SolidBrush(Color.FromArgb(36, 30, 30))) e.Graphics.FillRectangle(b, e.Bounds);
        using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        var r = e.Bounds; r.X += 10; r.Width -= 10;
        TextRenderer.DrawText(e.Graphics, e.Header.Text, new Font("Segoe UI Semibold", 9.5f), r, Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }

    protected override void OnDrawItem(DrawListViewItemEventArgs e) { }

    protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
    {
        bool sel = e.Item.Selected;
        Color bg = sel ? Color.FromArgb(70, 44, 24) : (e.ItemIndex % 2 == 0 ? Theme.Card : Color.FromArgb(33, 27, 28));
        using (var b = new SolidBrush(bg)) e.Graphics.FillRectangle(b, e.Bounds);
        Color fc = Theme.Text;
        string status = e.Item.SubItems.Count > 2 ? e.Item.SubItems[2].Text : "";
        bool skipped = status.StartsWith("Пропуск") || status.StartsWith("Не перенесён");
        if (skipped) fc = Theme.Muted;
        if (e.ColumnIndex == 2 && !skipped) fc = status.StartsWith("Перенесён") || status.StartsWith("Возвращён") ? Theme.Green : Theme.Accent2;
        var r = e.Bounds; r.X += 10; r.Width -= 14;
        TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Font, r, fc, TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}
