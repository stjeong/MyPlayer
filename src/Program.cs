namespace MyPlayer;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string? file = args.Length > 0 ? args[0] : null;

        // 단일 인스턴스: 이미 실행 중이면 그 창을 앞으로 가져오고(파일이 있으면 그 창에서 열고) 종료한다.
        if (!SingleInstance.TryBecomePrimary())
        {
            if (SingleInstance.SendToPrimary(file)) return;
            // 기존 인스턴스가 응답하지 않으면(멈춤 등) 이번 실행을 그대로 이어 간다.
        }

        // 탐색기 "연결 프로그램" 목록에 이 실행 파일이 등록돼 있지 않으면 등록한다(실패해도 실행은 계속).
        ShellRegistration.EnsureRegistered();

        // csproj의 ApplicationHighDpiMode(PerMonitorV2) 설정이 여기서 적용된다.
        ApplicationConfiguration.Initialize();

        // 첫 실행 등으로 FFmpeg DLL이 없으면(릴리스 빌드는 포함하지 않음) GitHub 저장소에서 내려받는다.
        if (FFmpegLoader.FindLibraryDir() == null)
        {
            string target = FFmpegDownloader.ChooseTargetDir();
            using var download = new DownloadProgressForm(
                "MyPlayer - FFmpeg 내려받기",
                "FFmpeg 라이브러리가 없어 GitHub에서 내려받습니다(처음 한 번).\n저장 위치: " + target,
                FFmpegDownloader.TotalBytes,
                (progress, cancel) => FFmpegDownloader.DownloadAsync(target, progress, cancel),
                PlayerContext.Settings.DarkTheme);
            if (download.ShowDialog() == DialogResult.Abort)
                MessageBox.Show("FFmpeg 라이브러리를 내려받지 못했습니다.\n\n" + download.ErrorMessage,
                    "MyPlayer", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        try
        {
            FFmpegLoader.Initialize();
        }
        catch (Exception ex)
        {
            MessageBox.Show("FFmpeg 라이브러리를 불러오지 못했습니다.\n\n" + ex.Message +
                "\n\nFFmpeg 7.1 공유 라이브러리(x64) DLL을 다음 폴더 중 하나에 넣어 주세요.\n" +
                "  " + Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin") + "\n" +
                "  " + FFmpegLoader.UserLibraryDir,
                "MyPlayer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var context = new PlayerContext(file);
        SingleInstance.StartServer(path => context.HandleExternalRequest(path));
        // DeskInfo 등록은 DeskInfo가 WM_USER_SET_CURRENT_THEME으로 창 핸들을 알려 줄 때(MainForm.WndProc) 한다.
        try
        {
            Application.Run(context);
        }
        finally
        {
            DeskInfoRegistration.Remove();
        }
    }
}
