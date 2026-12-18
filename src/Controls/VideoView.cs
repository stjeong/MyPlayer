using System.ComponentModel;
using MyPlayer.Rendering;

namespace MyPlayer;

/// <summary>메인 영역 레이아웃(보기 > 레이아웃).</summary>
internal enum ViewLayout { Video, Audio, Image }

/// <summary>
/// 영상 영역.
/// 레이아웃(<see cref="CurrentLayout"/>)에 따라 영상(비디오), 표지와 제목(오디오), 이미지(이미지) 중 하나를 보여 준다.
/// 각 레이아웃의 내용은 따로 보관되므로 레이아웃을 바꿔도 다른 내용이 지워지지 않는다. 영상이 열려 있으면 자식 <see cref="VideoSurface"/>(DXGI 스왑체인이 붙은 창)를 보여 주고,
/// 영상이 없으면 그것을 숨긴 채 안내 문구를 GDI로 그린다.
/// </summary>
internal sealed class VideoView : Control
{
    private readonly VideoSurface _surface;

    public VideoView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Black;
        ForeColor = Color.Gray;

        Renderer = new D3DRenderer();
        _surface = new VideoSurface(Renderer) { Dock = DockStyle.Fill, Visible = false };
        _surface.MouseClick += (_, e) => { if (!_surface.ClickActivatedWindow) VideoClicked?.Invoke(e); };
        Controls.Add(_surface);
    }

    public D3DRenderer Renderer { get; }

    /// <summary>
    /// 재생 중인 영상 화면을 클릭했을 때. 더블 클릭의 두 번째 클릭은 포함하지 않으므로
    /// 더블 클릭해도 한 번만 발생한다. 창이 비활성일 때 창을 활성화하려고 누른 클릭은 제외한다.
    /// </summary>
    public event Action<MouseEventArgs>? VideoClicked;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string PlaceholderText { get; set; } = "";

    /// <summary>오디오 레이아웃에서 재생 중인 곡이 없을 때 안내 문구.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string AudioPlaceholderText { get; set; } = "";

    /// <summary>이미지 레이아웃에서 열린 이미지가 없을 때 안내 문구.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string ImagePlaceholderText { get; set; } = "";

    private ViewLayout _layout = ViewLayout.Video;
    private bool _videoActive; // 영상이 열려 있음(스왑체인에 그리는 중)

    /// <summary>지금 보여 줄 레이아웃. 영상 출력 창은 비디오 레이아웃에서만 보인다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ViewLayout CurrentLayout
    {
        get => _layout;
        set
        {
            _layout = value;
            _surface.Visible = _layout == ViewLayout.Video && _videoActive;
            Invalidate();
        }
    }

    // 오디오 전용 파일(mp3 등) 재생 중 표시할 표지와 제목
    private Image? _cover;
    private string? _audioTitle;
    private string? _audioSubtitle;

    /// <summary>UI 스레드: 오디오 전용 파일을 열 때 호출. 표지 그림(없으면 음표)과 제목/부제를 보여 준다.</summary>
    public void ShowAudioInfo(byte[]? coverArt, string title, string? subtitle)
    {
        ClearAudioInfo();
        if (coverArt != null)
        {
            try
            {
                using var ms = new MemoryStream(coverArt);
                using var img = Image.FromStream(ms);
                _cover = new Bitmap(img); // 스트림과 분리
            }
            catch
            {
                _cover = null; // 지원하지 않는 그림 형식이면 음표로 대신
            }
        }
        _audioTitle = title;
        _audioSubtitle = subtitle;
        Invalidate();
    }

    private void ClearAudioInfo()
    {
        _cover?.Dispose();
        _cover = null;
        _audioTitle = null;
        _audioSubtitle = null;
    }

    // 이미지 보기: 창에 맞춰 축소(원본보다 키우지 않음, DPI 배율은 반영). 움직이는 GIF는 재생.
    private Image? _image;
    private MemoryStream? _imageStream; // GIF 프레임을 읽으려면 스트림이 살아 있어야 한다.
    private bool _animating;

    /// <summary>UI 스레드: 이미지를 보여 준다. 이미지와 스트림의 소유권을 넘겨받는다.</summary>
    public void ShowImage(Image image, MemoryStream stream)
    {
        ClearImage();
        _image = image;
        _imageStream = stream;
        if (ImageAnimator.CanAnimate(image))
        {
            ImageAnimator.Animate(image, OnImageFrameChanged);
            _animating = true;
        }
        Invalidate();
    }

    /// <summary>UI 스레드: 보여 주던 이미지를 지운다(파일을 지웠을 때).</summary>
    public void CloseImage()
    {
        ClearImage();
        Invalidate();
    }

    private void OnImageFrameChanged(object? sender, EventArgs e)
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(Invalidate);
    }

    private void ClearImage()
    {
        if (_image != null && _animating) ImageAnimator.StopAnimate(_image, OnImageFrameChanged);
        _animating = false;
        _image?.Dispose();
        _image = null;
        _imageStream?.Dispose();
        _imageStream = null;
    }

    private void PaintImage(Graphics g)
    {
        Rectangle area = ClientRectangle;
        if (_image == null || area.Width <= 0 || area.Height <= 0) return;
        if (_animating) ImageAnimator.UpdateFrames(_image);

        int margin = LogicalToDeviceUnits(8);
        area.Inflate(-margin, -margin);
        double dpiScale = DeviceDpi / 96.0;
        double scale = Math.Min(dpiScale, Math.Min(area.Width / (double)_image.Width, area.Height / (double)_image.Height));
        int w = Math.Max(1, (int)Math.Round(_image.Width * scale));
        int h = Math.Max(1, (int)Math.Round(_image.Height * scale));
        var dest = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);

        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        using var attrs = new System.Drawing.Imaging.ImageAttributes();
        attrs.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY); // 가장자리 번짐 방지
        g.DrawImage(_image, dest, 0, 0, _image.Width, _image.Height, GraphicsUnit.Pixel, attrs);
    }

    /// <summary>UI 스레드: 영상을 열 때 호출. 가로세로 비율을 설정하고 출력 표면을 보인다.</summary>
    public void BeginVideo(double aspect)
    {
        Renderer.ClearFrame();
        Renderer.SetAspect(aspect);
        _videoActive = true;
        _surface.Visible = _layout == ViewLayout.Video;
        _surface.Invalidate();
    }

    /// <summary>UI 스레드: 영상/음악을 닫을 때 호출(이미지는 그대로 둔다).</summary>
    public void EndVideo()
    {
        Renderer.ClearFrame();
        _videoActive = false;
        _surface.Visible = false;
        ClearAudioInfo();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        switch (_layout)
        {
            case ViewLayout.Image when _image != null:
                PaintImage(e.Graphics);
                return;
            case ViewLayout.Audio when _audioTitle != null:
                PaintAudioInfo(e.Graphics);
                return;
            case ViewLayout.Video when _surface.Visible:
                return; // 영상 출력 창이 덮고 있음
        }
        string text = _layout switch
        {
            ViewLayout.Audio => AudioPlaceholderText,
            ViewLayout.Image => ImagePlaceholderText,
            _ => PlaceholderText,
        };
        if (!string.IsNullOrEmpty(text))
        {
            TextRenderer.DrawText(e.Graphics, text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }

    private void PaintAudioInfo(Graphics g)
    {
        Rectangle area = ClientRectangle;
        if (area.Width <= 0 || area.Height <= 0) return;
        float scale = DeviceDpi / 96f;
        int gap = (int)(16 * scale);

        using var titleFont = new Font(Font.FontFamily, Font.Size * 1.5f, FontStyle.Bold);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        int titleH = TextRenderer.MeasureText(g, "가", titleFont).Height;
        int subH = _audioSubtitle != null ? TextRenderer.MeasureText(g, "가", Font).Height : 0;
        int textH = titleH + (subH > 0 ? subH + gap / 3 : 0);

        // 표지 크기: 남는 높이의 대부분, 최대 가로/세로 60%
        int maxSide = Math.Max(0, Math.Min((int)(area.Width * 0.6), area.Height - textH - gap * 3));
        Size art;
        if (_cover != null)
        {
            double r = Math.Min(maxSide / (double)_cover.Width, maxSide / (double)_cover.Height);
            art = new Size((int)(_cover.Width * r), (int)(_cover.Height * r));
        }
        else
        {
            int side = Math.Min(maxSide, (int)(160 * scale));
            art = new Size(side, side);
        }

        int top = area.Top + (area.Height - (art.Height + gap + textH)) / 2;
        var artRect = new Rectangle(area.Left + (area.Width - art.Width) / 2, top, art.Width, art.Height);
        if (art.Width > 0 && art.Height > 0)
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            if (_cover != null)
            {
                g.DrawImage(_cover, artRect);
            }
            else
            {
                // 표지가 없으면 둥근 사각형 위에 음표
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var bg = new SolidBrush(Color.FromArgb(40, 40, 48))) g.FillRectangle(bg, artRect);
                using var noteFont = new Font("Segoe UI Symbol", art.Height * 0.45f, GraphicsUnit.Pixel);
                TextRenderer.DrawText(g, "\u266B", noteFont, artRect, Color.FromArgb(150, 150, 170),
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
        }

        var titleRect = new Rectangle(area.Left + gap, artRect.Bottom + gap, area.Width - gap * 2, titleH);
        TextRenderer.DrawText(g, _audioTitle, titleFont, titleRect, Color.Gainsboro, flags);
        if (_audioSubtitle != null)
        {
            var subRect = new Rectangle(titleRect.Left, titleRect.Bottom + gap / 3, titleRect.Width, subH);
            TextRenderer.DrawText(g, _audioSubtitle, Font, subRect, ForeColor, flags);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { ClearAudioInfo(); ClearImage(); }
        base.Dispose(disposing); // 자식(VideoSurface)이 먼저 정리되며 스왑체인을 해제한다.
        if (disposing) Renderer.Dispose();
    }

    /// <summary>스왑체인이 연결되는 창. GDI로는 아무것도 그리지 않는다.</summary>
    private sealed class VideoSurface : Control
    {
        private readonly D3DRenderer _renderer;

        public VideoSurface(D3DRenderer renderer)
        {
            _renderer = renderer;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, false);
            _idleTimer.Tick += (_, _) => HideCursorIfIdle();
        }

        #region 마우스 커서 숨기기

        /// <summary>영상 위에서 마우스가 이만큼 움직이지 않으면 커서를 숨긴다.</summary>
        private const int CursorIdleMs = 7000;

        private readonly System.Windows.Forms.Timer _idleTimer = new() { Interval = 500 };
        private long _lastMoveTicks;
        private Point _lastMovePos = new(int.MinValue, int.MinValue);
        private bool _cursorHidden;
        private static Cursor? _blankCursor;

        /// <summary>
        /// 모든 픽셀이 투명한 커서. Cursor.Hide()는 스레드 전체의 표시 카운터를 바꿔 메뉴 등 다른 창에도 영향을 주므로,
        /// 이 창 위에서만 보이지 않도록 투명 커서를 쓴다.
        /// </summary>
        private static Cursor BlankCursor
        {
            get
            {
                if (_blankCursor != null) return _blankCursor;
                int w = GetSystemMetrics(SM_CXCURSOR), h = GetSystemMetrics(SM_CYCURSOR);
                int bytes = (w + 15) / 16 * 2 * h;
                byte[] and = Enumerable.Repeat((byte)0xFF, bytes).ToArray(), xor = new byte[bytes];
                IntPtr handle = CreateCursor(IntPtr.Zero, 0, 0, w, h, and, xor);
                return _blankCursor = handle != IntPtr.Zero ? new Cursor(handle) : Cursors.Default;
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            // 커서 모양이 바뀌거나 창이 움직일 때도 WM_MOUSEMOVE가 오므로, 위치가 실제로 바뀌었을 때만 움직임으로 본다.
            Point pos = Cursor.Position;
            if (pos == _lastMovePos) return;
            _lastMovePos = pos;
            _lastMoveTicks = Environment.TickCount64;
            ShowCursor();
            _idleTimer.Start();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible)
            {
                _lastMoveTicks = Environment.TickCount64;
                _idleTimer.Start();
            }
            else
            {
                _idleTimer.Stop();
                ShowCursor();
            }
        }

        private void HideCursorIfIdle()
        {
            if (_cursorHidden || Environment.TickCount64 - _lastMoveTicks < CursorIdleMs) return;
            _idleTimer.Stop(); // 다시 움직이면 OnMouseMove에서 시작
            // 커서가 영상 위에 있을 때만(다른 곳에 있으면 그대로 두고, 영상 위로 들어오면 움직임으로 다시 센다)
            if (!Visible || !RectangleToScreen(ClientRectangle).Contains(Cursor.Position)) return;
            _cursorHidden = true;
            Cursor = BlankCursor;
        }

        private void ShowCursor()
        {
            if (!_cursorHidden) return;
            _cursorHidden = false;
            Cursor = Cursors.Default;
        }

        private const int SM_CXCURSOR = 13, SM_CYCURSOR = 14;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetSystemMetrics(int index);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr CreateCursor(IntPtr instance, int hotX, int hotY, int width, int height, byte[] andPlane, byte[] xorPlane);

        #endregion

        private bool _activating; // WM_MOUSEACTIVATE 때 창이 비활성이었음(이번 버튼 누름이 창을 활성화함)

        /// <summary>
        /// 지금 처리 중인 클릭이, 비활성이던 창을 활성화한 클릭인지(마우스 버튼을 누를 때 정해진다).
        /// 다른 프로그램을 쓰다가 창을 클릭해 돌아올 때 재생/일시정지가 바뀌지 않게 하는 데 쓴다.
        /// </summary>
        public bool ClickActivatedWindow { get; private set; }

        protected override void WndProc(ref Message m)
        {
            const int WM_MOUSEACTIVATE = 0x0021;
            // 버튼을 누른 순간(아직 활성화 전)에 최상위 창이 앞에 있는지 본다. MouseDown 때는 이미 활성화된 뒤다.
            if (m.Msg == WM_MOUSEACTIVATE)
                _activating = GetForegroundWindow() != GetAncestor(Handle, GA_ROOT);
            base.WndProc(ref m);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            ClickActivatedWindow = _activating;
            _activating = false;
            base.OnMouseDown(e);
        }

        private const uint GA_ROOT = 2;

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            _renderer.SetDpi(DeviceDpi);
            _renderer.AttachWindow(Handle, ClientSize.Width, ClientSize.Height);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            _renderer.SetDpi(DeviceDpi);
            _renderer.Render(); // 일시정지 중에도 오버레이 글자 크기를 새 DPI로
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _idleTimer.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            _renderer.DetachWindow();
            base.OnHandleDestroyed(e);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (!IsHandleCreated) return;
            _renderer.Resize(ClientSize.Width, ClientSize.Height);
            _renderer.Render(); // 일시정지 중에도 새 크기로 다시 그림
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            _renderer.Render();
        }
    }
}
