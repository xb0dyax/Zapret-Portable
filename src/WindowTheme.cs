using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed class WindowTheme
{
    private static readonly string Preference = Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory, "FlowsealPortable", "theme.txt");

    internal readonly bool Dark;
    internal readonly Color Canvas, Surface, Input, Border, Ink, Muted, Accent, Selected, Good, Warning, Error, Rail, Primary;

    internal WindowTheme(bool dark)
    {
        Dark = dark;
        Canvas = Hex(dark ? 0x101520 : 0xF2F5FC);
        Surface = Hex(dark ? 0x191F2E : 0xFFFFFF);
        Rail = Hex(dark ? 0x0C101A : 0xFFFFFF);
        Input = Hex(dark ? 0x111726 : 0xF5F7FA);
        Border = Hex(dark ? 0x303A50 : 0xDCE3F2);
        Ink = Hex(dark ? 0xF1F6FA : 0x14283B);
        Muted = Hex(dark ? 0xABBBCA : 0x51677C);
        Accent = Hex(dark ? 0x91BCFF : 0x2053BD);
        Primary = Hex(dark ? 0x93B9FF : 0x285CDC);
        Selected = Hex(dark ? 0x213860 : 0xE5EEFF);
        Good = Hex(dark ? 0x6BE3B0 : 0x127347);
        Warning = Hex(dark ? 0xFFDA70 : 0x856000);
        Error = Hex(dark ? 0xFF929E : 0xBB344C);
    }

    private static Color Hex(int rgb) { return Color.FromArgb(unchecked((int)0xFF000000) | rgb); }

    internal static Color Blend(Color a, Color b, int percent)
    {
        return Color.FromArgb((a.R * (100-percent) + b.R * percent) / 100,
            (a.G * (100-percent) + b.G * percent) / 100, (a.B * (100-percent) + b.B * percent) / 100);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);

    private static void TitleBarCreated(object sender, EventArgs e)
    {
        ApplyTitleBar((Form)sender);
    }

    private static void ApplyTitleBar(Form window)
    {
        int dark = window.BackColor.GetBrightness() < 0.5f ? 1 : 0;
        if (DwmSetWindowAttribute(window.Handle, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(window.Handle, 19, ref dark, sizeof(int));
    }

    internal void Apply(Control control)
    {
        var window = control as Form;
        if (window != null)
        {
            window.HandleCreated -= TitleBarCreated;
            window.HandleCreated += TitleBarCreated;
        }
        string role = control.Tag as string;
        if (control is Form || role == "canvas") control.BackColor = Canvas;
        else if (role == "rail") control.BackColor = Rail;
        else if (role == "input") control.BackColor = Input;
        else if (role == "divider") control.BackColor = Border;
        else if (role == "hero") control.BackColor = Blend(Surface, Accent, Dark ? 7 : 5);
        else if (control is Panel) control.BackColor = Surface;
        if (window != null && window.IsHandleCreated) ApplyTitleBar(window);
        if (role != "tone")
            control.ForeColor = role == "muted" ? Muted : role == "accent" ? Accent : Ink;

        var card = control as Sheet;
        if (card != null) card.Palette = this;
        var chip = control as FlowButton;
        if (chip != null) chip.Palette = this;
        var tile = control as GameTile;
        if (tile != null) tile.Palette = this;
        var toggle = control as SettingToggle;
        if (toggle != null) toggle.Palette = this;
        var picker = control as PresetPicker;
        if (picker != null) picker.Palette = this;
        var check = control as CheckBox;
        if (check != null && tile == null && toggle == null)
        {
            check.UseVisualStyleBackColor = false;
            check.FlatStyle = FlatStyle.Flat;
            check.FlatAppearance.CheckedBackColor = Selected;
            check.FlatAppearance.MouseOverBackColor = Input;
        }
        foreach (Control child in control.Controls) Apply(child);
        control.Invalidate();
    }

    internal static WindowTheme Load()
    {
        try { return new WindowTheme(!File.Exists(Preference) || File.ReadAllText(Preference).Trim() != "light"); }
        catch (IOException) { return new WindowTheme(true); }
        catch (UnauthorizedAccessException) { return new WindowTheme(true); }
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Preference));
        File.WriteAllText(Preference, Dark ? "dark" : "light");
    }
}

