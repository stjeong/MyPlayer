using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MyPlayer;

/// <summary>
/// 윈도우 탐색기 우클릭 메뉴의 "연결 프로그램(Open with)" 목록에 MyPlayer를 등록한다.
/// 현재 사용자(HKCU)에만 쓰므로 관리자 권한이 필요 없고, 기본 연결 프로그램은 바꾸지 않는다.
/// </summary>
internal static class ShellRegistration
{
    public const string ProgId = "MyPlayer.Video";

    /// <summary>열기 대화 상자의 "모든 미디어" 필터와 같은 목록.</summary>
    public static readonly string[] Extensions = { ".mp4", ".m4v", ".mov", ".mkv", ".avi", ".webm", ".wmv", ".ts", ".mp3",
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff" };

    private static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;
    private static string Command => $"\"{ExePath}\" \"%1\"";

    /// <summary>
    /// 이 실행 파일 경로로 등록돼 있지 않으면(처음 실행, 또는 exe를 옮김) 등록한다.
    /// 시작을 막지 않도록 오류는 무시한다.
    /// </summary>
    public static void EnsureRegistered()
    {
        try
        {
            if (!IsRegistered()) Register();
        }
        catch
        {
            // 레지스트리 접근 실패 등: 등록 없이 계속 실행
        }
    }

    /// <summary>모든 항목이 현재 실행 파일 경로로 등록돼 있는지.</summary>
    public static bool IsRegistered()
    {
        using RegistryKey? classes = Registry.CurrentUser.OpenSubKey(@"Software\Classes");
        if (classes == null) return false;

        string command = Command;
        using (RegistryKey? cmd = classes.OpenSubKey($@"{ProgId}\shell\open\command"))
            if (!string.Equals(cmd?.GetValue("") as string, command, StringComparison.OrdinalIgnoreCase)) return false;

        using (RegistryKey? cmd = classes.OpenSubKey($@"Applications\{Path.GetFileName(ExePath)}\shell\open\command"))
            if (!string.Equals(cmd?.GetValue("") as string, command, StringComparison.OrdinalIgnoreCase)) return false;

        using (RegistryKey? types = classes.OpenSubKey($@"Applications\{Path.GetFileName(ExePath)}\SupportedTypes"))
        {
            if (types == null) return false;
            string[] names = types.GetValueNames();
            if (Extensions.Any(e => !names.Contains(e, StringComparer.OrdinalIgnoreCase))) return false;
        }

        foreach (string ext in Extensions)
        {
            using RegistryKey? owp = classes.OpenSubKey($@"{ext}\OpenWithProgids");
            if (owp == null || !owp.GetValueNames().Contains(ProgId, StringComparer.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    public static void Register()
    {
        string exe = ExePath;
        string exeName = Path.GetFileName(exe);
        string command = Command;
        string icon = $"\"{exe}\",0";

        using RegistryKey classes = Registry.CurrentUser.CreateSubKey(@"Software\Classes")!;

        // 1) ProgID: 실행 명령과 아이콘
        using (RegistryKey prog = classes.CreateSubKey(ProgId)!)
        {
            prog.SetValue("", "MyPlayer 미디어");
            prog.SetValue("FriendlyTypeName", "MyPlayer 미디어");
            using (RegistryKey di = prog.CreateSubKey("DefaultIcon")!) di.SetValue("", icon);
            using (RegistryKey cmd = prog.CreateSubKey(@"shell\open\command")!) cmd.SetValue("", command);
        }

        // 2) Applications\MyPlayer.exe: "연결 프로그램" 목록에 보일 이름과 지원 형식
        using (RegistryKey app = classes.CreateSubKey($@"Applications\{exeName}")!)
        {
            app.SetValue("FriendlyAppName", "MyPlayer");
            using (RegistryKey cmd = app.CreateSubKey(@"shell\open\command")!) cmd.SetValue("", command);
            using (RegistryKey di = app.CreateSubKey("DefaultIcon")!) di.SetValue("", icon);
            using RegistryKey types = app.CreateSubKey("SupportedTypes")!;
            foreach (string ext in Extensions) types.SetValue(ext, "");
        }

        // 3) 확장자별 OpenWithProgids에 추가(기본 연결 프로그램은 그대로 둔다)
        foreach (string ext in Extensions)
        {
            using RegistryKey owp = classes.CreateSubKey($@"{ext}\OpenWithProgids")!;
            owp.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }

        // 탐색기에 연결 정보가 바뀌었음을 알린다.
        SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero);
    }

    private const int SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
}
