namespace MyPlayer;

/// <summary>
/// 오른쪽에 도킹된 패널(재생 목록, 최근 이미지 목록)의 왼쪽 경계에 붙는 분할 막대.
/// 끌면 그 패널의 너비를 바로 바꾼다. WinForms Splitter는 크기를 바꿀 대상을 위치로 찾아서,
/// 같은 자리에 도킹된 패널이 둘이면 엉뚱한 패널을 고를 수 있으므로 대상을 직접 지정한다.
/// </summary>
internal sealed class PanelSplitter : Control
{
    private readonly Control _target;
    private int _dragStartX;      // 끌기 시작한 화면 X
    private int _dragStartWidth;  // 그때 패널 너비
    private bool _dragging;

    /// <summary>패널 최소 너비(장치 픽셀)</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MinTargetWidth { get; set; } = 100;

    /// <summary>나머지(왼쪽 보기 영역) 최소 너비(장치 픽셀)</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int MinRemainingWidth { get; set; } = 100;

    /// <summary>끌기를 마쳤을 때(너비가 바뀐 경우).</summary>
    public event Action? SplitterMoved;

    public PanelSplitter(Control target)
    {
        _target = target;
        Dock = DockStyle.Right;
        Cursor = Cursors.VSplit;
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _dragging = true;
        _dragStartX = Cursor.Position.X;
        _dragStartWidth = _target.Width;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || Parent == null) return;
        // 막대를 왼쪽으로 끌면 패널이 넓어진다.
        int max = Math.Max(MinTargetWidth, Parent.ClientSize.Width - Width - MinRemainingWidth);
        int width = Math.Clamp(_dragStartWidth - (Cursor.Position.X - _dragStartX), MinTargetWidth, max);
        if (width != _target.Width)
        {
            _target.Width = width;
            Parent.Update(); // 끄는 동안 바로 다시 그린다
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        EndDrag();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        EndDrag(); // Alt+Tab 등으로 캡처를 잃어도 끝낸다
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        if (_target.Width != _dragStartWidth) SplitterMoved?.Invoke();
    }
}