// Retain the native check box semantics for Tab, Space and accessibility.
internal sealed class SettingToggle : CheckBox
{
    internal WindowTheme Palette;
    private bool hot;
    internal SettingToggle()
    {
        AutoSize = false;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        UseMnemonic = false;
    }

    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var t = Palette;
        if (t == null || Parent == null) return;
        var g = e.Graphics;
        int u = (int)Math.Round(10 * g.DpiX / 96);
        g.Clear(Parent.BackColor);
        Color bg = Enabled && hot ? t.Input : t.Surface;
        Art.Round(g, ClientRectangle, u, bg, Focused && ShowFocusCues ? t.Accent : bg);
        int h = 26*u/10, w = 5*u, pad = 3*u/10;
        var track = new Rectangle(Width - w - u, (Height - h)/2, w, h);
        var fill = Checked ? t.Primary : WindowTheme.Blend(t.Input, t.Muted, 38);
        if (!Enabled) fill = WindowTheme.Blend(t.Surface, fill, 42);
        Art.Round(g, track, h/2, fill, fill);
        var knob = Checked && t.Dark ? t.Rail : Color.White;
        using (var brush = new SolidBrush(Enabled ? knob : WindowTheme.Blend(t.Surface,knob,60)))
            g.FillEllipse(brush, Checked ? track.Right-h+pad : track.Left+pad, track.Top+pad, h-2*pad,h-2*pad);
        Art.Text(g, Text, Font, new Rectangle(u, 0, track.Left-2*u, Height), Enabled ? t.Ink : t.Muted);
    }
}

internal sealed class PresetPicker : ComboBox
{
    internal WindowTheme Palette;

    internal PresetPicker()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
        DrawMode = DrawMode.OwnerDrawFixed;
        DropDownStyle = ComboBoxStyle.DropDownList;
        FlatStyle = FlatStyle.Flat;
        Tag = "input";
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        ItemHeight = Font.Height + Math.Max(12, Font.Height * 2 / 3);
    }

    // Keep native keyboard navigation and the drop-down list. Paint the closed field
    // with the same border, background and chevron in the window and in print previews.
    protected override void OnPaint(PaintEventArgs e)
    {
        if (Palette == null || Parent == null) return;
        var g = e.Graphics;
        int u = (int)Math.Round(10*g.DpiX/96);
        g.Clear(Parent.BackColor);
        Art.Round(g, ClientRectangle, u, Palette.Input, Focused ? Palette.Accent : Palette.Border);
        string value = SelectedIndex < 0 ? "Нет вариантов" : GetItemText(SelectedItem);
        Color ink = Enabled && SelectedIndex >= 0 ? Palette.Ink : Palette.Muted;
        Art.Text(g, value, Font, new Rectangle(u,0,Math.Max(1,Width-5*u),Height), ink);
        using (var pen = new Pen(Palette.Muted, u/6f))
            g.DrawLines(pen, new[] { new Point(Width-25*u/10,Height/2-u/5),
                new Point(Width-2*u,Height/2+3*u/10), new Point(Width-15*u/10,Height/2-u/5) });
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (Palette == null || e.Index < 0) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var fill = new SolidBrush(selected ? Palette.Selected : Palette.Input))
            e.Graphics.FillRectangle(fill, e.Bounds);
        Art.Text(e.Graphics, GetItemText(Items[e.Index]), Font, Rectangle.Inflate(e.Bounds, -7, 0),
            !Enabled ? Palette.Muted : selected ? Palette.Accent : Palette.Ink);
        if (ShowFocusCues) e.DrawFocusRectangle();
    }
}

