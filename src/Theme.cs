using System.Runtime.InteropServices;

namespace MyPlayer;

internal sealed record Palette(
    Color Back,       // 창/패널 배경
    Color Surface,    // 메뉴/상태바/버튼 배경
    Color Hover,      // 메뉴/버튼 강조
    Color Fore,       // 기본 글자
    Color SubtleFore, // 보조 글자
    Color Border,
    Color Accent,
    Color Track);

/// <summary>라이트/다크 테마를 폼 전체(메뉴, 상태바, 버튼, 사용자 컨트롤, 제목 표시줄)에 적용한다.</summary>
internal static class Theme
{
    public static readonly Palette Light = new(
        Back: SystemColors.Control,
        Surface: Color.FromArgb(245, 245, 245),
        Hover: Color.FromArgb(220, 232, 247),
        Fore: Color.FromArgb(30, 30, 30),
        SubtleFore: Color.FromArgb(100, 100, 100),
        Border: Color.FromArgb(200, 200, 200),
        Accent: Color.FromArgb(0, 120, 215),
        Track: Color.FromArgb(200, 200, 200));

    public static readonly Palette Dark = new(
        Back: Color.FromArgb(32, 32, 32),
        Surface: Color.FromArgb(43, 43, 43),
        Hover: Color.FromArgb(62, 62, 66),
        Fore: Color.FromArgb(235, 235, 235),
        SubtleFore: Color.FromArgb(160, 160, 160),
        Border: Color.FromArgb(70, 70, 70),
        Accent: Color.FromArgb(76, 160, 255),
        Track: Color.FromArgb(80, 80, 80));

    public static Palette Get(bool dark) => dark ? Dark : Light;

    public static void Apply(Form form, bool dark)
    {
        Palette p = Get(dark);
        form.BackColor = p.Back;
        form.ForeColor = p.Fore;
        ApplyTitleBar(form, dark);
        foreach (Control c in form.Controls) ApplyControl(c, p, dark);
    }

    private static void ApplyControl(Control c, Palette p, bool dark)
    {
        switch (c)
        {
            case VideoView:
                // 영상 영역은 테마와 관계없이 검정 배경
                break;
            case ToolStrip ts:
                ts.Renderer = new ThemedRenderer(p);
                ts.BackColor = p.Surface;
                ts.ForeColor = p.Fore;
                foreach (ToolStripItem item in ts.Items) ApplyItem(item, p);
                break;
            case SeekBar sb:
                sb.BackColor = p.Back;
                sb.TrackColor = p.Track;
                sb.FillColor = p.Accent;
                sb.ThumbColor = p.Accent;
                sb.Invalidate();
                break;
            case ProgressBar pb when dark:
                // 비주얼 스타일의 진행 막대는 색을 바꿀 수 없어, 다크에서는 스타일을 끄고 테마 색으로 그린다.
                pb.BackColor = p.Track;
                pb.ForeColor = p.Accent;
                if (pb.IsHandleCreated) SetWindowTheme(pb.Handle, "", "");
                else pb.HandleCreated += (_, _) => SetWindowTheme(pb.Handle, "", "");
                break;
            case RangeBar rb:
                rb.BackColor = p.Back;
                rb.TrackColor = p.Track;
                rb.Invalidate();
                break;
            case Button b:
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = p.Surface;
                b.ForeColor = p.Fore;
                b.FlatAppearance.BorderColor = p.Border;
                b.FlatAppearance.MouseOverBackColor = p.Hover;
                b.FlatAppearance.MouseDownBackColor = p.Border;
                b.UseVisualStyleBackColor = false;
                break;
            case CheckBox cb:
                cb.FlatStyle = dark ? FlatStyle.Flat : FlatStyle.Standard;
                cb.BackColor = p.Back;
                cb.ForeColor = p.Fore;
                break;
            case ListView lv:
                ListViewTheming.Apply(lv, p, dark);
                break;
            case Label l:
                l.BackColor = Color.Transparent;
                l.ForeColor = l.Tag as string == "subtle" ? p.SubtleFore : p.Fore;
                break;
            default:
                c.BackColor = p.Back;
                c.ForeColor = p.Fore;
                break;
        }

        if (c is not ToolStrip)
            foreach (Control child in c.Controls) ApplyControl(child, p, dark);
    }

