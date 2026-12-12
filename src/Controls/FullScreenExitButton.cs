using System.Drawing.Drawing2D;

namespace MyPlayer;

/// <summary>
/// 전체 화면에서 마우스를 화면 맨 위로 가져가면 잠깐 뜨는 동그란 'X' 버튼(누르면 전체 화면 해제).
/// 영상은 DXGI 스왑체인 창에 그려지므로 그 위에 컨트롤을 겹치지 않고, 메인 창이 소유한 작은 최상위 창으로 띄운다.
/// 포커스를 가져가지 않으므로 떠 있는 동안에도 키보드는 메인 창이 그대로 받는다.
/// </summary>
internal sealed class FullScreenExitButton : Form
{
    private const int LogicalSize = 44;
    private const int LogicalTopMargin = 14;

    private bool _hot;

    public FullScreenExitButton()
    {
        AutoScaleMode = AutoScaleMode.None; // 크기는 띄울 때마다 메인 창의 DPI로 직접 정한다
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(32, 32, 32);
        Opacity = 0.85;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        SetStyle(ControlStyles.ResizeRedraw, true);
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int WS_EX_NOACTIVATE = 0x08000000, WS_EX_TOOLWINDOW = 0x00000080;
            CreateParams cp = base.CreateParams;
            cp.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    /// <summary>화면(전체 화면인 메인 창의 영역) 위쪽 가운데에 띄운다. dpi는 메인 창의 DPI.</summary>
    public void ShowAt(Form owner, Rectangle screenBounds, int dpi)
    {
        int size = LogicalSize * dpi / 96;
        var bounds = new Rectangle(screenBounds.Left + (screenBounds.Width - size) / 2,
            screenBounds.Top + LogicalTopMargin * dpi / 96, size, size);
        if (Bounds != bounds) Bounds = bounds;
        if (!Visible) Show(owner);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        // 창 모양을 원으로(DPI가 바뀌어 크기가 달라져도 다시 만든다).
        using var path = new GraphicsPath();
        path.AddEllipse(0, 0, Width, Height);
        Region?.Dispose();
        Region = new Region(path);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hot = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hot = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(_hot ? Color.FromArgb(70, 70, 70) : BackColor);

        // 'X': 지름의 1/3 길이의 두 대각선
        float c = Width / 2f, r = Width / 6f;
        using var pen = new Pen(Color.White, Math.Max(1.5f, Width / 18f)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(pen, c - r, c - r, c + r, c + r);
        g.DrawLine(pen, c - r, c + r, c + r, c - r);
    }
}
