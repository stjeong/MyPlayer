namespace MyPlayer;

/// <summary>테마 색을 적용할 수 있는 단순한 재생 위치 막대. 크기는 DPI에 따라 계산한다.</summary>
internal sealed class SeekBar : Control
{
    private double _maximum;
    private double _value;
    private bool _dragging;
    private double _dragValue;

    public SeekBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        TabStop = false;
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color TrackColor { get; set; } = Color.FromArgb(200, 200, 200);
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color FillColor { get; set; } = Color.FromArgb(0, 120, 215);
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Color ThumbColor { get; set; } = Color.FromArgb(0, 90, 170);

    /// <summary>사용자가 위치를 선택했을 때(마우스를 놓을 때) 발생.</summary>
    public event Action<double>? SeekRequested;

    /// <summary>끄는 동안 값이 바뀔 때마다 발생(볼륨처럼 즉시 반영할 때 사용).</summary>
    public event Action<double>? ValueDragging;

    /// <summary>선호 너비(논리 픽셀, 96 DPI 기준).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int PreferredLogicalWidth { get; set; } = 100;

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public double Maximum
    {
        get => _maximum;
        set { _maximum = Math.Max(0, value); Invalidate(); }
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public double Value
    {
        get => _dragging ? _dragValue : _value;
        set
        {
            _value = Math.Clamp(value, 0, _maximum);
            if (!_dragging) Invalidate();
        }
    }

    public bool IsDragging => _dragging;

    private int Scaled(int logical) => LogicalToDeviceUnits(logical);

    public override Size GetPreferredSize(Size proposedSize) => new(Scaled(PreferredLogicalWidth), Scaled(24));

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        // 크기가 DPI로 계산되므로 부모 레이아웃을 다시 잡는다.
        Parent?.PerformLayout(this, nameof(Height));
        Invalidate();
    }

    private int TrackLeft => Scaled(8);
    private int TrackWidth => Math.Max(1, ClientSize.Width - Scaled(16));

    private double ValueFromX(int x)
    {
        if (_maximum <= 0) return 0;
        double ratio = (x - TrackLeft) / (double)TrackWidth;
        return Math.Clamp(ratio, 0, 1) * _maximum;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _maximum <= 0) return;
        _dragging = true;
        _dragValue = ValueFromX(e.X);
        Capture = true;
        Invalidate();
        ValueDragging?.Invoke(_dragValue);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging) return;
        _dragValue = ValueFromX(e.X);
        Invalidate();
        ValueDragging?.Invoke(_dragValue);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (!_dragging) return;
        _dragging = false;
        Capture = false;
        _value = ValueFromX(e.X);
        Invalidate();
        SeekRequested?.Invoke(_value);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_dragging && !Capture) { _dragging = false; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

        int trackH = Math.Max(2, Scaled(4));
        int y = (ClientSize.Height - trackH) / 2;
        var track = new Rectangle(TrackLeft, y, TrackWidth, trackH);
        using (var b = new SolidBrush(TrackColor)) g.FillRectangle(b, track);

        double ratio = _maximum > 0 ? Value / _maximum : 0;
        int fillW = (int)Math.Round(track.Width * ratio);
        using (var b = new SolidBrush(FillColor)) g.FillRectangle(b, track with { Width = fillW });

        if (_maximum > 0)
        {
            int d = Scaled(12);
            var thumb = new Rectangle(track.Left + fillW - d / 2, (ClientSize.Height - d) / 2, d, d);
            using var b = new SolidBrush(ThumbColor);
            g.FillEllipse(b, thumb);
        }
    }
}
