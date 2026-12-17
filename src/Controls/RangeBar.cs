using System.ComponentModel;

namespace MyPlayer;

/// <summary>양쪽 손잡이로 시작과 끝을 정하는 구간 막대. 눈금 위치는 <see cref="SeekBar"/>와 같아 위아래로 놓으면 맞는다.</summary>
internal sealed class RangeBar : Control
{
    private enum Part { None, Start, End }

    private double _maximum, _start, _end;
    private Part _drag;

    public RangeBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color TrackColor { get; set; } = Color.FromArgb(200, 200, 200);

    public double Start => _start;
    public double End => _end;

    /// <summary>구간이 바뀌었을 때(코드로 바꾼 경우 포함).</summary>
    public event Action? RangeChanged;

    /// <summary>사용자가 손잡이를 끌고 있을 때 그 위치. 두 번째 인자: 손을 놓았으면 true.</summary>
    public event Action<double, bool>? HandleMoved;

    public void SetRange(double maximum, double start, double end)
    {
        _maximum = Math.Max(0, maximum);
        _start = Math.Clamp(Math.Min(start, end), 0, _maximum);
        _end = Math.Clamp(Math.Max(start, end), 0, _maximum);
        Invalidate();
        RangeChanged?.Invoke();
    }

    private int Scaled(int logical) => LogicalToDeviceUnits(logical);
    private int TrackLeft => Scaled(8);
    private int TrackWidth => Math.Max(1, ClientSize.Width - Scaled(16));
    private int XOf(double v) => TrackLeft + (_maximum > 0 ? (int)Math.Round(TrackWidth * (v / _maximum)) : 0);

    public override Size GetPreferredSize(Size proposedSize) => new(Scaled(100), Scaled(24));

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Parent?.PerformLayout(this, nameof(Height)); // 크기가 DPI로 계산된다
        Invalidate();
    }

    private void DragTo(int x, bool done)
    {
        double v = Math.Clamp((x - TrackLeft) / (double)TrackWidth, 0, 1) * _maximum;
        if (_drag == Part.Start) _start = v = Math.Min(v, _end);
        else _end = v = Math.Max(v, _start);
        Invalidate();
        RangeChanged?.Invoke();
        HandleMoved?.Invoke(v, done);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _maximum <= 0) return;
        // 가까운 손잡이를 잡는다. 두 손잡이가 겹쳐 있으면 누른 쪽으로 벌릴 수 있는 것을 고른다.
        int toStart = Math.Abs(e.X - XOf(_start)), toEnd = Math.Abs(e.X - XOf(_end));
        _drag = toStart < toEnd || (toStart == toEnd && (e.X < XOf(_start) || _start >= _maximum)) ? Part.Start : Part.End;
        Capture = true;
        DragTo(e.X, done: false);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag != Part.None) DragTo(e.X, done: false);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        // base가 캡처를 풀면 _drag가 지워지므로 먼저 처리한다.
        if (_drag != Part.None) DragTo(e.X, done: true);
        _drag = Part.None;
        Capture = false;
        base.OnMouseUp(e);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) _drag = Part.None;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);

        int trackH = Math.Max(2, Scaled(4));
        using (var b = new SolidBrush(TrackColor))
            g.FillRectangle(b, TrackLeft, (ClientSize.Height - trackH) / 2, TrackWidth, trackH);
        if (_maximum <= 0) return;

        // 삭제할 구간은 빨간색 띠, 양 끝은 세로 손잡이
        int x1 = XOf(_start), x2 = XOf(_end);
        int bandH = Scaled(10), handleW = Scaled(6), handleH = Scaled(18);
        using (var b = new SolidBrush(Color.FromArgb(130, 220, 60, 60)))
            g.FillRectangle(b, x1, (ClientSize.Height - bandH) / 2, Math.Max(1, x2 - x1), bandH);
        using (var b = new SolidBrush(Color.FromArgb(220, 60, 60)))
        {
            foreach (int x in new[] { x1, x2 })
                g.FillRectangle(b, x - handleW / 2, (ClientSize.Height - handleH) / 2, handleW, handleH);
        }
    }
}
