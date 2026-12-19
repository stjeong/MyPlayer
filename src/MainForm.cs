using System.Reflection;
using MyPlayer.Playback;

namespace MyPlayer;

internal sealed class MainForm : Form
{
    // 설정/재생 목록/최근 이미지는 모든 창(Ctrl+N)이 함께 쓴다.
    private readonly AppSettings _settings = PlayerContext.Settings;

    private readonly MenuStrip _menu = new();
    private readonly Dictionary<ThemeMode, ToolStripMenuItem> _themeItems = new();
    private readonly VideoView _video = new();
    private readonly TableLayoutPanel _controlBar;
    private readonly Button _playButton;
    private readonly Button _stopButton;
    private readonly SeekBar _seekBar = new();

    // 구간 삭제 줄(비디오 레이아웃에서 ✂ 버튼으로 켜고 끈다)
    private readonly Button _cutButton;
    private readonly Button _cutStartButton;
    private readonly Button _cutEndButton;
    private readonly RangeBar _cutBar = new();
    private readonly Label _cutLabel;
    private readonly Button _cutSaveButton;
    private bool _cutMode;
    private string? _cutPath;      // 구간을 지정하고 있는 파일
    private long _cutPreviewTicks; // 손잡이를 끄는 동안 마지막으로 화면을 옮긴 시각

