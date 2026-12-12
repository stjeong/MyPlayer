namespace MyPlayer;

/// <summary>
/// 전체 화면에서 마우스를 화면 맨 아래로 내리면 재생 컨트롤 막대를 아래에서 밀어 올려 보여 주는 창.
/// 영상은 DXGI 스왑체인 창에 그려지므로 그 위에 컨트롤을 겹치지 않고, 메인 창이 소유한 최상위 창에 막대를 옮겨 담는다.
/// 창을 화면 아래쪽에 붙인 채 높이를 조금씩 키우고 막대는 창의 위쪽에 붙여 두므로, 막대가 아래에서 올라오는 것처럼 보인다.
/// 포커스를 가져가지 않으므로 키보드는 메인 창이 그대로 받는다.
/// </summary>
internal sealed class FullScreenBarHost : Form
{
    private const int Steps = 8; // 다 올라오는 데 걸리는 타이머 횟수(약 120ms)

    private readonly System.Windows.Forms.Timer _anim = new() { Interval = 15 };
    private Rectangle _screen;
    private int _fullHeight;

    public FullScreenBarHost()
    {
        AutoScaleMode = AutoScaleMode.None; // 담긴 막대는 메인 창에서 이미 현재 DPI로 배치돼 있다
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        _anim.Tick += (_, _) => Step();
    }

    /// <summary>올라와 있거나 올라오는 중인지(내려가는 중이면 false).</summary>
    public bool Raised { get; private set; }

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

    /// <summary>화면 아래쪽에서 fullHeight 높이까지 밀어 올린다.</summary>
    public void Raise(Form owner, Rectangle screenBounds, int fullHeight)
    {
        _screen = screenBounds;
        _fullHeight = Math.Max(1, fullHeight);
        Raised = true;
        if (!Visible)
        {
            Bounds = new Rectangle(_screen.Left, _screen.Bottom - 1, _screen.Width, 1);
            Show(owner);
        }
        _anim.Start();
    }

    /// <summary>아래로 밀어 내린 뒤 숨긴다.</summary>
    public void Lower()
    {
        if (!Visible) return;
        Raised = false;
        _anim.Start();
    }

    /// <summary>애니메이션 없이 바로 숨긴다(전체 화면 해제).</summary>
    public void HideNow()
    {
        _anim.Stop();
        Raised = false;
        Hide();
    }

    private void Step()
    {
        int step = Math.Max(1, (_fullHeight + Steps - 1) / Steps);
        int height = Raised ? Math.Min(_fullHeight, Height + step) : Height - step;
        if (height <= 0)
        {
            HideNow();
            return;
        }
        Bounds = new Rectangle(_screen.Left, _screen.Bottom - height, _screen.Width, height);
        if (Raised && height == _fullHeight) _anim.Stop();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _anim.Dispose();
        base.Dispose(disposing);
    }
}
