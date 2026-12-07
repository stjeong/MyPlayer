using Microsoft.Win32;

namespace MyPlayer;

/// <summary>
/// "Run at startup": 윈도우 로그인 시 MyPlayer를 자동 실행하도록
/// HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run 에 등록/해제한다(관리자 권한 불필요).
/// 설정 파일에 따로 저장하지 않고 레지스트리가 곧 상태다.
/// </summary>
internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "MyPlayer";

    private static string Command => $"\"{Environment.ProcessPath ?? Application.ExecutablePath}\"";

    /// <summary>지금 실행 파일 경로로 등록돼 있는지(exe를 옮겼으면 false).</summary>
    public static bool IsEnabled()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(ValueName) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>등록(true)하거나 해제(false)한다. 레지스트리 오류는 호출한 쪽으로 던진다.</summary>
    public static void SetEnabled(bool enabled)
    {
        using RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey)!;
        if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
