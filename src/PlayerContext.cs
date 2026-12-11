namespace MyPlayer;

/// <summary>
/// 한 프로세스 안의 여러 메인 창(Ctrl+N)을 관리한다. 마지막 창이 닫히면 프로그램을 끝낸다.
/// 설정, 오디오 재생 목록, 최근 이미지 목록은 모든 창이 같은 인스턴스를 함께 쓴다
/// (창마다 따로 읽으면 저장할 때 서로 덮어쓴다).
/// </summary>
internal sealed class PlayerContext : ApplicationContext
{
    public static AppSettings Settings { get; } = AppSettings.Load();
    public static Playlist Playlist { get; } = Playlist.Load();
    public static RecentImages RecentImages { get; } = RecentImages.Load();

    public static PlayerContext? Current { get; private set; }

    private readonly List<MainForm> _windows = new();
    private MainForm? _lastActive;

    // 최신 버전 확인: 시작하고 잠시 뒤 한 번, 그 뒤로는 하루마다
    private static readonly TimeSpan FirstUpdateCheckDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan UpdateCheckInterval = TimeSpan.FromDays(1);
    private readonly System.Windows.Forms.Timer _updateTimer = new();

    public PlayerContext(string? fileToOpen)
    {
        Current = this;
        OpenWindow(fileToOpen, null);

        // 새 버전을 찾으면 모든 창의 제목 표시줄에 알린다(확인은 작업 스레드에서 끝날 수 있으므로 UI 스레드로 넘김).
        Updater.NewerReleaseChanged += () =>
        {
            MainForm? any = _windows.FirstOrDefault(w => w.IsHandleCreated && !w.IsDisposed);
            any?.BeginInvoke(() => { foreach (MainForm w in _windows) w.RefreshTitle(); });
        };
        _updateTimer.Interval = (int)FirstUpdateCheckDelay.TotalMilliseconds;
        _updateTimer.Tick += async (_, _) =>
        {
            _updateTimer.Interval = (int)UpdateCheckInterval.TotalMilliseconds;
            try { await Updater.CheckAsync(); }
            catch { /* 오프라인 등: 조용히 넘어가고 다음 주기에 다시 확인 */ }
        };
        _updateTimer.Start();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _updateTimer.Dispose();
        base.Dispose(disposing);
    }

    public IReadOnlyList<MainForm> Windows => _windows;

    /// <summary>새 메인 창을 연다. owner가 있으면 그 창의 크기/레이아웃을 따르고 조금 비껴서 띄운다.</summary>
    public MainForm OpenWindow(string? fileToOpen, MainForm? like)
    {
        var form = new MainForm(fileToOpen);
        if (like != null) form.CopyWindowStateFrom(like);
        form.Activated += (_, _) => _lastActive = form;
        form.FormClosed += (_, _) =>
        {
            _windows.Remove(form);
            if (_lastActive == form) _lastActive = _windows.LastOrDefault();
            if (_windows.Count == 0) ExitThread();
        };
        _windows.Add(form);
        _lastActive = form;
        form.Show();
        return form;
    }

    /// <summary>
    /// 다른 인스턴스(exe 재실행)에서 넘어온 요청: 마지막으로 활성화된 창을 앞으로 가져오고, 파일이 있으면 연다.
    /// 작업 스레드에서 호출되므로 UI 스레드로 넘긴다.
    /// </summary>
    public void HandleExternalRequest(string? file)
    {
        MainForm? target = _lastActive ?? _windows.LastOrDefault();
        if (target == null || target.IsDisposed || !target.IsHandleCreated) return;
        target.BeginInvoke(() =>
        {
            target.ActivateFromExternal();
            if (!string.IsNullOrEmpty(file)) target.OpenFromExternal(file);
        });
    }
}
