using System.Runtime.InteropServices;

namespace MyPlayer;

/// <summary>보기 > 테마 메뉴의 선택.</summary>
internal enum ThemeMode
{
    /// <summary>DeskInfo의 "다크 테마" 설정을 따른다(DeskInfo에서 답이 없으면 마지막 테마 유지).</summary>
    Default,
    Light,
    Dark,
}

/// <summary>
/// DeskInfo(D:\Tools\DeskInfo)가 정의한 테마 메시지. 둘 다 RegisterWindowMessage로 등록한 전역 메시지다.
/// <list type="bullet">
/// <item><c>sysnet.DeskInfo.GetCurrentTheme</c>(WM_USER_GET_CURRENT_THEME): wParam에 답을 받을 창의 HWND를 넣어 보내면,
/// DeskInfo가 그 창에 WM_USER_SET_CURRENT_THEME으로 답한다.</item>
/// <item><c>sysnet.DeskInfo.SetCurrentTheme</c>(WM_USER_SET_CURRENT_THEME): wParam 1이면 다크, 0이면 밝은 테마.
/// DeskInfo의 설정이 바뀔 때마다 모든 최상위 창에 브로드캐스트된다.</item>
/// </list>
/// </summary>
internal static class DeskInfoTheme
{
    public static readonly uint WM_USER_GET_CURRENT_THEME = RegisterWindowMessage("sysnet.DeskInfo.GetCurrentTheme");
    public static readonly uint WM_USER_SET_CURRENT_THEME = RegisterWindowMessage("sysnet.DeskInfo.SetCurrentTheme");

    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);

    /// <summary>DeskInfo에 지금 테마를 묻는다. 답은 window로 WM_USER_SET_CURRENT_THEME이 온다.</summary>
    public static void Request(IntPtr window)
    {
        // 응답하지 않는 창이 있어도 막히지 않도록 PostMessage로 보낸다(DeskInfo도 답을 PostMessage로 보낸다).
        if (WM_USER_GET_CURRENT_THEME != 0) PostMessage(HWND_BROADCAST, WM_USER_GET_CURRENT_THEME, window, IntPtr.Zero);
    }

    /// <summary>m이 WM_USER_SET_CURRENT_THEME이면 다크 여부를 돌려준다.</summary>
    public static bool TryReadTheme(in Message m, out bool dark)
    {
        dark = m.WParam != IntPtr.Zero;
        return WM_USER_SET_CURRENT_THEME != 0 && (uint)m.Msg == WM_USER_SET_CURRENT_THEME;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
}