internal static class Art
{
    internal static void Round(Graphics g, Rectangle r, int radius, Color fill, Color border)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int d = Math.Max(2, Math.Min(radius * 2, Math.Min(r.Width, r.Height)-1));
        using (var path = new GraphicsPath())
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(border))
        {
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right-d-1, r.Top, d, d, 270, 90);
            path.AddArc(r.Right-d-1, r.Bottom-d-1, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom-d-1, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }
    }

    internal static void Text(Graphics g, string value, Font font, Rectangle rect, Color color, bool center = false)
    {
        TextRenderer.DrawText(g, value, font, rect, color, TextFormatFlags.NoPrefix | TextFormatFlags.VerticalCenter |
            TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding |
            (center ? TextFormatFlags.HorizontalCenter : TextFormatFlags.Left));
    }

    internal static void Logo(Graphics g, int size, bool showDot = true)
    {
        var state = g.Save();
        g.ScaleTransform(size / 40f, size / 40f);
        var blue = Color.FromArgb(52, 98, 222);
        Round(g, new Rectangle(0, 0, 40, 40), 12, blue, blue);
        using (var stroke = new Pen(Color.White, 4.3f))
        {
            stroke.StartCap = stroke.EndCap = LineCap.Round;
            stroke.LineJoin = LineJoin.Round;
            g.DrawLines(stroke, new[] { new Point(11, 11), new Point(29, 11),
                new Point(11, 29), new Point(22, 29) });
        }
        if (showDot)
        {
            using (var dot = new SolidBrush(Color.FromArgb(119, 251, 215)))
                g.FillEllipse(dot, 26, 25, 7, 7);
        }
        g.Restore(state);
    }
}

internal sealed class Sheet : Panel
{
    internal WindowTheme Palette;
    internal double Progress;
    internal Sheet() { DoubleBuffered = true; }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (Palette == null || Parent == null) return;
        Graphics g = e.Graphics;
        g.Clear(Parent.BackColor);
        float s = g.DpiX / 96f;
        bool hero = (string)Tag == "hero";
        if ((string)Tag == "input")
        {
            Art.Round(g, ClientRectangle, (int)(10*s), BackColor, ContainsFocus ?
                WindowTheme.Blend(Palette.Border, Palette.Accent, 65) : Palette.Border);
            return;
        }
        Art.Round(g, ClientRectangle, (int)(15*s), BackColor, hero ?
            WindowTheme.Blend(BackColor, Palette.Accent, 24) : Palette.Border);
        if (!hero) return;
        // Static arcs around the action. No animation or background timer.
        for (int i = 0; i < 7; i++)
        {
            float radius = (132 + i*11)*s;
            using (var pen = new Pen(Color.FromArgb(38 - i*4, Palette.Accent), s))
                g.DrawArc(pen, Width - 62*s - radius, Height*0.5f - radius,
                    2*radius, 2*radius, 145, 70);
        }
        if (Progress > 0)
        {
            var track = new Rectangle((int)(24*s), Height-(int)(15*s), (int)(459*s), (int)(5*s));
            Art.Round(g, track, track.Height/2, Palette.Border, Palette.Border);
            track.Width = Math.Max(track.Height, (int)(track.Width*Progress));
            Art.Round(g, track, track.Height/2, Palette.Primary, Palette.Primary);
        }
    }
}

