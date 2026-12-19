using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace MyPlayer;

/// <summary>
/// 실행 중인 동안 DeskInfo에 이 프로세스를 알린다.
/// DeskInfo가 보내는 WM_USER_SET_CURRENT_THEME의 lParam(DeskInfo 창 핸들)을 보관해 두고,
/// 그 창에 WM_COPYDATA로 CMD_ADD_PROGRAM(<c>{"name":"MyPlayer","pid":N}</c>)을, 끝날 때 CMD_DEL_PROGRAM(<c>{"pid":N}</c>)을 보낸다.
/// DeskInfo 창을 모르거나 전송에 실패하면 아무것도 하지 않는다(MyPlayer 실행에는 영향 없음).
/// </summary>
internal static class DeskInfoRegistration
{
    // D:\Tools\DeskInfo\src\MainForm.CopyData.cs의 상수와 같아야 한다.
    private const int CMD_ADD_PROGRAM = 1;
    private const int CMD_DEL_PROGRAM = 2;

    private const int WM_COPYDATA = 0x004A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint SendTimeoutMs = 2000;

    /// <summary>WM_USER_SET_CURRENT_THEME의 lParam으로 받은 DeskInfo 창 핸들(아직 못 받았으면 0).</summary>
    public static IntPtr DeskInfoWindow { get; private set; }

    private static IntPtr _addedTo; // CMD_ADD_PROGRAM을 받아 준 DeskInfo 창(0이면 등록 안 됨)

    /// <summary>
    /// WM_USER_SET_CURRENT_THEME을 받았을 때 부른다. lParam의 DeskInfo 창 핸들을 보관하고,
    /// 그 창에 아직 등록하지 않았으면 등록한다(DeskInfo가 다시 시작해 창이 바뀐 경우도 포함).
    /// </summary>
    public static void OnDeskInfoWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !IsDeskInfoWindow(hwnd)) return;
        DeskInfoWindow = hwnd;
        if (_addedTo == hwnd) return;
        string json = $"{{\"name\":\"MyPlayer\",\"pid\":{Environment.ProcessId}}}";
        if (Send(hwnd, CMD_ADD_PROGRAM, json)) _addedTo = hwnd;
    }

    /// <summary>끝날 때 부른다. 등록한 DeskInfo 창에 CMD_DEL_PROGRAM을 보낸다(한 번만).</summary>
    public static void Remove()
    {
        IntPtr hwnd = _addedTo;
        if (hwnd == IntPtr.Zero) return;
        _addedTo = IntPtr.Zero;
        if (IsWindow(hwnd)) Send(hwnd, CMD_DEL_PROGRAM, $"{{\"pid\":{Environment.ProcessId}}}");
    }

    /// <summary>JSON(UTF-8)을 WM_COPYDATA로 보낸다. DeskInfo가 처리했으면(반환값 1) true.</summary>
    private static bool Send(IntPtr hwnd, int command, string json)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(json);
        IntPtr buffer = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, buffer, bytes.Length);
            var data = new COPYDATASTRUCT { dwData = command, cbData = bytes.Length, lpData = buffer };
            // DeskInfo가 응답하지 않아도 막히지 않도록 시간 제한을 둔다.
            IntPtr sent = SendMessageTimeout(hwnd, WM_COPYDATA, IntPtr.Zero, ref data,
                SMTO_ABORTIFHUNG, SendTimeoutMs, out IntPtr result);
            return sent != IntPtr.Zero && result == 1;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>hwnd가 DeskInfo.exe 프로세스의 창인지.</summary>
    private static bool IsDeskInfoWindow(IntPtr hwnd)
    {
        if (!IsWindow(hwnd)) return false;
        GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0) return false;
        try
        {
            using Process p = Process.GetProcessById((int)pid);
            return p.ProcessName.Equals("DeskInfo", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hwnd, int msg, IntPtr wParam, ref COPYDATASTRUCT lParam,
        uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