    private readonly Playlist _playlist = PlayerContext.Playlist;
    private readonly PlaylistPanel _playlistPanel = new() { Dock = DockStyle.Right, Visible = false };
    private readonly Random _random = new();
    private readonly RecentImages _recentImages = PlayerContext.RecentImages;
    private readonly RecentImagesPanel _imagesPanel = new() { Dock = DockStyle.Right, Visible = false };
    private readonly PanelSplitter _playlistSplitter;
    private readonly PanelSplitter _imagesSplitter;
    private readonly SeekBar _volumeBar = new() { PreferredLogicalWidth = 90, AutoSize = true, Maximum = 100 };
    private readonly Button _muteButton;
    private readonly Label _volumeLabel;
    private readonly Label _timeLabel;
    private readonly StatusStrip _status = new();
    private readonly ToolStripStatusLabel _codecLabel;
    private readonly ToolStripStatusLabel _infoLabel;
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 200 };

    // 작업 표시줄 미리 보기의 이전/재생/다음 버튼
    private readonly TaskbarButtons _taskbarButtons;
    private readonly Stack<string> _playedBefore = new(); // 셔플에서 "이전"으로 돌아갈 곡들

    private MediaEngine? _engine;
    private string? _currentPath;          // 재생 중인 동영상/음악 파일
    private string? _imagePath;            // 보고 있는 이미지 파일
    private string _imageStatus = "";      // 이미지 레이아웃의 상태바 문구
    private ViewLayout _layout = ViewLayout.Video;
    private readonly Dictionary<ViewLayout, ToolStripMenuItem> _layoutItems = new();

    // 전체 화면 전환 전 창 상태
    private bool _fullScreen;
    private Rectangle _restoreBounds;
    private FormWindowState _restoreState;

    // 전체 화면에서 마우스를 화면 맨 위로 가져가면 잠깐 뜨는 'X'(전체 화면 해제) 버튼
    private static readonly TimeSpan ExitButtonDuration = TimeSpan.FromSeconds(5);
    private FullScreenExitButton? _exitButton;
    private System.Windows.Forms.Timer? _exitButtonTimer;
    private DateTime _exitButtonHideAt;

    // 전체 화면에서 마우스를 화면 맨 아래로 내리면 밀려 올라오는 재생 컨트롤 막대
    private static readonly TimeSpan BarLingerDuration = TimeSpan.FromSeconds(2);
    private FullScreenBarHost? _barHost;
    private bool _barFloating;      // 컨트롤 막대가 _barHost로 옮겨져 있음(이미지가 아닌 레이아웃의 전체 화면)
    private int _barChildIndex;     // 메인 창으로 되돌릴 때의 자리(도킹 순서)
    private DateTime _barLowerAt;

    // 파일 > Recent Files: 기억은 50개까지, 메뉴에는 실제로 있는 파일만 25개까지
    private const int RecentFilesShown = 25;
    private readonly ToolStripMenuItem _recentFilesMenu;

    public MainForm(string? fileToOpen)
    {
        _taskbarButtons = new TaskbarButtons(this);
        _taskbarButtons.Clicked += OnTaskbarButton;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        SetTitle(null);
        Icon = AppIcon.Main ?? Icon;
        ClientSize = new Size(960, 600);
        MinimumSize = new Size(420, 300);
        StartPosition = FormStartPosition.CenterScreen;
        AllowDrop = true;

        // ── 메뉴 ──────────────────────────────────────────
        var fileMenu = new ToolStripMenuItem("파일(&F)");
        var openItem = new ToolStripMenuItem("열기(&O)...", null, (_, _) => ShowOpenDialog())
        {
            ShortcutKeys = Keys.Control | Keys.O,
        };
        var newWindowItem = new ToolStripMenuItem("새 창(&N)", null, (_, _) => PlayerContext.Current?.OpenWindow(null, this))
        {
            ShortcutKeys = Keys.Control | Keys.N,
        };
        var exitItem = new ToolStripMenuItem("끝내기(&X)", null, (_, _) => Close());
        _recentFilesMenu = new ToolStripMenuItem("Recent Files");
        fileMenu.DropDownItems.AddRange(new ToolStripItem[] { newWindowItem, openItem, _recentFilesMenu, new ToolStripSeparator(), exitItem });
        // 파일 메뉴를 열 때마다 최근 파일 하위 메뉴를 다시 만든다(다른 창에서 재생한 파일, 지워진 파일 반영).
        fileMenu.DropDownOpening += (_, _) => RebuildRecentFilesMenu();
        RebuildRecentFilesMenu();

        var viewMenu = new ToolStripMenuItem("보기(&V)");
        var themeMenu = new ToolStripMenuItem("테마(&T)");
        foreach ((ThemeMode mode, string text) in new[] { (ThemeMode.Light, "Light(&L)"), (ThemeMode.Dark, "Dark(&D)"), (ThemeMode.Default, "기본(&B)") })
        {
            var item = new ToolStripMenuItem(text, null, (_, _) => SetThemeMode(mode)) { Tag = "radio" };
            if (mode == ThemeMode.Default) item.ToolTipText = "DeskInfo의 다크 테마 설정을 따릅니다";
            _themeItems[mode] = item;
            themeMenu.DropDownItems.Add(item);
        }
        UpdateThemeItems();
        var settingsItem = new ToolStripMenuItem("설정(&S)...", null, (_, _) => ShowSettings());
        var layoutMenu = new ToolStripMenuItem("레이아웃(&L)") { ShortcutKeyDisplayString = "Ctrl+Shift+L" };
        foreach ((ViewLayout layout, string text) in new[] { (ViewLayout.Video, "비디오(&V)"), (ViewLayout.Audio, "오디오(&A)"), (ViewLayout.Image, "이미지(&I)") })
        {
            // Tag "radio": 테마 렌더러가 체크 표시 대신 라디오 버튼 모양(○ 안의 점)을 그린다.
            var item = new ToolStripMenuItem(text, null, (_, _) => SetLayout(layout)) { Tag = "radio" };
            _layoutItems[layout] = item;
            layoutMenu.DropDownItems.Add(item);
        }
        viewMenu.DropDownItems.AddRange(new ToolStripItem[] { layoutMenu, new ToolStripSeparator(), themeMenu, new ToolStripSeparator(), settingsItem });

        var helpMenu = new ToolStripMenuItem("도움말(&H)");
        var updateItem = new ToolStripMenuItem("최신 버전 업데이트(&U)...", null, async (_, _) => await UpdateToLatestAsync());
        var aboutItem = new ToolStripMenuItem("정보(&A)...", null, (_, _) => ShowAbout());
        helpMenu.DropDownItems.AddRange(new ToolStripItem[] { updateItem, new ToolStripSeparator(), aboutItem });

        _menu.Items.AddRange(new ToolStripItem[] { fileMenu, viewMenu, helpMenu });
        MainMenuStrip = _menu;

        // ── 영상 영역 ─────────────────────────────────────
        _video.Dock = DockStyle.Fill;
        _video.PlaceholderText = "파일 > 열기 또는 동영상/음악/이미지 파일을 끌어다 놓으세요";
        _video.AudioPlaceholderText = "재생 중인 음악이 없습니다.\n오른쪽 목록에서 곡을 더블 클릭하거나 음악 파일을 끌어다 놓으세요.";
        _video.ImagePlaceholderText = "열린 이미지가 없습니다.\n오른쪽 목록에서 이미지를 더블 클릭하거나 이미지 파일을 끌어다 놓으세요.";
        // 영상 화면 클릭: 재생/일시정지(재생 버튼과 같은 동작이라 버튼 모양도 함께 바뀐다).
        _video.VideoClicked += e => { if (e.Button == MouseButtons.Left) TogglePlayPause(); };
        // 영상이 아닌 화면(오디오 표지 등)은 기존처럼 더블 클릭으로 재생/일시정지.
        _video.MouseDoubleClick += (_, _) => TogglePlayPause();
        // 비디오 레이아웃의 화면 우클릭(영상이 없을 때도): 오디오 목록의 동영상을 차례로 재생하는 메뉴
        _videoListItem = new ToolStripMenuItem("오디오 목록 재생", null, (_, _) => ToggleVideoList());
        _videoMenu = new ContextMenuStrip();
        _videoMenu.Items.Add(_videoListItem);
        _videoMenu.Opening += (_, _) => UpdateVideoListItem();
        _video.VideoClicked += e => ShowVideoMenu(e);
        _video.MouseClick += (_, e) => ShowVideoMenu(e);

        // ── 재생 컨트롤 막대 ───────────────────────────────
        _playButton = new Button { Text = "▶", AutoSize = true, MinimumSize = new Size(40, 0), Enabled = false, Margin = new Padding(6, 4, 2, 4) };
        _playButton.Click += (_, _) => TogglePlayPause();
        _stopButton = new Button { Text = "■", AutoSize = true, MinimumSize = new Size(40, 0), Enabled = false, Margin = new Padding(2, 4, 4, 4) };
        _stopButton.Click += (_, _) => StopPlayback();
        _seekBar.Dock = DockStyle.Fill;
        _seekBar.Margin = new Padding(2, 4, 2, 4);
        _seekBar.SeekRequested += pos => _engine?.Seek(pos);
        _timeLabel = new Label
        {
            Text = FormatTime(0) + " / " + FormatTime(0),
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(4, 4, 8, 4),
        };

        // 볼륨: 음소거 버튼 + 막대 + 값(위/아래 화살표 키로도 조절)
        _muteButton = new Button { AutoSize = true, MinimumSize = new Size(40, 0), Margin = new Padding(4, 4, 2, 4), TabStop = false };
        // 아이콘 글꼴(Windows 10 이상 기본 포함)로 스피커 모양을 그린다.
        _muteButton.Font = new Font("Segoe MDL2 Assets", Font.SizeInPoints, FontStyle.Regular, GraphicsUnit.Point);
        new ToolTip().SetToolTip(_muteButton, "음소거 (볼륨: ↑/↓ 키)");
        _muteButton.Click += (_, _) => ToggleMute();
        _volumeBar.Margin = new Padding(0, 4, 0, 4);
        _volumeBar.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        _volumeBar.ValueDragging += v => SetVolume((int)Math.Round(v), save: false);
        _volumeBar.SeekRequested += v => SetVolume((int)Math.Round(v), save: true);
        _volumeLabel = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(2, 4, 8, 4),
        };

        _controlBar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 8,
            RowCount = 2,
            Padding = new Padding(0, 2, 0, 2),
        };
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _controlBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _controlBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _controlBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _controlBar.Controls.Add(_playButton, 0, 0);
        _controlBar.Controls.Add(_stopButton, 1, 0);
        _controlBar.Controls.Add(_seekBar, 2, 0);
        _controlBar.Controls.Add(_timeLabel, 3, 0);
        _controlBar.Controls.Add(_muteButton, 4, 0);
        _controlBar.Controls.Add(_volumeBar, 5, 0);
        _controlBar.Controls.Add(_volumeLabel, 6, 0);

        // 구간 삭제: 둘째 줄. 구간 막대는 탐색 막대 바로 아래(같은 열)에 둔다.
        var cutTips = new ToolTip();
        _cutButton = new Button { Text = "✂", AutoSize = true, MinimumSize = new Size(40, 0), Margin = new Padding(0, 4, 6, 4), Visible = false, TabStop = false };
        _cutButton.Click += (_, _) => SetCutMode(!_cutMode);
        cutTips.SetToolTip(_cutButton, "구간 삭제");
        _cutStartButton = new Button { Text = "[", AutoSize = true, MinimumSize = new Size(40, 0), Margin = new Padding(6, 2, 2, 4), Visible = false, TabStop = false };
        _cutStartButton.Click += (_, _) => AskCutFrame(start: true);
        cutTips.SetToolTip(_cutStartButton, "삭제 구간의 시작을 프레임 번호로 입력 ([ 키: 지금 프레임으로)");
        _cutEndButton = new Button { Text = "]", AutoSize = true, MinimumSize = new Size(40, 0), Margin = new Padding(2, 2, 4, 4), Visible = false, TabStop = false };
        _cutEndButton.Click += (_, _) => AskCutFrame(start: false);
        cutTips.SetToolTip(_cutEndButton, "삭제 구간의 끝을 프레임 번호로 입력 (] 키: 지금 프레임으로)");
        _cutBar.Dock = DockStyle.Fill;
        _cutBar.Margin = new Padding(2, 2, 2, 4);
        _cutBar.Visible = false;
        _cutBar.RangeChanged += UpdateCutLabel;
        _cutBar.HandleMoved += PreviewCutEdge;
        _cutLabel = new Label
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(4, 2, 8, 4),
            Visible = false,
        };
        _cutSaveButton = new Button { Text = "구간 삭제 후 저장...", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(4, 2, 6, 4), Visible = false, TabStop = false };
        _cutSaveButton.Click += async (_, _) => await SaveWithoutCutAsync();
        _controlBar.Controls.Add(_cutButton, 7, 0);
        _controlBar.Controls.Add(_cutStartButton, 0, 1);
        _controlBar.Controls.Add(_cutEndButton, 1, 1);
        _controlBar.Controls.Add(_cutBar, 2, 1);
        _controlBar.Controls.Add(_cutLabel, 3, 1);
        _controlBar.Controls.Add(_cutSaveButton, 4, 1);
        _controlBar.SetColumnSpan(_cutSaveButton, 4);
        UpdateVolumeUi();

        // ── 상태바: 사용 중인 코덱 표시 ───────────────────────
        _codecLabel = new ToolStripStatusLabel("파일을 열면 사용된 코덱이 여기에 표시됩니다.")
        {
            Spring = true,
            TextAlign = ContentAlignment.MiddleLeft,
        };
        _infoLabel = new ToolStripStatusLabel("") { Tag = "subtle" };
        _status.Items.AddRange(new ToolStripItem[] { _codecLabel, _infoLabel });
        _status.SizingGrip = true;

        // ── 재생 목록(오디오 재생 시 메인 영역 오른쪽) ──────────
        _playlistPanel.Shuffle = _settings.Shuffle;
        _playlistPanel.Repeat = _settings.Repeat;
        _playlistPanel.PlayRequested += entry => PlayPlaylistEntry(entry);
        _playlistPanel.PlaylistChanged += () => _playlist.Save();
        _playlistPanel.FilesDropped += paths => AddFilesToPlaylist(paths);
        _playlistPanel.DeleteFilesRequested += entries => DeleteAudioFiles(entries);
        _playlistPanel.ModeChanged += () =>
        {
            if (_playlistPanel.Shuffle && !_settings.Shuffle) _playlist.ResetShuffle();
            _settings.Shuffle = _playlistPanel.Shuffle;
            _settings.Repeat = _playlistPanel.Repeat;
            _settings.Save();
        };

        // Dock 순서: 나중에 추가한 컨트롤이 먼저 배치되므로 Fill을 맨 앞에 둔다.
        // ── 최근 이미지 목록(이미지 보기 시 메인 영역 오른쪽) ──────
        _imagesPanel.OpenRequested += entry => OpenFile(entry.Path);
        _imagesPanel.SelectionShowRequested += entry => OpenImage(entry.Path, showErrors: false);
        _imagesPanel.ListChanged += () => _recentImages.Save();
        _imagesPanel.FilesDropped += paths => AddFilesToRecentImages(paths);
        _imagesPanel.DeleteFilesRequested += (entries, confirm) => DeleteImageFiles(entries, confirm);
        _imagesPanel.ShowAfterRemoveRequested += ShowImageAfterRemove;
        _imagesPanel.DeleteFilesOption = _settings.DeleteImageFiles;
        _imagesPanel.DeleteFilesOptionChanged += () =>
        {
            _settings.DeleteImageFiles = _imagesPanel.DeleteFilesOption;
            _settings.Save();
        };

        // 분할 막대: 목록 패널 왼쪽 경계를 끌어 너비를 바꾼다. 도킹은 나중에 추가한 컨트롤부터 하므로
        // 막대를 패널보다 먼저 추가해야 패널 바로 왼쪽에 붙는다.
        _playlistSplitter = CreatePanelSplitter(_playlistPanel, ratio => _settings.PlaylistPanelRatio = ratio);
        _imagesSplitter = CreatePanelSplitter(_imagesPanel, ratio => _settings.ImagesPanelRatio = ratio);
        UpdateSplitterMetrics();
        UpdatePlaylistWidth();
        Controls.Add(_video);
        Controls.Add(_playlistSplitter);
        Controls.Add(_playlistPanel);
        Controls.Add(_imagesSplitter);
        Controls.Add(_imagesPanel);
        Controls.Add(_controlBar);
        Controls.Add(_status);
        Controls.Add(_menu);

        _uiTimer.Tick += (_, _) => UpdateTimeline();
        _uiTimer.Start();

        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;

        ResumeLayout(true);
        // 마지막으로 보던 레이아웃으로 시작한다(레이아웃 메뉴의 선택 표시도 초기화). 파일을 열면 그 파일에 맞게 바뀐다.
        SetLayout(Enum.IsDefined(_settings.LastLayout) ? _settings.LastLayout : ViewLayout.Video);
        Theme.Apply(this, _settings.DarkTheme);

        if (!string.IsNullOrEmpty(fileToOpen))
            Shown += (_, _) => OpenFile(fileToOpen);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this, _settings.DarkTheme);
        // 처음 만든 창에서 한 번, DeskInfo에 지금 테마를 묻는다(답은 WndProc의 WM_USER_SET_CURRENT_THEME).
        if (!_themeRequested)
        {
            _themeRequested = true;
            DeskInfoTheme.Request(Handle);
        }
    }

    private static bool _themeRequested;

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        // 글꼴 기반 크기(버튼, 시간 레이블, 탐색 막대 높이)를 새 DPI로 다시 측정한다.
        _controlBar.PerformLayout();
        _taskbarButtons.RefreshIcons();
        UpdateSplitterMetrics();
        UpdatePlaylistWidth();
        PerformLayout();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdatePlaylistWidth();
    }

    private const int SplitterWidth = 5;     // 분할 막대 두께(논리 픽셀)
    private const int MinPanelWidth = 200;   // 목록 패널 최소 너비(논리 픽셀)
    private const int MinViewWidth = 200;    // 왼쪽 보기 영역 최소 너비(논리 픽셀)

    private PanelSplitter CreatePanelSplitter(Control panel, Action<double> saveRatio)
    {
        var splitter = new PanelSplitter(panel) { Visible = false };
        // 패널이 보일 때만 막대도 보인다(레이아웃 전환, 전체 화면).
        panel.VisibleChanged += (_, _) => splitter.Visible = panel.Visible;
        splitter.SplitterMoved += () =>
        {
            if (ClientSize.Width <= 0) return;
            saveRatio(Math.Clamp(panel.Width / (double)ClientSize.Width, 0.05, 0.95));
            _settings.Save();
        };
        return splitter;
    }

    private void UpdateSplitterMetrics()
    {
        foreach (PanelSplitter s in new[] { _playlistSplitter, _imagesSplitter })
        {
            s.Width = LogicalToDeviceUnits(SplitterWidth);
            s.MinTargetWidth = LogicalToDeviceUnits(MinPanelWidth);
            s.MinRemainingWidth = LogicalToDeviceUnits(MinViewWidth);
        }
    }

    /// <summary>목록 패널 너비: 저장된 비율(분할 막대로 조절) × 창 너비. 양쪽 최소 너비를 지킨다.</summary>
    private void UpdatePlaylistWidth()
    {
        if (_playlistSplitter == null) return; // 생성자에서 막대를 만들기 전의 Resize
        int min = LogicalToDeviceUnits(MinPanelWidth);
        int max = Math.Max(min, ClientSize.Width - LogicalToDeviceUnits(MinViewWidth + SplitterWidth));
        int Width(double ratio) => Math.Clamp((int)(ClientSize.Width * ratio), min, max);
        int playlist = Width(_settings.PlaylistPanelRatio), images = Width(_settings.ImagesPanelRatio);
        if (_playlistPanel.Width != playlist) _playlistPanel.Width = playlist;
        if (_imagesPanel.Width != images) _imagesPanel.Width = images;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _uiTimer.Stop();
        _taskbarButtons.Dispose();
        _exitButtonTimer?.Dispose();
        _exitButton?.Dispose();
        UnfloatControlBar(); // 막대를 메인 창으로 되돌려 함께 정리되게 한다
        _barHost?.Dispose();
        // 마지막으로 보던 레이아웃을 기억한다(창이 여러 개면 나중에 닫은 창 기준).
        if (_settings.LastLayout != _layout)
        {
            _settings.LastLayout = _layout;
            _settings.Save();
        }
        CloseMedia();
        base.OnFormClosing(e);
    }

    #region 파일 열기 / 닫기

    private void ShowOpenDialog()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "열기",
            Filter = "MP4 동영상 (*.mp4;*.m4v)|*.mp4;*.m4v|" +
                     "모든 동영상 (*.mp4;*.m4v;*.mov;*.mkv;*.avi;*.webm;*.wmv;*.ts)|*.mp4;*.m4v;*.mov;*.mkv;*.avi;*.webm;*.wmv;*.ts|" +
                     "MP3 오디오 (*.mp3)|*.mp3|" +
                     "이미지 (*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff)|*.jpg;*.jpeg;*.jpe;*.jfif;*.png;*.bmp;*.gif;*.tif;*.tiff;*.ico|" +
                     "모든 미디어|*.mp4;*.m4v;*.mov;*.mkv;*.avi;*.webm;*.wmv;*.ts;*.mp3;*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff|" +
                     "모든 파일 (*.*)|*.*",
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
            OpenFile(dlg.FileName);
    }

    /// <summary>
    /// 파일 > Recent Files 하위 메뉴를 다시 만든다. 최근 재생한 순서로, 지금 경로에 없는 파일은 빼고 25개까지 보여 준다.
    /// 없는 파일도 기억 목록(최대 50개)에서는 지우지 않는다(잠시 빠진 USB/네트워크 드라이브의 파일 등).
    /// </summary>
    private void RebuildRecentFilesMenu()
    {
        foreach (ToolStripItem old in _recentFilesMenu.DropDownItems.Cast<ToolStripItem>().ToList()) old.Dispose();
        _recentFilesMenu.DropDownItems.Clear();

        List<string> shown = _settings.RecentFiles.Where(FileExistsSafe).Take(RecentFilesShown).ToList();
        for (int i = 0; i < shown.Count; i++)
        {
            string path = shown[i];
            string name = Path.GetFileName(path).Replace("&", "&&"); // '&'가 단축키 표시로 바뀌지 않게
            string number = i < 9 ? $"&{i + 1}" : i == 9 ? "1&0" : $"{i + 1}";
            var item = new ToolStripMenuItem($"{number}  {name}", null, (_, _) => OpenRecentFile(path)) { ToolTipText = path };
            _recentFilesMenu.DropDownItems.Add(item);
        }
        if (shown.Count > 0)
        {
            _recentFilesMenu.DropDownItems.Add(new ToolStripSeparator());
            _recentFilesMenu.DropDownItems.Add(new ToolStripMenuItem("목록 지우기(&C)", null, (_, _) =>
            {
                _settings.RecentFiles.Clear();
                _settings.Save();
            }));
        }
        _recentFilesMenu.Enabled = shown.Count > 0;
        Theme.ApplyItem(_recentFilesMenu, _settings.DarkTheme);
    }

    private static bool FileExistsSafe(string path)
    {
        try { return File.Exists(path); }
        catch { return false; }
    }

    private void OpenRecentFile(string path)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show(this, $"파일이 없습니다.\n\n{path}", "MyPlayer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        OpenFile(path);
    }

    /// <param name="keepLayout">true면 지금 레이아웃을 유지(음악 자동 다음 곡, 설정 변경 후 다시 열기)</param>
    /// <param name="audioOnly">true면 동영상 파일이라도 소리만 재생(재생 목록에서 재생할 때)</param>
    private bool OpenFile(string path, double startPosition = 0, bool startPaused = false, bool showErrors = true, bool keepLayout = false, bool audioOnly = false)
    {
        if (RecentImages.IsImageFile(path)) return OpenImage(path, showErrors);
        _videoListMode = false; // 목록 재생은 목록에서 연 직후에 다시 켠다
        CloseMedia();
        Cursor = Cursors.WaitCursor;
        try
        {
            _engine = new MediaEngine(path, _settings.HardwareAcceleration, _video, audioOnly);
            _volumeEntry = _engine.HasVideo ? null : _playlist.Find(path);
            _engine.Volume = EffectiveVolume;
        }
        catch (Exception ex)
        {
            Cursor = Cursors.Default;
            _currentPath = null;
            SetLayout(_layout); // 패널/상태바를 닫힌 상태에 맞춘다
            if (showErrors)
                MessageBox.Show(this, $"파일을 재생할 수 없습니다.\n\n{path}\n\n{ex.Message}", "MyPlayer",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }
        Cursor = Cursors.Default;

        MediaEngine engine = _engine;
        engine.CodecInfoChanged += () => PostToUi(() => { if (_engine == engine) UpdateCodecStatus(); });
        engine.Ended += () => PostToUi(() => { if (_engine == engine) OnPlaybackEnded(); });

        _currentPath = path;
        SetTitle(Path.GetFileName(path));
        _settings.AddRecentFile(path);
        _settings.Save();
        _seekBar.Maximum = engine.Duration;
        _seekBar.Value = startPosition;
        // 다른 파일의 구간은 의미가 없으므로 닫는다(설정을 바꿔 같은 파일을 다시 열 때는 유지).
        if (!string.Equals(path, _cutPath, StringComparison.OrdinalIgnoreCase))
        {
            _cutMode = false;
            _cutPath = null;
        }
        if (startPosition > 0) engine.Seek(startPosition);
        if (startPaused) engine.Pause();

        _infoLabel.Text = engine.HasVideo ? $"{engine.VideoWidth}×{engine.VideoHeight} · Direct3D 11" : "오디오";
        if (!engine.HasVideo)
        {
            // 오디오(mp3 등, 또는 소리만 재생하는 동영상): 표지와 제목/아티스트를 보여 준다.
            string title = engine.Title ?? Path.GetFileNameWithoutExtension(path);
            string subtitle = string.Join(" · ", new[] { engine.Artist, engine.Album }
                .Where(s => s != null).Distinct(StringComparer.OrdinalIgnoreCase));
            _video.ShowAudioInfo(engine.CoverArt, title, subtitle.Length > 0 ? subtitle : null);

            // 재생 목록에 추가(이미 있으면 태그만 갱신)한다. 목록 표시는 레이아웃 전환에서.
            _volumeEntry = _playlist.AddOrUpdate(path, engine.Title, engine.Artist, engine.Duration);
            _playlist.Save();
        }
        SetLayout(keepLayout ? _layout : engine.HasVideo ? ViewLayout.Video : ViewLayout.Audio);
        UpdateVolumeUi();
        UpdateCodecStatus();
        UpdateButtons();
        UpdateTimeline();
        return true;
    }

    /// <summary>목록에 넣을 폴더 안 파일의 확장자(낱개 파일은 확장자와 관계없이 열어 보고 판단).</summary>
    private static readonly HashSet<string> PlaylistExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".m4a", ".aac", ".flac", ".wav", ".ogg", ".oga", ".opus", ".wma",
          ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".ts" };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".ts" };

    /// <summary>
    /// 재생 목록 영역에 끌어다 놓은 파일/폴더를 재생하지 않고 목록 끝에 추가한다.
    /// 소리가 있는 파일만 넣고(동영상 포함, 재생하면 소리만 나옴), 태그 읽기는 작업 스레드에서 한다.
    /// </summary>
    private async void AddFilesToPlaylist(string[] paths)
    {
        _codecLabel.Text = "재생 목록에 추가하는 중...";
        List<(string Path, MediaProbe.Result? Info)> probed = await Task.Run(() =>
        {
            var files = new List<string>();
            foreach (string p in paths)
            {
                if (Directory.Exists(p))
                {
                    try
                    {
                        files.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)
                            .Where(f => PlaylistExtensions.Contains(Path.GetExtension(f)))
                            .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase));
                    }
                    catch
                    {
                        // 접근할 수 없는 폴더는 건너뜀
                    }
                }
                else if (File.Exists(p))
                {
                    files.Add(p);
                }
            }
            return files.Distinct(StringComparer.OrdinalIgnoreCase).Select(f => (f, MediaProbe.Probe(f))).ToList();
        });
        if (IsDisposed) return;

        int added = 0, updated = 0, skipped = 0;
        foreach ((string path, MediaProbe.Result? info) in probed)
        {
            if (info == null)
            {
                skipped++;
                continue;
            }
            if (_playlist.Find(path) == null) added++; else updated++;
            _playlist.AddOrUpdate(path, info.Title, info.Artist, info.Duration);
        }
        _playlist.Save();
        _playlistPanel.RefreshItems();

        string message = $"재생 목록에 {added}곡 추가";
        if (updated > 0) message += $", {updated}곡은 이미 있음";
        if (skipped > 0) message += $", {skipped}개는 소리가 없거나 열 수 없어 제외";
        _codecLabel.Text = message;
    }

    private void PlayPlaylistEntry(PlaylistEntry entry)
    {
        if (!File.Exists(entry.Path))
        {
            MessageBox.Show(this, $"파일이 없습니다.\n\n{entry.Path}", "MyPlayer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        OpenFile(entry.Path, audioOnly: true);
    }

    /// <summary>
    /// 곡이 끝났을 때: 재생 목록의 체크된 곡 중에서 셔플/반복 설정에 따라 다음 곡을 재생한다.
    /// 목록의 동영상 재생 중(<see cref="_videoListMode"/>)이면 목록의 동영상만 골라 영상으로 재생한다.
    /// 다음 곡이 없으면 false(재생 종료). 파일이 없거나 열 수 없는 곡은 건너뛴다.
    /// </summary>
    private bool PlayNextFromPlaylist()
    {
        if (_engine == null || _currentPath == null) return false;
        bool video = _videoListMode;
        if (_engine.HasVideo && !video) return false;
        string current = _currentPath;
        HashSet<string> skip = video ? NonVideoEntries() : new(StringComparer.OrdinalIgnoreCase);
        for (int attempt = 0; attempt < _playlist.Items.Count; attempt++)
        {
            PlaylistEntry? next = _playlist.PickNext(current, _settings.Shuffle, _settings.Repeat, _random, skip);
            if (next == null) return false;
            if (OpenPlaylistEntry(next.Path, video))
            {
                _playedBefore.Push(current);
                return true;
            }
            skip.Add(next.Path);
        }
        return false;
    }

    #region 오디오 목록의 동영상 재생

    private readonly ContextMenuStrip _videoMenu;
    private readonly ToolStripMenuItem _videoListItem;

    /// <summary>오디오 목록의 동영상을 영상으로 차례로 재생하는 중. 다른 파일을 열면 꺼진다.</summary>
    private bool _videoListMode;

    private void ShowVideoMenu(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Right || _layout != ViewLayout.Video) return;
        _videoMenu.Show(Cursor.Position);
    }

    private static bool IsVideoFile(string path) => VideoExtensions.Contains(Path.GetExtension(path));

    /// <summary>동영상 목록 재생에서 고르지 않을 항목(동영상이 아닌 곡).</summary>
    private HashSet<string> NonVideoEntries() =>
        new(_playlist.Items.Where(e => !IsVideoFile(e.Path)).Select(e => e.Path), StringComparer.OrdinalIgnoreCase);

    private void UpdateVideoListItem()
    {
        int count = _playlist.Items.Count(e => e.Checked && IsVideoFile(e.Path));
        var options = new List<string>();
        if (_settings.Shuffle) options.Add("셔플");
        if (_settings.Repeat) options.Add("반복");
        _videoListItem.Text = "오디오 목록 재생" + (options.Count > 0 ? $" ({string.Join(", ", options)})" : "");
        _videoListItem.Checked = _videoListMode;
        _videoListItem.Enabled = _videoListMode || count > 0;
        _videoListItem.ToolTipText = count > 0 ? $"재생 목록에서 체크한 동영상 파일 {count}개" : "재생 목록에 체크한 동영상 파일이 없습니다";
    }

    /// <summary>목록 재생을 시작한다. 이미 재생 중이면 끈다(지금 영상은 계속 재생하고, 끝나면 멈춘다).</summary>
    private void ToggleVideoList()
    {
        if (_videoListMode)
        {
            _videoListMode = false;
            return;
        }
        HashSet<string> skip = NonVideoEntries();
        if (_settings.Shuffle) _playlist.ResetShuffle();
        for (int attempt = 0; attempt < _playlist.Items.Count; attempt++)
        {
            PlaylistEntry? first = _playlist.PickNext(null, _settings.Shuffle, _settings.Repeat, _random, skip);
            if (first == null) break;
            if (OpenPlaylistEntry(first.Path, video: true))
            {
                UpdateButtons();
                return;
            }
            skip.Add(first.Path);
        }
        MessageBox.Show(this, "재생할 수 있는 동영상이 재생 목록에 없습니다.\n\n재생 목록에서 체크한 동영상 파일만 재생합니다.", "MyPlayer",
            MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>
    /// 재생 목록의 파일을 연다. video면 영상으로 열고(목록 재생 유지), 영상이 없는 파일이면 실패로 본다.
    /// 아니면 소리만 연다.
    /// </summary>
    private bool OpenPlaylistEntry(string path, bool video)
    {
        if (!File.Exists(path)) return false;
        if (!video) return OpenFile(path, showErrors: false, keepLayout: true, audioOnly: true);
        if (!OpenFile(path, showErrors: false, keepLayout: true)) return false;
        if (_engine is not { HasVideo: true })
        {
            CloseMedia();
            _currentPath = null;
            return false;
        }
        _videoListMode = true;
        return true;
    }

    #endregion

    #region 작업 표시줄 미리 보기 버튼

    private void UpdateTaskbarButtons()
    {
        bool has = _engine != null;
        // 오디오 레이아웃에서는 열린 곡이 없어도 재생 버튼으로 목록의 곡을 시작할 수 있다(Space 키와 같음).
        bool canStart = _layout == ViewLayout.Audio && _playlist.Items.Count > 0;
        _taskbarButtons.Update(new TaskbarButtons.State(
            CanPrevious: has, CanPlayPause: has || canStart, CanNext: has,
            Playing: has && !_engine!.IsPaused && !_engine.IsEnded));
    }

    private void OnTaskbarButton(TaskbarButtons.Command command)
    {
        if (command == TaskbarButtons.Command.PlayPause)
        {
            if (_engine != null) TogglePlayPause();
            else if (_layout == ViewLayout.Audio) HandleSpaceKey();
            return;
        }
        if (_engine == null) return;
        bool next = command == TaskbarButtons.Command.Next;
        if (_engine.HasVideo && !_videoListMode) OpenAdjacentVideo(next ? 1 : -1);
        else if (next) SkipTo(PlayNextFromPlaylist);
        else SkipTo(PlayPreviousFromPlaylist);
    }

    /// <summary>다른 파일로 넘어가 본다. 열 수 있는 파일이 하나도 없어 지금 파일만 닫혔으면 보던 위치에서 다시 연다.</summary>
    private void SkipTo(Func<bool> move)
    {
        if (_engine == null || _currentPath == null) return;
        string path = _currentPath;
        double position = _engine.Position;
        bool paused = _engine.IsPaused, audioOnly = _engine.AudioOnly, listMode = _videoListMode;
        if (!move() && _engine == null && OpenFile(path, position, paused, showErrors: false, keepLayout: true, audioOnly: audioOnly))
            _videoListMode = listMode;
        UpdateButtons();
    }

    /// <summary>이전 곡: 셔플이면 방금 전에 재생한 곡, 아니면(또는 기록이 없으면) 목록에서 앞의 곡.</summary>
    private bool PlayPreviousFromPlaylist()
    {
        if (_currentPath == null) return false;
        string current = _currentPath;
        bool video = _videoListMode;
        while (_settings.Shuffle && _playedBefore.TryPop(out string? before))
        {
            if (video && !IsVideoFile(before)) continue;
            if (_playlist.Find(before) != null && OpenPlaylistEntry(before, video)) return true;
        }
        HashSet<string> skip = video ? NonVideoEntries() : new(StringComparer.OrdinalIgnoreCase);
        while (_playlist.PickPrevious(current, _settings.Repeat, skip) is { } entry)
        {
            if (OpenPlaylistEntry(entry.Path, video)) return true;
            skip.Add(entry.Path);
        }
        return false;
    }

    /// <summary>같은 폴더의 이전(-1)/다음(+1) 동영상을 이름순(탐색기와 같은 자연 정렬)으로 연다. 폴더 끝에서는 그대로 둔다.</summary>
    private void OpenAdjacentVideo(int step) => SkipTo(() =>
    {
        string current = Path.GetFullPath(_currentPath!);
        List<string> files;
        try
        {
            files = Directory.EnumerateFiles(Path.GetDirectoryName(current)!)
                .Where(f => VideoExtensions.Contains(Path.GetExtension(f))).ToList();
        }
        catch
        {
            return false; // 폴더가 없어졌거나 접근할 수 없음
        }
        if (!files.Contains(current, StringComparer.OrdinalIgnoreCase)) files.Add(current);
        files.Sort(RecentImages.CompareFileNames);
        int index = files.FindIndex(f => string.Equals(f, current, StringComparison.OrdinalIgnoreCase));
        for (int i = index + step; i >= 0 && i < files.Count; i += step)
            if (OpenFile(files[i], showErrors: false, keepLayout: true)) return true;
        return false;
    });

    #endregion

    private void CloseMedia()
    {
        _engine?.Dispose();
        _engine = null;
        _volumeEntry = null;
        UpdateVolumeUi(); // 곡의 볼륨에서 기본 볼륨으로
        _video.EndVideo(); // 영상/표지/이미지 모두 지운다
    }

    #region 파일도 제거

    /// <summary>
    /// 지울 파일을 확인받는다. 실제 삭제는 휴지통으로 보내므로 되돌릴 수 있다.
    /// </summary>
    private bool ConfirmDeleteFiles(IReadOnlyList<string> paths)
    {
        const int shown = 10;
        string list = string.Join("\n", paths.Take(shown).Select(p => "  " + Path.GetFileName(p)));
        if (paths.Count > shown) list += $"\n  … 외 {paths.Count - shown}개";
        return MessageBox.Show(this,
            $"다음 {paths.Count}개 파일을 목록에서 빼고 휴지통으로 이동합니다.\n\n{list}\n\n계속할까요?",
            "파일도 제거", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1) == DialogResult.Yes; // 기본 버튼: 예
    }

    /// <summary>
    /// 파일들을 휴지통으로 보낸다. 지웠거나 이미 없는 파일의 경로를 돌려주고, 실패한 것은 모아서 알린다.
    /// </summary>
    private List<string> RecycleFiles(IEnumerable<string> paths)
    {
        var (gone, failed) = RecycleFilesCore(paths.ToList());
        ReportRecycleFailures(failed);
        return gone;
    }

    private void ReportRecycleFailures(List<string> failed)
    {
        if (failed.Count > 0)
            MessageBox.Show(this, "다음 파일은 지우지 못해 목록에 남겨 두었습니다.\n\n" + string.Join("\n", failed),
                "파일도 제거", MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    /// <summary>휴지통으로 보내기만 한다(UI를 건드리지 않으므로 작업 스레드에서 불러도 된다).</summary>
    private static (List<string> Gone, List<string> Failed) RecycleFilesCore(IReadOnlyList<string> paths)
    {
        var gone = new List<string>();
        var failed = new List<string>();
        foreach (string path in paths)
        {
            try
            {
                if (File.Exists(path))
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                gone.Add(path);
            }
            catch (Exception ex)
            {
                failed.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }
        return (gone, failed);
    }

    /// <summary>
    /// 휴지통으로 보내기를 별도 STA 스레드에서 한다. 셸의 휴지통 처리는 수백 ms 이상 걸릴 수 있어
    /// UI 스레드에서 하면 그동안 창이 멈춘다. 프로그램을 닫아도 삭제는 끝까지 진행된다(백그라운드 스레드가 아님).
    /// </summary>
    private static Task<(List<string> Gone, List<string> Failed)> RecycleFilesAsync(IReadOnlyList<string> paths)
    {
        var tcs = new TaskCompletionSource<(List<string>, List<string>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { tcs.SetResult(RecycleFilesCore(paths)); }
            catch (Exception ex) { tcs.SetException(ex); }
        }) { Name = "Recycle" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private void DeleteAudioFiles(List<PlaylistEntry> entries)
    {
        if (!ConfirmDeleteFiles(entries.Select(e => e.Path).ToList())) return;

        // 재생 중인 곡의 파일은 열려 있어 지울 수 없으므로 먼저 재생을 멈추고 닫는다.
        if (_currentPath != null && entries.Any(e => string.Equals(e.Path, _currentPath, StringComparison.OrdinalIgnoreCase)))
        {
            CloseMedia();
            _currentPath = null;
            UpdateButtons();
            UpdateTimeline();
        }

        var gone = new HashSet<string>(RecycleFiles(entries.Select(e => e.Path)), StringComparer.OrdinalIgnoreCase);
        _playlistPanel.RemoveEntries(entries.Where(e => gone.Contains(e.Path)).ToList());
        _playlist.Save();
        SetLayout(_layout); // 제목/상태바 갱신
        _codecLabel.Text = $"{gone.Count}개 파일을 휴지통으로 이동했습니다.";
    }

    /// <param name="confirm">false면 확인 창 없이 지운다(목록의 "파일 삭제"를 켜고 Del로 지울 때).</param>
    private async void DeleteImageFiles(List<RecentImageEntry> entries, bool confirm = true)
    {
        if (confirm && !ConfirmDeleteFiles(entries.Select(e => e.Path).ToList())) return;

        // 먼저 목록에서 빼고 다음 이미지를 보여 준 뒤(ShowImageAfterRemove), 실제 삭제는 뒤에서 한다.
        // 이미지는 메모리로 읽어 두므로 보고 있는 파일도 잠겨 있지 않다.
        _imagesPanel.RemoveEntries(entries);
        _recentImages.Save();

        List<string> gone, failed;
        try
        {
            (gone, failed) = await RecycleFilesAsync(entries.Select(e => e.Path).ToList());
        }
        catch (Exception ex)
        {
            gone = new List<string>();
            failed = new List<string> { ex.Message };
        }
        if (IsDisposed) return;

        // 지우지 못한 파일은 목록에 되돌려 놓는다.
        var goneSet = new HashSet<string>(gone, StringComparer.OrdinalIgnoreCase);
        List<RecentImageEntry> kept = entries.Where(e => !goneSet.Contains(e.Path)).ToList();
        if (kept.Count > 0)
        {
            foreach (RecentImageEntry e in kept) _recentImages.Touch(e.Path, e.Width, e.Height, e.Size, keepPath: _imagePath);
            _recentImages.Save();
            _imagesPanel.RefreshItems();
        }
        _codecLabel.Text = $"{gone.Count}개 파일을 휴지통으로 이동했습니다.";
        ReportRecycleFailures(failed);
    }

    /// <summary>
    /// 최근 이미지 목록에서 항목을 지운 뒤: 새로 선택된 항목을 이미지 보기 화면에 보여 준다.
    /// 보여 줄 항목이 없거나 열 수 없는데 보고 있던 이미지도 목록에서 빠졌으면 빈 화면으로 둔다.
    /// </summary>
    private void ShowImageAfterRemove(RecentImageEntry? next)
    {
        if (next != null &&
            (string.Equals(next.Path, _imagePath, StringComparison.OrdinalIgnoreCase) ||
             OpenImage(next.Path, showErrors: false)))
            return;
        if (_imagePath == null ||
            _recentImages.Items.Any(e => string.Equals(e.Path, _imagePath, StringComparison.OrdinalIgnoreCase)))
            return;
        _video.CloseImage();
        _imagePath = null;
        SetLayout(ViewLayout.Image);
    }

    #endregion

    #region 레이아웃

    /// <summary>
    /// 메인 영역 레이아웃을 바꾼다. 재생은 멈추지 않는다(내용은 레이아웃마다 따로 보관).
    ///  - 비디오: 영상(없으면 안내 문구)
    ///  - 오디오: 표지/제목 + 오른쪽 재생 목록
    ///  - 이미지: 이미지 + 오른쪽 최근 이미지 목록, 하단 재생 컨트롤 막대는 숨김
    /// </summary>
    private void SetLayout(ViewLayout layout)
    {
        if (_fullScreen && layout != _layout) ToggleFullScreen(); // 다른 레이아웃으로 바꾸면 전체 화면을 먼저 푼다

        _layout = layout;
        SuspendLayout();
        _video.CurrentLayout = layout;

        bool audioOnly = _engine != null && !_engine.HasVideo;
        if (layout == ViewLayout.Audio) _playlistPanel.Bind(_playlist, audioOnly ? _currentPath : null);
        if (layout == ViewLayout.Image) _imagesPanel.Bind(_recentImages, _imagePath);
        UpdatePlaylistWidth();
        // 전체 화면에서는 오른쪽 목록도 숨긴다(이미지 전체 화면에서 ↑/↓로 넘겨도 계속 숨김).
        _playlistPanel.Visible = layout == ViewLayout.Audio && !_fullScreen;
        _imagesPanel.Visible = layout == ViewLayout.Image && !_fullScreen;
        _controlBar.Visible = _barFloating || (layout != ViewLayout.Image && !_fullScreen);
        UpdateCutUi();
        ResumeLayout(true);

        foreach (var (l, item) in _layoutItems) item.Checked = l == layout;
        UpdateTaskbarButtons();

        // 제목/상태바는 지금 보이는 레이아웃의 내용 기준
        if (layout == ViewLayout.Image)
        {
            SetTitle(_imagePath != null ? Path.GetFileName(_imagePath) : null);
            _codecLabel.Text = _imagePath != null ? _imageStatus : "열린 이미지가 없습니다.";
            _infoLabel.Text = "이미지";
        }
        else
        {
            SetTitle(_currentPath != null && _engine != null ? Path.GetFileName(_currentPath) : null);
            if (_engine != null)
            {
                UpdateCodecStatus();
                _infoLabel.Text = _engine.HasVideo ? $"{_engine.VideoWidth}×{_engine.VideoHeight} · Direct3D 11" : "오디오";
            }
            else
            {
                _codecLabel.Text = "파일을 열면 사용된 코덱이 여기에 표시됩니다.";
                _infoLabel.Text = "";
            }
        }
    }

    /// <summary>
    /// Space 키:
    ///  - 비디오: 열려 있는 동영상 재생/일시정지(동영상이 없으면 아무것도 안 함)
    ///  - 오디오: 열려 있는 곡 재생/일시정지. 재생 중인 음악이 없으면 목록에서 선택된 곡을 재생
    ///           (선택된 곡이 없으면 체크된 첫 곡)
    ///  - 이미지: 아무것도 안 함
    /// </summary>
    private void HandleSpaceKey()
    {
        switch (_layout)
        {
            case ViewLayout.Video:
                if (_engine is { HasVideo: true }) TogglePlayPause();
                break;

            case ViewLayout.Audio:
                // 재생 목록에 입력 포커스가 있고, 열려 있는 곡과 다른 곡이 선택돼 있으면 그 곡을 재생한다.
                // (선택된 곡이 지금 곡이거나 선택이 없으면 아래처럼 지금 곡 재생/일시정지)
                if (_playlistPanel.ContainsFocus && _playlistPanel.SelectedEntry is { } selected &&
                    !(_engine is { HasVideo: false } && string.Equals(selected.Path, _currentPath, StringComparison.OrdinalIgnoreCase)))
                {
                    PlayPlaylistEntry(selected);
                }
                else if (_engine is { HasVideo: false })
                {
                    TogglePlayPause();
                }
                else
                {
                    PlaylistEntry? entry = _playlistPanel.SelectedEntry
                        ?? _playlist.Items.FirstOrDefault(e => e.Checked)
                        ?? _playlist.Items.FirstOrDefault();
                    if (entry != null) PlayPlaylistEntry(entry);
                }
                break;
        }
    }

    /// <summary>Ctrl+Shift+L: 비디오 → 오디오 → 이미지 → 비디오 …</summary>
    private void CycleLayout() => SetLayout(_layout switch
    {
        ViewLayout.Video => ViewLayout.Audio,
        ViewLayout.Audio => ViewLayout.Image,
        _ => ViewLayout.Video,
    });

    #endregion

    #region 이미지 보기

    /// <summary>
    /// 이미지를 왼쪽에 보여 주고 최근 이미지 목록(오른쪽, 이름순)에 넣는다.
    /// </summary>
    private bool OpenImage(string path, bool showErrors)
    {
        Image image;
        MemoryStream stream;
        string format;
        try
        {
            (image, stream, format) = LoadImage(path);
        }
        catch (Exception ex)
        {
            if (showErrors)
                MessageBox.Show(this, $"이미지를 열 수 없습니다.\n\n{path}\n\n{ex.Message}", "MyPlayer",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        // 재생 중인 동영상/음악은 닫지 않는다(음악을 들으면서 이미지를 볼 수 있음).
        _video.ShowImage(image, stream);
        _imagePath = path;
        long size = stream.Length;
        _imageStatus = $"이미지: {format} · {image.Width}×{image.Height} · {FormatBytes(size)}";

        _recentImages.Touch(path, image.Width, image.Height, size);
        _recentImages.Save();
        SetLayout(ViewLayout.Image);
        return true;
    }

    /// <summary>
    /// 최근 이미지 목록(이름순)에서 현재 이미지의 위(-1)/아래(+1) 이미지를 보여 준다.
    /// 열린 이미지가 없으면 어느 키든 목록의 첫 이미지를 보여 준다.
    /// 파일이 없어졌거나 열 수 없는 항목은 건너뛰고, 목록 끝에서는 멈춘다.
    /// </summary>
    private void ShowAdjacentImage(int step)
    {
        // 아직 연 이미지가 없거나(목록에서 빠졌으면) 목록의 맨 위 항목부터 시작한다.
        int index = _imagePath == null ? -1
            : _recentImages.Items.FindIndex(e => string.Equals(e.Path, _imagePath, StringComparison.OrdinalIgnoreCase));
        if (index < 0) { index = -1; step = 1; }
        for (int i = index + step; i >= 0 && i < _recentImages.Items.Count; i += step)
        {
            string path = _recentImages.Items[i].Path;
            if (File.Exists(path) && OpenImage(path, showErrors: false)) return;
        }
    }

    /// <summary>
    /// 현재 이미지와 같은 폴더의 이미지 파일들을 이름순(탐색기와 같은 자연 정렬)으로 놓고 이전(-1)/다음(+1) 이미지를 보여 준다.
    /// 누를 때마다 폴더를 다시 읽으므로 파일이 추가/삭제되어도 따라간다. 열 수 없는 파일은 건너뛰고, 폴더 끝에서는 멈춘다.
    /// </summary>
    private void ShowAdjacentFolderImage(int step)
    {
        if (_imagePath == null) return;
        List<string> files;
        try
        {
            string? dir = Path.GetDirectoryName(_imagePath);
            if (string.IsNullOrEmpty(dir)) return;
            files = Directory.EnumerateFiles(dir).Where(RecentImages.IsImageFile).ToList();
        }
        catch
        {
            return; // 폴더가 없어졌거나 접근할 수 없음
        }

        // 현재 파일이 지워졌어도 이름순으로 제자리를 찾을 수 있게 목록에 넣어 둔다.
        if (!files.Contains(_imagePath, StringComparer.OrdinalIgnoreCase)) files.Add(_imagePath);
        files.Sort(RecentImages.CompareFileNames);

        int index = files.FindIndex(f => string.Equals(f, _imagePath, StringComparison.OrdinalIgnoreCase));
        for (int i = index + step; i >= 0 && i < files.Count; i += step)
        {
            if (OpenImage(files[i], showErrors: false)) return;
        }
    }

    /// <summary>파일을 메모리로 읽어 연다(파일을 잠그지 않음). EXIF 방향 정보가 있으면 회전해 둔다.</summary>
    private static (Image Image, MemoryStream Stream, string Format) LoadImage(string path)
    {
        var stream = new MemoryStream(File.ReadAllBytes(path));
        try
        {
            Image image = Image.FromStream(stream);
            string format = ImageFormatName(image); // 회전하면 메모리 비트맵이 되므로 먼저 읽는다
            const int OrientationTag = 0x0112;
            if (Array.IndexOf(image.PropertyIdList, OrientationTag) >= 0 && !ImageAnimator.CanAnimate(image))
            {
                byte[]? v = image.GetPropertyItem(OrientationTag)?.Value;
                RotateFlipType? rotate = v is { Length: >= 2 } ? BitConverter.ToUInt16(v, 0) switch
                {
                    2 => RotateFlipType.RotateNoneFlipX,
                    3 => RotateFlipType.Rotate180FlipNone,
                    4 => RotateFlipType.Rotate180FlipX,
                    5 => RotateFlipType.Rotate90FlipX,
                    6 => RotateFlipType.Rotate90FlipNone,
                    7 => RotateFlipType.Rotate270FlipX,
                    8 => RotateFlipType.Rotate270FlipNone,
                    _ => null,
                } : null;
                if (rotate != null) image.RotateFlip(rotate.Value);
            }
            return (image, stream, format);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    private static string ImageFormatName(Image image)
    {
        var f = image.RawFormat;
        if (f.Equals(System.Drawing.Imaging.ImageFormat.Jpeg)) return "JPEG";
        if (f.Equals(System.Drawing.Imaging.ImageFormat.Png)) return "PNG";
        if (f.Equals(System.Drawing.Imaging.ImageFormat.Gif)) return ImageAnimator.CanAnimate(image) ? "GIF (애니메이션)" : "GIF";
        if (f.Equals(System.Drawing.Imaging.ImageFormat.Bmp) || f.Equals(System.Drawing.Imaging.ImageFormat.MemoryBmp)) return "BMP";
        if (f.Equals(System.Drawing.Imaging.ImageFormat.Tiff)) return "TIFF";
        if (f.Equals(System.Drawing.Imaging.ImageFormat.Icon)) return "ICO";
        return "이미지";
    }

    private static string FormatBytes(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";

    /// <summary>최근 이미지 목록 영역에 끌어다 놓은 파일/폴더를 열지 않고 목록에 추가한다(폴더는 하위 폴더 포함).</summary>
    private async void AddFilesToRecentImages(string[] paths)
    {
        _codecLabel.Text = "최근 이미지 목록에 추가하는 중...";
        var found = await Task.Run(() =>
        {
            var files = new List<string>();
            foreach (string p in paths)
            {
                if (Directory.Exists(p))
                {
                    try
                    {
                        files.AddRange(Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories)
                            .Where(RecentImages.IsImageFile)
                            .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase));
                    }
                    catch
                    {
                        // 접근할 수 없는 폴더는 건너뜀
                    }
                }
                else if (File.Exists(p))
                {
                    files.Add(p);
                }
            }
            // 크기만 읽는다(픽셀 전체를 풀지 않음).
            var result = new List<(string Path, int W, int H, long Size)>();
            foreach (string f in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    using var fs = File.OpenRead(f);
                    using var img = Image.FromStream(fs, false, false);
                    // EXIF 방향이 90°/270° 회전(5~8)이면 보이는 가로/세로가 바뀐다.
                    bool swap = Array.IndexOf(img.PropertyIdList, 0x0112) >= 0
                        && img.GetPropertyItem(0x0112)?.Value is { Length: >= 2 } v && BitConverter.ToUInt16(v, 0) is >= 5 and <= 8;
                    result.Add(swap ? (f, img.Height, img.Width, fs.Length) : (f, img.Width, img.Height, fs.Length));
                }
                catch
                {
                    result.Add((f, 0, 0, -1)); // 이미지가 아님
                }
            }
            return result;
        });
        if (IsDisposed) return;

        int added = 0, existing = 0, skipped = 0;
        // 목록은 이름순으로 유지된다. 최대 개수를 넘더라도 지금 보고 있는 이미지와 먼저 놓은 파일이 남도록 거꾸로 넣는다.
        foreach (var (path, w, h, size) in Enumerable.Reverse(found))
        {
            if (size < 0) { skipped++; continue; }
            if (_recentImages.Items.Any(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase))) existing++; else added++;
            _recentImages.Touch(path, w, h, size, keepPath: _imagePath);
        }
        _recentImages.Save();
        _imagesPanel.RefreshItems();
        _codecLabel.Text = $"최근 이미지 목록에 {added}개 추가" + (existing > 0 ? $", {existing}개는 이미 있음" : "")
            + (skipped > 0 ? $", {skipped}개는 이미지가 아니어서 제외" : "");
    }

    #endregion

    private void PostToUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); } catch (InvalidOperationException) { }
    }

    #endregion

    #region 재생 제어

    private void TogglePlayPause()
    {
        if (_engine == null) return;
        if (_engine.IsPaused || _engine.IsEnded)
        {
            if (_engine.IsEnded) _engine.Seek(0);
            _engine.Play();
        }
        else
        {
            _engine.Pause();
        }
        UpdateButtons();
    }

    private void StopPlayback()
    {
        if (_engine == null) return;
        _engine.Pause();
        _engine.Seek(0);
        _seekBar.Value = 0;
        UpdateButtons();
    }

    private void OnPlaybackEnded()
    {
        if (PlayNextFromPlaylist()) return;
        _engine?.Pause();
        UpdateButtons();
        UpdateTimeline();
    }

    private void SeekRelative(double seconds)
    {
        if (_engine == null) return;
        double target = _engine.Position + seconds;
        _engine.Seek(target);
        _seekBar.Value = target;
    }

    #region 볼륨

    private const int VolumeStep = 5;

    /// <summary>재생 중인 재생 목록의 곡. 이 곡의 볼륨은 곡별로 기억한다. 동영상이거나 열린 파일이 없으면 null.</summary>
    private PlaylistEntry? _volumeEntry;

    /// <summary>지금 볼륨 0~100. 곡을 재생 중이면 그 곡의 볼륨(정한 적이 없으면 기본 볼륨), 아니면 기본 볼륨.</summary>
    private int CurrentVolume
    {
        get => Math.Clamp(_volumeEntry?.Volume ?? _settings.Volume, 0, 100);
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (_volumeEntry != null) _volumeEntry.Volume = value;
            else _settings.Volume = value;
        }
    }

    /// <summary>엔진에 넘길 진폭 배율. 귀에 고르게 들리도록 제곱 곡선을 쓴다.</summary>
    private float EffectiveVolume => _settings.Muted ? 0f : MathF.Pow(CurrentVolume / 100f, 2);

    private void SetVolume(int volume, bool save)
    {
        CurrentVolume = volume;
        if (CurrentVolume > 0) _settings.Muted = false; // 볼륨을 움직이면 음소거 해제
        ApplyVolume(save);
    }

    private void StepVolume(int direction) =>
        SetVolume((_settings.Muted ? 0 : CurrentVolume) + direction * VolumeStep, save: true);

    private void ToggleMute()
    {
        _settings.Muted = !_settings.Muted;
        if (!_settings.Muted && CurrentVolume == 0) CurrentVolume = 50;
        ApplyVolume(save: true);
    }

    private void ApplyVolume(bool save)
    {
        if (_engine != null) _engine.Volume = EffectiveVolume;
        UpdateVolumeUi();
        if (!save) return;
        _settings.Save();
        if (_volumeEntry != null) _playlist.Save();
    }

    private void UpdateVolumeUi()
    {
        bool silent = _settings.Muted || CurrentVolume == 0;
        _muteButton.Text = silent ? "" : ""; // Segoe MDL2 Assets: Mute / Volume
        if (!_volumeBar.IsDragging) _volumeBar.Value = _settings.Muted ? 0 : CurrentVolume;
        _volumeLabel.Text = _settings.Muted ? "음소거" : $"{CurrentVolume}%";
    }

    #endregion

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Space: 레이아웃에 따라 다르게(파일을 열지 않았어도 처리)
        if (!_menu.Focused && keyData == Keys.Space)
        {
            HandleSpaceKey();
            return true;
        }

        // Ctrl+Del: 오디오/이미지 레이아웃에서 선택된 항목의 실제 파일도 지운다(확인 후 휴지통으로).
        if (!_menu.Focused && keyData == (Keys.Control | Keys.Delete))
        {
            if (_layout == ViewLayout.Audio && _playlistPanel.Visible) { _playlistPanel.RequestDeleteFiles(); return true; }
            if (_layout == ViewLayout.Image && _imagesPanel.Visible) { _imagesPanel.RequestDeleteFiles(); return true; }
        }

        // Del: 오디오/이미지 레이아웃에서 오른쪽 목록의 선택된 항목을 목록에서만 지운다(실제 파일은 그대로).
        if (!_menu.Focused && keyData == Keys.Delete)
        {
            if (_layout == ViewLayout.Audio && _playlistPanel.Visible) { _playlistPanel.RemoveSelected(); return true; }
            if (_layout == ViewLayout.Image && _imagesPanel.Visible) { _imagesPanel.RemoveSelected(); return true; }
        }

        // F: 이미지 레이아웃에서 이미지를 보고 있으면 프레임 없는 전체 화면(나가기는 아래 Esc/F 처리)
        if (!_menu.Focused && keyData == Keys.F && !_fullScreen && _layout == ViewLayout.Image && _imagePath != null)
        {
            ToggleFullScreen();
            return true;
        }

        // Ctrl+Shift+L: 레이아웃 전환
        if (keyData == (Keys.Control | Keys.Shift | Keys.L))
        {
            CycleLayout();
            return true;
        }

        // M: 음소거 토글(파일을 열지 않았어도 동작)
        if (!_menu.Focused && keyData == Keys.M)
        {
            ToggleMute();
            return true;
        }

        // 위/아래 화살표는 레이아웃마다 다르다.
        //  - 이미지: 최근 이미지 목록의 이전/다음 항목을 선택해 보여 줌(볼륨은 바꾸지 않음)
        //  - 비디오/오디오: 볼륨(아래)
        if (!_menu.Focused && keyData is Keys.Up or Keys.Down && _layout == ViewLayout.Image)
        {
            ShowAdjacentImage(keyData == Keys.Up ? -1 : 1);
            return true;
        }

        // 좌/우 화살표: 이미지 레이아웃에서 이미지를 보고 있으면 같은 폴더의 이전/다음 이미지(이름순).
        // 열린 이미지가 없으면 아래의 탐색(±5초)으로 넘어간다.
        if (!_menu.Focused && keyData is Keys.Left or Keys.Right && _layout == ViewLayout.Image && _imagePath != null)
        {
            ShowAdjacentFolderImage(keyData == Keys.Left ? -1 : 1);
            return true;
        }

        // Alt+위/아래: 오디오 레이아웃에서 목록에 포커스가 있어도 볼륨 조절
        if (keyData == (Keys.Alt | Keys.Menu)) _altUsedForVolume = false; // Alt를 새로 누름
        if (!_menu.Focused && _layout == ViewLayout.Audio && keyData is (Keys.Alt | Keys.Up) or (Keys.Alt | Keys.Down))
        {
            _altUsedForVolume = true;
            StepVolume(keyData == (Keys.Alt | Keys.Up) ? 1 : -1);
            return true;
        }

        // 오디오 레이아웃에서 재생 목록에 입력 포커스가 있으면 위/아래 화살표는 목록 안의 항목 이동(목록이 직접 처리)
        if (keyData is Keys.Up or Keys.Down && _layout == ViewLayout.Audio && _playlistPanel.ContainsFocus)
            return base.ProcessCmdKey(ref msg, keyData);

        // 위/아래 화살표: 볼륨 조절(파일을 열지 않았어도 동작)
        if (!_menu.Focused && keyData is Keys.Up or Keys.Down)
        {
            StepVolume(keyData == Keys.Up ? 1 : -1);
            return true;
        }

        if (_engine != null && !_menu.Focused)
        {
            switch (keyData)
            {
                // F/Enter: 동영상 전체 화면 켜기/끄기
                case Keys.F or Keys.Enter when _engine.HasVideo && _layout == ViewLayout.Video: ToggleFullScreen(); return true;
                // [ / ]: 구간 삭제를 켰을 때 지금 보이는 프레임을 구간의 시작/끝으로
                case Keys.OemOpenBrackets when CutVisible: SetCutEdge(start: true); return true;
                case Keys.OemCloseBrackets when CutVisible: SetCutEdge(start: false); return true;
                case Keys.Left: SeekRelative(-5); return true;
                case Keys.Right: SeekRelative(5); return true;

                // 일시정지 중 프레임 단위 이동: Ctrl + > (.) / Ctrl + < (,)  — Shift를 함께 눌러도 동작
                case Keys.Control | Keys.OemPeriod:
                case Keys.Control | Keys.Shift | Keys.OemPeriod:
                    if (_engine.IsPaused) _engine.StepForward();
                    return true;
                case Keys.Control | Keys.Oemcomma:
                case Keys.Control | Keys.Shift | Keys.Oemcomma:
                    if (_engine.IsPaused) _engine.StepBackward();
                    return true;
            }
        }
        // 영상을 닫은 뒤에도 전체 화면에서 빠져나올 수 있도록 엔진과 무관하게 처리
        if (_fullScreen && (keyData is Keys.Escape or Keys.F || (keyData == Keys.Enter && _layout == ViewLayout.Video)))
        {
            ToggleFullScreen();
            return true;
        }
        // 전체 화면에서만: 맨 앞(top window) 고정 켜기/끄기
        if (_fullScreen && keyData == Keys.T)
        {
            TopMost = !TopMost;
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>F 키로 전체 화면에 들어갈 수 있는 상태인지: 비디오 레이아웃에서 동영상이 열려 있거나, 이미지 레이아웃에서 이미지를 보고 있음.</summary>
    private bool CanEnterFullScreen =>
        (_layout == ViewLayout.Video && _engine is { HasVideo: true }) ||
        (_layout == ViewLayout.Image && _imagePath != null);

    private bool _altUsedForVolume; // 지금 누르고 있는 Alt를 볼륨 조절에 썼는지

    protected override void WndProc(ref Message m)
    {
        if (_taskbarButtons.HandleMessage(ref m)) return;
        if (DeskInfoTheme.TryReadTheme(m, out bool deskInfoDark))
        {
            DeskInfoRegistration.OnDeskInfoWindow(m.LParam); // lParam = DeskInfo 창 핸들(테마 모드와 관계없이)
            OnDeskInfoTheme(deskInfoDark);
            return;
        }

        const int WM_SYSCOMMAND = 0x0112, SC_MAXIMIZE = 0xF030, SC_KEYMENU = 0xF100;
        // Alt+위/아래로 볼륨을 바꾼 뒤 Alt를 떼면 Windows는 Alt만 누른 것으로 보고 메뉴를 활성화하므로 막는다.
        if (m.Msg == WM_SYSCOMMAND && (int)(m.WParam.ToInt64() & 0xFFF0) == SC_KEYMENU && m.LParam == 0 && _altUsedForVolume)
        {
            _altUsedForVolume = false;
            return;
        }
        // 제목 표시줄의 최대화 버튼(시스템 메뉴의 "최대화" 포함): F 키처럼 프레임 없는 전체 화면으로 바꾼다.
        // 전체 화면으로 볼 내용이 없으면(F 키가 동작하지 않는 상태) 보통의 최대화를 한다.
        // 제목 표시줄 더블 클릭(0xF032)이나 화면 위쪽으로 끌어 붙이기는 그대로 보통의 최대화다.
        if (m.Msg == WM_SYSCOMMAND && (int)(m.WParam.ToInt64() & 0xFFFF) == SC_MAXIMIZE && !_fullScreen && CanEnterFullScreen)
        {
            ToggleFullScreen();
            return;
        }
        base.WndProc(ref m);
    }

    /// <summary>
    /// 창 테두리·메뉴·컨트롤 막대·상태바 없이 화면 전체를 덮도록 전환/복원.
    /// 맨 앞 고정(TopMost)은 하지 않으며, 전체 화면 중 T 키로 따로 켜고 끈다. 복원 시에는 해제한다.
    /// </summary>
    private void ToggleFullScreen()
    {
        SuspendLayout();
        if (!_fullScreen)
        {
            _restoreState = WindowState;
            // 최대화 상태에서는 테두리를 없애도 작업 표시줄 영역을 피해 배치되므로 Normal로 바꾼 뒤 처리한다.
            if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
            _restoreBounds = Bounds;

            _menu.Visible = false;
            _controlBar.Visible = false;
            _status.Visible = false;
            _playlistPanel.Visible = false;
            _imagesPanel.Visible = false;
            FormBorderStyle = FormBorderStyle.None;
            Bounds = Screen.FromControl(this).Bounds;
            _fullScreen = true;
            if (_layout != ViewLayout.Image) FloatControlBar();
            StartExitButtonWatch();
        }
        else
        {
            _fullScreen = false;
            StopExitButtonWatch();
            UnfloatControlBar();
            TopMost = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = _restoreBounds;
            _menu.Visible = true;
            _controlBar.Visible = _layout != ViewLayout.Image;
            _status.Visible = true;
            _playlistPanel.Visible = _layout == ViewLayout.Audio;
            _imagesPanel.Visible = _layout == ViewLayout.Image;
            WindowState = _restoreState;
        }
        ResumeLayout(true);
        Activate();
    }

    #region 구간 삭제

    private bool CanCut => _layout == ViewLayout.Video && _engine is { HasVideo: true, Duration: > 0 };
    private bool CutVisible => _cutMode && CanCut;

    private void SetCutMode(bool on)
    {
        if (on && _engine != null && _cutPath == null)
        {
            // 처음에는 지금 위치부터 전체의 10%(끝에 가까우면 그만큼 앞에서부터)
            double length = _engine.Duration * 0.1;
            double start = Math.Min(_engine.Position, _engine.Duration - length);
            _cutPath = _currentPath;
            _cutBar.SetRange(_engine.Duration, start, start + length);
        }
        _cutMode = on;
        UpdateCutUi();
        // 전체 화면에서 올라와 있는 막대는 바뀐 높이에 맞춘다.
        if (_barFloating && _barHost is { Raised: true })
            _barHost.Raise(this, Bounds, _controlBar.GetPreferredSize(new Size(Bounds.Width, 0)).Height);
    }

    private void UpdateCutUi()
    {
        bool show = CutVisible;
        _controlBar.SuspendLayout();
        _cutButton.Visible = CanCut;
        foreach (Control c in new Control[] { _cutStartButton, _cutEndButton, _cutBar, _cutLabel, _cutSaveButton }) c.Visible = show;
        _controlBar.ResumeLayout(true);
    }

    private static string FormatCutTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss\.f") : t.ToString(@"mm\:ss\.f");
    }

    private void UpdateCutLabel()
    {
        string text = $"{FormatCutTime(_cutBar.Start)} ~ {FormatCutTime(_cutBar.End)}";
        bool any = false;
        if (_engine != null)
        {
            (long first, long last) = CutFrames(_engine);
            any = last >= first;
            text += any ? $"\n프레임 {first} ~ {last}" : "\n프레임 없음";
        }
        _cutLabel.Text = text;
        _cutSaveButton.Enabled = any;
    }

    /// <summary>지워질 첫 프레임과 마지막 프레임 번호(둘 다 지워진다). 지워질 프레임이 없으면 last가 first보다 작다.</summary>
    private (long First, long Last) CutFrames(MediaEngine engine) =>
        (engine.FirstFrameFrom(_cutBar.Start), engine.FirstFrameFrom(_cutBar.End) - 1);

    /// <summary>지금 보이는 프레임을 구간의 첫/마지막 프레임으로.</summary>
    private void SetCutEdge(bool start)
    {
        if (_engine != null && CutVisible) SetCutFrame(_engine, start, _engine.CurrentFrame);
    }

    /// <summary>frame을 지워질 첫/마지막 프레임으로 정한다. 반대쪽을 넘어가면 그 프레임 하나만 남는 구간이 된다.</summary>
    private void SetCutFrame(MediaEngine engine, bool start, long frame)
    {
        double before = engine.FrameBoundary(frame), after = engine.FrameBoundary(frame + 1);
        if (start) _cutBar.SetRange(engine.Duration, before, Math.Max(after, _cutBar.End));
        else _cutBar.SetRange(engine.Duration, Math.Min(before, _cutBar.Start), after);
    }

    /// <summary>구간의 시작/끝을 프레임 번호로 입력받고, 확인하면 그 프레임으로 이동한다.</summary>
    private void AskCutFrame(bool start)
    {
        if (_engine == null || !CutVisible) return;
        MediaEngine engine = _engine;
        engine.Pause(); // 창이 떠 있는 동안 "지금 화면"이 바뀌지 않게
        UpdateButtons();
        (long first, long last) = CutFrames(engine);
        long shown = engine.CurrentFrame;
        bool previewed = false;
        using var dlg = new FrameNumberForm(start ? "구간 시작" : "구간 끝",
            start ? "지울 구간의 첫 프레임 번호" : "지울 구간의 마지막 프레임 번호",
            Math.Clamp(start ? first : last, 1, engine.FrameCount), shown, engine.FrameCount, _settings.DarkTheme);
        dlg.PreviewRequested += frame =>
        {
            if (_engine != engine) return;
            previewed = true;
            PreviewCutEdge(engine.FrameBoundary(frame), done: true);
        };
        DialogResult result = dlg.ShowDialog(this);
        if (_engine != engine) return;
        if (result != DialogResult.OK)
        {
            if (previewed) PreviewCutEdge(engine.FrameBoundary(shown), done: true); // 취소하면 원래 화면으로
            return;
        }
        SetCutFrame(engine, start, dlg.Frame);
        PreviewCutEdge(engine.FrameBoundary(dlg.Frame), done: true);
    }

    /// <summary>손잡이를 끄는 동안 그 위치의 화면을 보여 준다(재생 중이면 일시정지).</summary>
    private void PreviewCutEdge(double position, bool done)
    {
        if (_engine == null) return;
        if (!_engine.IsPaused)
        {
            _engine.Pause();
            UpdateButtons();
        }
        // 끄는 동안 탐색을 너무 자주 하면 화면이 나오기 전에 다음 탐색이 덮으므로 간격을 둔다.
        long now = Environment.TickCount64;
        if (!done && now - _cutPreviewTicks < 150) return;
        _cutPreviewTicks = now;
        _engine.Seek(position);
        _seekBar.Value = position;
    }

    /// <summary>지정한 구간을 뺀 나머지를 새 파일로 저장한다. 원본 파일은 바꾸지 않는다.</summary>
    private async Task SaveWithoutCutAsync()
    {
        if (_engine == null || _currentPath == null || !CutVisible) return;
        string input = _currentPath;
        double from = _cutBar.Start, to = _cutBar.End, duration = _engine.Duration;
        if (from <= 0.01 && to >= duration - 0.01)
        {
            MessageBox.Show(this, "구간이 동영상 전체입니다. 남길 부분이 있도록 구간을 줄여 주세요.", "구간 삭제",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _engine.Pause();
        UpdateButtons();

        // 빠른 저장은 키프레임에서만 이어 붙일 수 있으므로, 실제로 지워질 구간을 먼저 알아내 보여 준다.
        VideoCutter.Cut? fast = null;
        _cutSaveButton.Enabled = false;
        try { fast = await Task.Run(() => VideoCutter.FindFastCut(input, from, to)); }
        catch { /* 빠른 저장만 못 쓴다 */ }
        if (IsDisposed) return;
        UpdateCutLabel(); // 버튼을 다시 켠다
        if (!string.Equals(input, _currentPath, StringComparison.OrdinalIgnoreCase)) return;

        var exactButton = new TaskDialogCommandLinkButton("정확하게 저장",
            "지정한 구간 그대로 지웁니다. 영상을 다시 인코딩하므로 시간이 걸립니다.");
        var fastButton = new TaskDialogCommandLinkButton("빠르게 저장 (화질 그대로)", fast == null
            ? "이어 붙일 수 있는 위치(키프레임)가 없어 쓸 수 없습니다."
            : "다시 인코딩하지 않습니다. 실제로 지워지는 구간: "
              + $"{FormatCutTime(fast.RemoveFrom)} ~ {FormatCutTime(Math.Min(fast.ResumeAt, duration))}") { Enabled = fast != null };
        TaskDialogButton choice = TaskDialog.ShowDialog(this, new TaskDialogPage
        {
            Caption = "구간 삭제",
            Heading = $"{FormatCutTime(from)} ~ {FormatCutTime(to)} 구간을 지우고 저장합니다.",
            Text = "새 파일로 저장하며 원본 파일은 바뀌지 않습니다.",
            Buttons = { exactButton, fastButton, TaskDialogButton.Cancel },
            AllowCancel = true,
        });
        if (choice != exactButton && choice != fastButton) return;
        bool exact = choice == exactButton;

        // 다시 인코딩한 영상(H.264/HEVC)을 담기 어려운 형식은 mkv로 저장한다.
        string ext = Path.GetExtension(input).ToLowerInvariant();
        if (exact && ext is not (".mp4" or ".m4v" or ".mov" or ".mkv" or ".ts")) ext = ".mkv";
        using var dlg = new SaveFileDialog
        {
            Title = "구간을 삭제한 동영상 저장",
            InitialDirectory = Path.GetDirectoryName(input),
            FileName = Path.GetFileNameWithoutExtension(input) + "_cut" + ext,
            Filter = $"동영상 (*{ext})|*{ext}",
            DefaultExt = ext.TrimStart('.'),
            AddExtension = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        string output = dlg.FileName;
        if (!string.Equals(Path.GetExtension(output), ext, StringComparison.OrdinalIgnoreCase))
        {
            // 저장 형식은 확장자로 정해진다.
            MessageBox.Show(this, $"이 동영상은 {ext} 형식으로만 저장할 수 있습니다.", "구간 삭제",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.Equals(Path.GetFullPath(output), Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "원본 파일에는 덮어쓸 수 없습니다. 다른 이름으로 저장해 주세요.", "구간 삭제",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        VideoCutter.Cut cut = exact ? new VideoCutter.Cut(from, to >= duration - 0.01 ? double.PositiveInfinity : to) : fast!;
        using (var progress = new DownloadProgressForm("구간 삭제", $"저장하는 중: {Path.GetFileName(output)}", 1000,
            (p, cancel) => Task.Run(() => VideoCutter.Save(input, output, cut, exact, p, cancel), cancel),
            _settings.DarkTheme, done => $"{done / 10.0:0.0}%"))
        {
            DialogResult result = progress.ShowDialog(this);
            if (result == DialogResult.Abort)
                MessageBox.Show(this, $"저장하지 못했습니다.\n\n{progress.ErrorMessage}", "구간 삭제", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (result != DialogResult.OK) return;
        }
        if (MessageBox.Show(this, $"저장했습니다.\n\n{output}\n\n지금 열까요?", "구간 삭제",
            MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
            OpenFile(output);
    }

    #endregion

    #region 전체 화면 해제 버튼

    private void StartExitButtonWatch()
    {
        if (_exitButtonTimer == null)
        {
            _exitButtonTimer = new System.Windows.Forms.Timer { Interval = 100 };
            _exitButtonTimer.Tick += (_, _) => UpdateExitButton();
        }
        _exitButtonTimer.Start();
    }

    private void StopExitButtonWatch()
    {
        _exitButtonTimer?.Stop();
        _exitButton?.Hide();
        _barHost?.HideNow();
    }

    /// <summary>전체 화면에 들어갈 때: 컨트롤 막대를 메인 창에서 떼어 밀려 올라오는 창(_barHost)으로 옮긴다.</summary>
    private void FloatControlBar()
    {
        if (_barFloating) return;
        _barHost ??= new FullScreenBarHost();
        _barHost.BackColor = BackColor; // 막대의 배경/글자색은 부모 것을 따르므로 메인 창과 맞춘다
        _barHost.ForeColor = ForeColor;
        _barHost.Font = Font;
        _barChildIndex = Controls.GetChildIndex(_controlBar);
        Controls.Remove(_controlBar);
        _controlBar.Dock = DockStyle.Top;
        _barHost.Controls.Add(_controlBar);
        _controlBar.Visible = true;
        _barFloating = true;
    }

    /// <summary>전체 화면에서 나올 때: 컨트롤 막대를 메인 창의 원래 자리(아래쪽 도킹)로 되돌린다.</summary>
    private void UnfloatControlBar()
    {
        if (!_barFloating || _barHost == null) return;
        _barHost.HideNow();
        _barHost.Controls.Remove(_controlBar);
        _barFloating = false;
        _controlBar.Visible = false; // 호출한 쪽(ToggleFullScreen)이 레이아웃에 맞게 다시 보인다
        _controlBar.Dock = DockStyle.Bottom;
        Controls.Add(_controlBar);
        Controls.SetChildIndex(_controlBar, _barChildIndex);
    }

    /// <summary>
    /// 전체 화면 동안 주기적으로: 마우스가 화면 맨 아래에 닿으면 컨트롤 막대를 밀어 올리고,
    /// 마우스가 막대를 벗어난 지 2초가 지나면 내린다. 막대를 끌고 있는 동안(탐색/볼륨)에는 내리지 않는다.
    /// </summary>
    private void UpdateFloatingBar(Point cursor, Rectangle screen)
    {
        if (!_barFloating || _barHost == null) return;

        bool overBar = _barHost.Visible && _barHost.Bounds.Contains(cursor);
        bool atBottom = ActiveForm == this && cursor.X >= screen.Left && cursor.X < screen.Right
            && cursor.Y < screen.Bottom && cursor.Y >= screen.Bottom - LogicalToDeviceUnits(3);
        bool dragging = _barHost.Visible && MouseButtons != MouseButtons.None;

        if (atBottom || overBar || dragging)
        {
            _barLowerAt = DateTime.UtcNow + BarLingerDuration;
            if (atBottom && !_barHost.Raised)
                _barHost.Raise(this, screen, _controlBar.GetPreferredSize(new Size(screen.Width, 0)).Height);
        }
        else if (_barHost.Raised && DateTime.UtcNow >= _barLowerAt)
        {
            _barHost.Lower();
        }
    }

    /// <summary>
    /// 전체 화면 동안 주기적으로: 마우스가 화면 맨 위에 닿으면 'X' 버튼을 띄우고, 마지막으로 닿은 때부터 5초 뒤에 숨긴다.
    /// 마우스가 버튼 위에 있는 동안에는 숨기지 않는다. 다른 프로그램이 앞에 있을 때는 띄우지 않는다.
    /// </summary>
    private void UpdateExitButton()
    {
        if (!_fullScreen || IsDisposed) { StopExitButtonWatch(); return; }

        Point cursor = Cursor.Position;
        Rectangle screen = Bounds;
        UpdateFloatingBar(cursor, screen);
        bool overButton = _exitButton is { Visible: true } && _exitButton.Bounds.Contains(cursor);
        bool atTop = ActiveForm == this && cursor.X >= screen.Left && cursor.X < screen.Right
            && cursor.Y >= screen.Top && cursor.Y < screen.Top + LogicalToDeviceUnits(3);

        if (atTop || overButton)
        {
            _exitButtonHideAt = DateTime.UtcNow + ExitButtonDuration;
            if (atTop)
            {
                if (_exitButton == null)
                {
                    _exitButton = new FullScreenExitButton();
                    // 클릭 처리 중에 버튼 창을 숨기지 않도록 전환은 메시지 처리가 끝난 뒤에 한다.
                    _exitButton.Click += (_, _) => BeginInvoke(() => { if (_fullScreen) ToggleFullScreen(); });
                }
                _exitButton.ShowAt(this, screen, DeviceDpi);
            }
        }
        else if (_exitButton is { Visible: true } && DateTime.UtcNow >= _exitButtonHideAt)
        {
            _exitButton.Hide();
        }
    }

    #endregion

    private void UpdateButtons()
    {
        bool has = _engine != null;
        _playButton.Enabled = has;
        _stopButton.Enabled = has;
        _playButton.Text = has && !_engine!.IsPaused && !_engine.IsEnded ? "❚❚" : "▶";
        UpdateTaskbarButtons();
    }

    private void UpdateTimeline()
    {
        if (_engine == null)
        {
            _timeLabel.Text = FormatTime(0) + " / " + FormatTime(0);
            return;
        }
        double pos = _engine.IsEnded ? _engine.Duration : _engine.Position;
        if (!_seekBar.IsDragging) _seekBar.Value = pos;
        _timeLabel.Text = FormatTime(_seekBar.IsDragging ? _seekBar.Value : pos) + " / " + FormatTime(_engine.Duration);
    }

    private void UpdateCodecStatus()
    {
        if (_engine == null) return;
        var parts = new List<string>();
        if (_engine.HasVideo) parts.Add("비디오: " + _engine.VideoCodecText);
        if (!string.IsNullOrEmpty(_engine.AudioCodecText)) parts.Add("오디오: " + _engine.AudioCodecText);
        _codecLabel.Text = string.Join("   |   ", parts);
    }

    private static string FormatTime(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }

    #endregion

    #region 메뉴 동작

    /// <summary>보기 > 테마에서 고른 것. 기본이면 DeskInfo에 다시 물어 답이 오면 그 테마로 바꾼다(그때까지는 지금 테마 유지).</summary>
    private void SetThemeMode(ThemeMode mode)
    {
        _settings.ThemeMode = mode;
        if (mode == ThemeMode.Default) DeskInfoTheme.Request(Handle);
        SetDarkTheme(mode == ThemeMode.Default ? _settings.DarkTheme : mode == ThemeMode.Dark);
    }

    /// <summary>DeskInfo가 알려 준 테마. 테마가 기본일 때만 따른다.</summary>
    private void OnDeskInfoTheme(bool dark)
    {
        if (_settings.ThemeMode == ThemeMode.Default && dark != _settings.DarkTheme) SetDarkTheme(dark);
    }

    private void SetDarkTheme(bool dark)
    {
        _settings.DarkTheme = dark;
        _settings.Save();
        // 설정을 함께 쓰므로 열려 있는 모든 창에 적용한다.
        foreach (MainForm window in PlayerContext.Current?.Windows ?? new[] { this })
            window.ApplyTheme();
    }

    private void UpdateThemeItems()
    {
        foreach ((ThemeMode mode, ToolStripMenuItem item) in _themeItems)
            item.Checked = mode == _settings.ThemeMode;
    }

    /// <summary>공유 설정의 테마를 이 창에 적용한다.</summary>
    public void ApplyTheme()
    {
        UpdateThemeItems();
        Theme.Apply(this, _settings.DarkTheme);
        Invalidate(true);
    }

    #region 여러 창 / 단일 인스턴스

    /// <summary>Ctrl+N으로 새 창을 띄울 때: 원래 창과 같은 크기와 레이아웃으로, 조금 비껴서 띄운다.</summary>
    public void CopyWindowStateFrom(MainForm other)
    {
        Rectangle bounds = other.WindowState == FormWindowState.Normal ? other.Bounds : other.RestoreBounds;
        int offset = LogicalToDeviceUnits(30);
        Rectangle work = Screen.FromRectangle(bounds).WorkingArea;
        var location = new Point(bounds.X + offset, bounds.Y + offset);
        if (location.X + bounds.Width > work.Right || location.Y + bounds.Height > work.Bottom)
            location = new Point(work.Left + offset, work.Top + offset); // 화면 밖으로 나가면 왼쪽 위로
        StartPosition = FormStartPosition.Manual;
        Bounds = new Rectangle(location, bounds.Size);
        SetLayout(other._layout);
    }

    /// <summary>exe를 다시 실행했을 때: 이 창을 복원하고 앞으로 가져온다.</summary>
    public void ActivateFromExternal()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
        SetForegroundWindow(Handle);
    }

    /// <summary>exe를 파일과 함께 다시 실행했을 때(탐색기 연결 프로그램 등) 이 창에서 연다.</summary>
    public void OpenFromExternal(string path) => OpenFile(path);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    #endregion

    private void ShowSettings()
    {
        using var dlg = new SettingsForm(_settings, _settings.DarkTheme);
        if (dlg.ShowDialog(this) != DialogResult.OK) return;

        bool changed = dlg.HardwareAcceleration != _settings.HardwareAcceleration;
        _settings.HardwareAcceleration = dlg.HardwareAcceleration;
        _settings.Save();

        // Run at startup: 바뀌었을 때만 레지스트리(HKCU\...\Run)에 등록/해제
        if (dlg.RunAtStartup != StartupRegistration.IsEnabled())
        {
            try
            {
                StartupRegistration.SetEnabled(dlg.RunAtStartup);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "시작 프로그램 설정을 바꾸지 못했습니다.\n\n" + ex.Message, "MyPlayer",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        // 재생 중이면 현재 위치에서 다시 열어 새 디코더 설정을 바로 적용
        if (changed && _engine != null && _currentPath != null)
        {
            double pos = _engine.Position;
            bool paused = _engine.IsPaused, listMode = _videoListMode;
            if (OpenFile(_currentPath, pos, paused, keepLayout: true, audioOnly: _engine.AudioOnly))
                _videoListMode = listMode;
        }
    }

    /// <summary>csproj의 Version(예: 1.0.40).</summary>
    private static readonly string AppVersion = Assembly.GetExecutingAssembly().GetName().Version is { } v
        ? $"{v.Major}.{v.Minor}.{v.Build}" : "?";

    /// <summary>제목 표시줄에 쓰는 프로그램 이름(버전 포함). 새 버전이 있으면 함께 알린다.</summary>
    private static string AppTitle => Updater.NewerRelease is { } newer
        ? $"MyPlayer {AppVersion}  [새 버전 {newer.Version} 있음 - 도움말 > 최신 버전 업데이트]"
        : $"MyPlayer {AppVersion}";

    private string? _titleFile; // 제목 앞에 붙는 파일 이름(없으면 null)

    /// <summary>제목 표시줄: "파일 이름 - MyPlayer 버전" 또는 "MyPlayer 버전".</summary>
    private void SetTitle(string? fileName)
    {
        _titleFile = fileName;
        Text = fileName != null ? $"{fileName} - {AppTitle}" : AppTitle;
    }

    /// <summary>새 버전 확인 결과가 바뀌었을 때 제목을 다시 만든다.</summary>
    public void RefreshTitle() => SetTitle(_titleFile);

    /// <summary>
    /// 도움말 > 최신 버전 업데이트: GitHub에서 최신 릴리스를 확인하고, 새 버전이면 내려받아 설치한 뒤 MyPlayer를 끝낸다.
    /// </summary>
    private async Task UpdateToLatestAsync()
    {
        Updater.ReleaseInfo latest;
        UseWaitCursor = true;
        try
        {
            latest = await Updater.CheckAsync();
        }
        catch (Exception ex)
        {
            ThemedMessageBox.Show(this, _settings.DarkTheme, "최신 버전을 확인하지 못했습니다.\n\n" + ex.Message, "MyPlayer 업데이트",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        finally
        {
            UseWaitCursor = false;
        }

        if (latest.Version <= Updater.CurrentVersion)
        {
            ThemedMessageBox.Show(this, _settings.DarkTheme, $"최신 버전을 사용하고 있습니다.\n\n현재 버전: {AppVersion}\nGitHub 최신 버전: {latest.Version}",
                "MyPlayer 업데이트", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        Updater.Asset? asset = Updater.AssetFor(latest);
        if (asset == null)
        {
            ThemedMessageBox.Show(this, _settings.DarkTheme, $"새 버전 {latest.Version}의 설치 파일이 릴리스에 없습니다.\n\n{latest.PageUrl}", "MyPlayer 업데이트",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        string how = Updater.IsPackaged
            ? "내려받은 MSIX 패키지를 앱 설치 관리자로 엽니다."
            : "설치하는 동안 MyPlayer가 종료되고, 끝나면 다시 실행됩니다.";
        if (ThemedMessageBox.Show(this, _settings.DarkTheme,
                $"새 버전이 있습니다.\n\n현재 버전: {AppVersion}\n새 버전: {latest.Version}\n\n" +
                $"내려받아 설치할까요? ({asset.Size / 1048576.0:0.0} MB)\n{how}",
                "MyPlayer 업데이트", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;

        string? file = null;
        using (var download = new DownloadProgressForm(
                   "MyPlayer - 업데이트 내려받기",
                   $"MyPlayer {latest.Version}을(를) GitHub에서 내려받습니다.\n{asset.Name}",
                   asset.Size,
                   async (progress, cancel) => file = await Updater.DownloadAsync(asset, progress, cancel),
                   _settings.DarkTheme))
        {
            DialogResult result = download.ShowDialog(this);
            if (result == DialogResult.Abort)
                ThemedMessageBox.Show(this, _settings.DarkTheme, "업데이트를 내려받지 못했습니다.\n\n" + download.ErrorMessage, "MyPlayer 업데이트",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (result != DialogResult.OK || file == null) return;
        }

        try
        {
            Updater.StartInstall(file);
        }
        catch (Exception ex)
        {
            // 관리자 권한 요청(UAC)을 거절한 경우도 여기로 온다.
            ThemedMessageBox.Show(this, _settings.DarkTheme, "업데이트를 설치하지 못했습니다.\n\n" + ex.Message, "MyPlayer 업데이트",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Application.Exit(); // 모든 창을 닫아 설치 스크립트(또는 앱 설치 관리자)가 파일을 바꿀 수 있게 한다.
    }

    private void ShowAbout()
    {
        MessageBox.Show(this,
            $"MyPlayer  버전 {AppVersion}\n\n" +
            "FFmpeg 기반 동영상 플레이어\n\n" +
            $"FFmpeg {FFmpegLoader.Version} (FFmpeg.AutoGen)\n" +
            $".NET {Environment.Version}",
            "MyPlayer 정보", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    #endregion

    #region 끌어다 놓기

    private void OnDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
            e.Effect = DragDropEffects.Copy;
    }

    private void OnDragDrop(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
            OpenFile(files[0]);
    }

    #endregion
}
