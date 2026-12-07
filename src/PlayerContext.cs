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

    public PlayerContext(string? fileToOpen)
    {
        Current = this;
        OpenWindow(fileToOpen, null);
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