internal class FlowButton : Button
{
    internal WindowTheme Palette;
    internal string Glyph;
    private bool hot, pressed;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys key = keyData & Keys.KeyCode;
        if (key == Keys.Enter || key == Keys.Space) return true;
        return base.ProcessCmdKey(ref msg, keyData);
    }

    internal FlowButton()
    {
        Cursor = Cursors.Hand;
        UseMnemonic = false;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        DoubleBuffered = true;
    }

    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { pressed = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var t = Palette;
        if (t == null) return;
        Graphics g = e.Graphics;
        int unit = (int)Math.Round(10 * g.DpiX / 96);
        string role = Tag as string;
        bool nav = role == "nav" || role == "selected";
        bool send = role == "send";
        bool primary = role == "primary" || send;
        bool danger = role == "stop";
        bool link = role == "link";
        bool chosen = role == "selected" || role == "current";
        Color bg = Parent.BackColor;
        Color fg = chosen || link ? t.Accent : danger ? t.Error : nav ? t.Muted : t.Ink;
        Color fill = primary ? t.Primary : danger ? WindowTheme.Blend(t.Surface, t.Error, 10) :
            chosen ? t.Selected : nav || link ? bg : t.Surface;
        if (primary) fg = t.Dark ? t.Rail : Color.White;
        if (hot && Enabled) fill = WindowTheme.Blend(fill, fg, pressed ? 19 : 9);
        if (!Enabled) { fill = primary ? t.Selected : bg; fg = WindowTheme.Blend(bg, t.Muted, 86); }
        if (send && Enabled)
        {
            fill = WindowTheme.Blend(t.Primary, t.Dark ? t.Selected : t.Rail, hot ? (pressed ? 25 : 0) : 10);
        }
        g.Clear(bg);
        Art.Round(g, ClientRectangle, unit, fill, Focused && ShowFocusCues ? t.Accent :
            primary || chosen || nav || link ? fill : danger ? WindowTheme.Blend(fill,t.Error,36) : t.Border);
        int x = nav ? unit * 3 / 2 : 0;
        if (send && Text == "Отправить")
        {
            int width = TextRenderer.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
            x = (Width - width - 3*unit)/2;
            var state = g.Save();
            g.TranslateTransform(x, Height/2f-unit);
            g.ScaleTransform(unit/10f, unit/10f);
            using (var plane = new Pen(fg, 1.65f) { LineJoin = LineJoin.Round, EndCap = LineCap.Round })
            {
                g.DrawPolygon(plane, new Point[] { new Point(1,8),new Point(19,1),new Point(12,19),new Point(9,11) });
                g.DrawLine(plane,9,11,18,2);
            }
            g.Restore(state);
            x += 3*unit;
        }
        if (!string.IsNullOrEmpty(Glyph))
        {
            if (!nav) x = Math.Max(unit, (Width - TextRenderer.MeasureText(g, Text, Font).Width - unit*2) / 2);
            using (var symbol = new Font("Segoe MDL2 Assets", nav ? 13 : 11))
                Art.Text(g, Glyph, symbol, new Rectangle(x, 0, 2*unit, Height), fg, true);
            x += nav ? 3*unit : 5*unit/2;
        }
        Art.Text(g, Text, Font, new Rectangle(x, 0, Width-x, Height), fg, x == 0);
    }
}

internal sealed class GameTile : CheckBox
{
    internal WindowTheme Palette;
    internal string Caption;
    internal bool Pending;
    private bool hot;
    internal GameTile()
    {
        Cursor = Cursors.Hand;
        AutoSize = false;
        DoubleBuffered = true;
    }

    protected override void OnMouseEnter(EventArgs e) { hot = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hot = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnPaint(PaintEventArgs e)
    {
        var t = Palette;
        if (t == null) return;
        Graphics g = e.Graphics;
        int u = (int)Math.Round(10 * g.DpiX / 96);
        Color fill = Checked ? t.Selected : t.Input;
        Color line = Pending ? t.Warning : Checked ? WindowTheme.Blend(fill, t.Accent, 45) : t.Border;
        g.Clear(Parent.BackColor);
        Art.Round(g, ClientRectangle, u, fill, (hot && Enabled) || (Focused && ShowFocusCues) ? t.Accent : line);
        var box = new Rectangle(3*u/2, Height/2-u, u*2, u*2);
        Art.Round(g, box, u/2, Checked ? t.Primary : t.Surface, Checked ? t.Primary : t.Muted);
        if (Checked)
        {
            using (var pen = new Pen(t.Dark ? t.Rail : Color.White, u/5f))
                g.DrawLines(pen, new[] { new Point(box.X+u/2, box.Y+u), new Point(box.X+u*9/10, box.Y+u*14/10),
                    new Point(box.X+u*15/10, box.Y+u*6/10) });
        }
        Art.Text(g, Text, Font, new Rectangle(5*u, Height/2-2*u, Width-6*u, 2*u), Enabled ? t.Ink : t.Muted);
        using (var small = new Font("Segoe UI", 9.5f))
            Art.Text(g, Caption, small, new Rectangle(5*u, Height/2, Width-6*u, 2*u), Pending ? t.Warning : t.Muted);
    }
}
