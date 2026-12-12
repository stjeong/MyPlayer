using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MyPlayer;

/// <summary>
/// ListView(자세히 보기)에 테마를 입힌다. BackColor/ForeColor만으로는 열 머리글, 선택 행 강조, 스크롤 막대가
/// 라이트 테마로 남으므로 다크 테마에서는:
///  - 목록에는 DarkMode_CFD(스크롤 막대), 머리글에는 DarkMode_ItemsView(열 오른쪽 빈 영역) 테마를 적용하고
///  - 머리글과 항목은 직접 그린다(OwnerDraw). 체크박스 목록이면 체크박스도 테마 색으로 그린다.
/// 라이트 테마에서는 기본 그리기로 되돌린다.
/// </summary>
internal static class ListViewTheming
{
    private sealed class State
    {
        public Palette Palette = Theme.Light;
        public bool Dark;
    }

    private static readonly ConditionalWeakTable<ListView, State> States = new();

    // 선택 행: 목록에 포커스가 있을 때 / 없을 때
    private static readonly Color DarkSelectionActive = Color.FromArgb(0, 84, 153);
    private static readonly Color DarkSelectionInactive = Color.FromArgb(62, 62, 66);

    public static void Apply(ListView list, Palette p, bool dark)
    {
        bool first = !States.TryGetValue(list, out State? state);
        state ??= States.GetValue(list, _ => new State());
        state.Palette = p;
        state.Dark = dark;

        if (first)
        {
            list.DrawColumnHeader += OnDrawColumnHeader;
            list.DrawItem += OnDrawItem;
            list.DrawSubItem += OnDrawSubItem;
            list.HandleCreated += (_, _) => ApplyNativeTheme(list);
            // 선택 색이 포커스 여부에 따라 달라지므로 다시 그린다.
            list.GotFocus += (_, _) => { if (list.OwnerDraw) list.Invalidate(); };
            list.LostFocus += (_, _) => { if (list.OwnerDraw) list.Invalidate(); };
        }

        list.BackColor = p.Back;
        list.ForeColor = p.Fore;
        list.OwnerDraw = dark;
        if (list.IsHandleCreated) ApplyNativeTheme(list);
        list.Invalidate();
    }

    private static void ApplyNativeTheme(ListView list)
    {
        if (!States.TryGetValue(list, out State? state)) return;
        // 목록 본체: 스크롤 막대만 어둡게(DarkMode_CFD). DarkMode_Explorer/ItemsView는 빈 영역에 열 구분선을 그린다.
        // null이면 원래(라이트) 테마로 돌아간다.
        SetWindowTheme(list.Handle, state.Dark ? "DarkMode_CFD" : null, null);
        IntPtr header = SendMessage(list.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
        if (header != IntPtr.Zero) SetWindowTheme(header, state.Dark ? "DarkMode_ItemsView" : null, null);
        list.Invalidate();
    }

    private static void OnDrawColumnHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        var list = (ListView)sender!;
        Palette p = States.TryGetValue(list, out State? s) ? s.Palette : Theme.Dark;
        Graphics g = e.Graphics;
        using (var back = new SolidBrush(p.Surface)) g.FillRectangle(back, e.Bounds);
        using (var line = new Pen(p.Border))
        {
            g.DrawLine(line, e.Bounds.Right - 1, e.Bounds.Top + 4, e.Bounds.Right - 1, e.Bounds.Bottom - 5);
            g.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
        }
        int pad = list.LogicalToDeviceUnits(6);
        var text = Rectangle.FromLTRB(e.Bounds.Left + pad, e.Bounds.Top, e.Bounds.Right - pad, e.Bounds.Bottom);
        TextRenderer.DrawText(g, e.Header?.Text ?? "", list.Font, text, p.SubtleFore, TextFlags(e.Header?.TextAlign ?? HorizontalAlignment.Left));
    }

    // 자세히 보기에서는 하위 항목마다 OnDrawSubItem이 그린다.
    private static void OnDrawItem(object? sender, DrawListViewItemEventArgs e) => e.DrawDefault = false;

    private static void OnDrawSubItem(object? sender, DrawListViewSubItemEventArgs e)
    {
        var list = (ListView)sender!;
        if (e.Item == null || e.SubItem == null) return;
        Palette p = States.TryGetValue(list, out State? s) ? s.Palette : Theme.Dark;
        Graphics g = e.Graphics;
        Rectangle bounds = e.Bounds;

        bool selected = e.Item.Selected;
        Color back = selected ? (list.Focused ? DarkSelectionActive : DarkSelectionInactive) : p.Back;
        using (var b = new SolidBrush(back)) g.FillRectangle(b, bounds);

        // 항목 글자색: "없는 파일"처럼 회색으로 지정한 항목은 보조 글자색
        Color fore = e.Item.ForeColor.ToArgb() == SystemColors.GrayText.ToArgb() ? p.SubtleFore : p.Fore;
        int pad = list.LogicalToDeviceUnits(6);
        int left = bounds.Left + pad;

        if (e.ColumnIndex == 0 && list.CheckBoxes)
        {
            // 기본 체크박스 자리(항목 왼쪽)에 그린다. 클릭 판정은 ListView가 그대로 한다.
            int size = list.LogicalToDeviceUnits(13);
            var box = new Rectangle(bounds.Left + list.LogicalToDeviceUnits(3), bounds.Top + (bounds.Height - size) / 2, size, size);
            DrawCheckBox(g, box, e.Item.Checked, p);
            left = box.Right + list.LogicalToDeviceUnits(4);
        }

        var textRect = Rectangle.FromLTRB(left, bounds.Top, bounds.Right - pad, bounds.Bottom);
        HorizontalAlignment align = list.Columns[e.ColumnIndex].TextAlign;
        TextRenderer.DrawText(g, e.SubItem.Text, e.Item.Font ?? list.Font, textRect, fore, TextFlags(align));
    }

    private static void DrawCheckBox(Graphics g, Rectangle box, bool isChecked, Palette p)
    {
        var smoothing = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        if (isChecked)
        {
            using (var fill = new SolidBrush(p.Accent)) g.FillRectangle(fill, box);
            using var pen = new Pen(Color.White, Math.Max(1.5f, box.Height / 7f));
            g.DrawLines(pen, new[]
            {
                new PointF(box.Left + box.Width * 0.22f, box.Top + box.Height * 0.52f),
                new PointF(box.Left + box.Width * 0.42f, box.Top + box.Height * 0.72f),
                new PointF(box.Left + box.Width * 0.78f, box.Top + box.Height * 0.30f),
            });
        }
        else
        {
            using var border = new Pen(p.SubtleFore);
            g.DrawRectangle(border, box.X, box.Y, box.Width - 1, box.Height - 1);
        }
        g.SmoothingMode = smoothing;
    }

    private static TextFormatFlags TextFlags(HorizontalAlignment align) =>
        TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine |
        align switch
        {
            HorizontalAlignment.Right => TextFormatFlags.Right,
            HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
            _ => TextFormatFlags.Left,
        };

    private const int LVM_GETHEADER = 0x101F;

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? subAppName, string? subIdList);
}