    /// <summary>나중에 만든 메뉴 항목(동적 하위 메뉴 등)에 테마 색을 입힌다.</summary>
    public static void ApplyItem(ToolStripItem item, bool dark) => ApplyItem(item, Get(dark));

    private static void ApplyItem(ToolStripItem item, Palette p)
    {
        item.ForeColor = item.Tag as string == "subtle" ? p.SubtleFore : p.Fore;
        if (item is ToolStripMenuItem mi)
        {
            mi.DropDown.BackColor = p.Surface;
            foreach (ToolStripItem child in mi.DropDownItems) ApplyItem(child, p);
        }
    }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Windows 10 1809+/11에서 제목 표시줄도 어둡게.</summary>
    public static void ApplyTitleBar(Form form, bool dark)
    {
        if (!form.IsHandleCreated) return;
        int value = dark ? 1 : 0;
        if (DwmSetWindowAttribute(form.Handle, 20, ref value, sizeof(int)) != 0)
            DwmSetWindowAttribute(form.Handle, 19, ref value, sizeof(int)); // 구버전 Windows 10
    }

    private sealed class ThemedRenderer : ToolStripProfessionalRenderer
    {
        private readonly Palette _p;

        public ThemedRenderer(Palette p) : base(new ThemedColors(p))
        {
            _p = p;
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? _p.SubtleFore
                        : e.Item.Tag as string == "subtle" ? _p.SubtleFore
                        : _p.Fore;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = _p.Fore;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // 체크 표시를 테마 색으로 직접 그린다.
            Graphics g = e.Graphics;
            Rectangle r = e.ImageRectangle;
            using (var b = new SolidBrush(_p.Hover)) g.FillRectangle(b, r);
            if (e.Item.Tag as string == "radio")
            {
                // 라디오 버튼처럼 바깥 원 + 안쪽 점
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float d = Math.Min(r.Width, r.Height) * 0.62f;
                var outer = new RectangleF(r.Left + (r.Width - d) / 2f, r.Top + (r.Height - d) / 2f, d, d);
                using (var ring = new Pen(_p.Fore, Math.Max(1f, d / 9f))) g.DrawEllipse(ring, outer);
                float dot = d * 0.5f;
                using (var fill = new SolidBrush(_p.Fore))
                    g.FillEllipse(fill, outer.Left + (d - dot) / 2f, outer.Top + (d - dot) / 2f, dot, dot);
                return;
            }
            using var pen = new Pen(_p.Fore, Math.Max(1.5f, r.Height / 8f));
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.DrawLines(pen, new[]
            {
                new PointF(r.Left + r.Width * 0.22f, r.Top + r.Height * 0.52f),
                new PointF(r.Left + r.Width * 0.42f, r.Top + r.Height * 0.72f),
                new PointF(r.Left + r.Width * 0.78f, r.Top + r.Height * 0.30f),
            });
        }
    }

    private sealed class ThemedColors : ProfessionalColorTable
    {
        private readonly Palette _p;
        public ThemedColors(Palette p) { _p = p; UseSystemColors = false; }

        public override Color MenuStripGradientBegin => _p.Surface;
        public override Color MenuStripGradientEnd => _p.Surface;
        public override Color StatusStripGradientBegin => _p.Surface;
        public override Color StatusStripGradientEnd => _p.Surface;
        public override Color ToolStripDropDownBackground => _p.Surface;
        public override Color ImageMarginGradientBegin => _p.Surface;
        public override Color ImageMarginGradientMiddle => _p.Surface;
        public override Color ImageMarginGradientEnd => _p.Surface;
        public override Color MenuBorder => _p.Border;
        public override Color MenuItemBorder => _p.Hover;
        public override Color MenuItemSelected => _p.Hover;
        public override Color MenuItemSelectedGradientBegin => _p.Hover;
        public override Color MenuItemSelectedGradientEnd => _p.Hover;
        public override Color MenuItemPressedGradientBegin => _p.Hover;
        public override Color MenuItemPressedGradientMiddle => _p.Hover;
        public override Color MenuItemPressedGradientEnd => _p.Hover;
        public override Color SeparatorDark => _p.Border;
        public override Color SeparatorLight => _p.Border;
        public override Color CheckBackground => _p.Hover;
        public override Color CheckSelectedBackground => _p.Hover;
        public override Color CheckPressedBackground => _p.Hover;
        public override Color ButtonSelectedBorder => _p.Hover;
        public override Color ToolStripBorder => _p.Surface;
    }
}
