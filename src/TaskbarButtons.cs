using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MyPlayer;

/// <summary>
/// 작업 표시줄의 창 미리 보기 아래에 나오는 이전 / 재생·일시정지 / 다음 버튼(ITaskbarList3 축소판 도구 모음).
/// 창 프로시저에서 받은 메시지를 <see cref="HandleMessage"/>로 넘겨 주어야 한다.
/// 작업 표시줄을 쓸 수 없는 환경이면 조용히 아무 일도 하지 않는다.
/// </summary>
internal sealed class TaskbarButtons : IDisposable
{
    public enum Command { Previous = 1, PlayPause = 2, Next = 3 }

    /// <summary>버튼 상태: 재생 중이면 가운데 버튼이 일시정지 모양이 된다.</summary>
    public readonly record struct State(bool CanPrevious, bool CanPlayPause, bool CanNext, bool Playing);

    private const int WM_COMMAND = 0x0111, WM_SETTINGCHANGE = 0x001A;
    private const int THBN_CLICKED = 0x1800;

    private static readonly int TaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");

    private readonly Form _form;
    private ITaskbarList3? _taskbar;
    private bool _added;
    private State _state;
    private bool _lightIcons;
    private IntPtr _prevIcon, _playIcon, _pauseIcon, _nextIcon;

    /// <summary>버튼을 눌렀을 때.</summary>
    public event Action<Command>? Clicked;

    public TaskbarButtons(Form form) => _form = form;

    /// <summary>버튼 상태를 바꾼다(같으면 아무것도 하지 않음).</summary>
    public void Update(State state)
    {
        if (state == _state) return;
        _state = state;
        if (_added) Send(add: false);
    }

    /// <summary>창 메시지를 처리한다. true면 처리가 끝난 메시지다.</summary>
    public bool HandleMessage(ref Message m)
    {
        if (m.Msg == TaskbarButtonCreated && TaskbarButtonCreated != 0)
        {
            // 작업 표시줄 단추가 생긴 뒤에만 버튼을 넣을 수 있다. 탐색기가 다시 시작하면 또 온다.
            _added = false;
            CreateIcons();
            Send(add: true);
        }
        else if (m.Msg == WM_COMMAND && ((m.WParam.ToInt64() >> 16) & 0xFFFF) == THBN_CLICKED)
        {
            var command = (Command)(int)(m.WParam.ToInt64() & 0xFFFF);
            // 대화 상자가 떠 있는 동안(창이 비활성화됨)에는 무시한다.
            if (Enum.IsDefined(command) && IsWindowEnabled(_form.Handle)) Clicked?.Invoke(command);
            return true;
        }
        else if (m.Msg == WM_SETTINGCHANGE && _added && UseLightIcons() != _lightIcons)
        {
            RefreshIcons(); // Windows 모드(밝게/어둡게)가 바뀜
        }
        return false;
    }

    /// <summary>DPI나 테마가 바뀌었을 때 아이콘을 다시 그린다.</summary>
    public void RefreshIcons()
    {
        if (!_added) return;
        CreateIcons();
        Send(add: false);
    }

    private void Send(bool add)
    {
        try
        {
            if (_taskbar == null)
            {
                var list = (ITaskbarList3)new TaskbarListClass();
                if (list.HrInit() < 0) return;
                _taskbar = list;
            }
            THUMBBUTTON[] buttons =
            {
                Make(Command.Previous, _prevIcon, "이전", _state.CanPrevious),
                Make(Command.PlayPause, _state.Playing ? _pauseIcon : _playIcon, _state.Playing ? "일시정지" : "재생", _state.CanPlayPause),
                Make(Command.Next, _nextIcon, "다음", _state.CanNext),
            };
            int hr = add
                ? _taskbar.ThumbBarAddButtons(_form.Handle, buttons.Length, buttons)
                : _taskbar.ThumbBarUpdateButtons(_form.Handle, buttons.Length, buttons);
            if (add) _added = hr >= 0;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException)
        {
            // 작업 표시줄이 없거나 응답하지 않음: 버튼 없이 계속
        }
    }

    private static THUMBBUTTON Make(Command id, IntPtr icon, string tip, bool enabled)
    {
        const uint THB_ICON = 0x2, THB_TOOLTIP = 0x4, THB_FLAGS = 0x8, THBF_ENABLED = 0, THBF_DISABLED = 0x1;
        return new THUMBBUTTON
        {
            dwMask = THB_ICON | THB_TOOLTIP | THB_FLAGS,
            iId = (uint)id,
            hIcon = icon,
            szTip = tip,
            dwFlags = enabled ? THBF_ENABLED : THBF_DISABLED,
        };
    }

    #region 아이콘

    /// <summary>미리 보기의 배경은 Windows 모드를 따르므로, 어두운 모드면 흰 아이콘을 쓴다.</summary>
    private static bool UseLightIcons()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("SystemUsesLightTheme") is not int light || light == 0;
        }
        catch
        {
            return true;
        }
    }

    private void CreateIcons()
    {
        DestroyIcons();
        _lightIcons = UseLightIcons();
        // 모양은 16×16 좌표로 그리고 실제 크기로 키운다.
        _prevIcon = Draw(g => { g.Rect(3, 3, 2, 10); g.Triangle(13, 3, 13, 13, 5, 8); });
        _playIcon = Draw(g => g.Triangle(4, 2, 4, 14, 14, 8));
        _pauseIcon = Draw(g => { g.Rect(3.5f, 3, 3, 10); g.Rect(9.5f, 3, 3, 10); });
        _nextIcon = Draw(g => { g.Triangle(3, 3, 3, 13, 11, 8); g.Rect(11, 3, 2, 10); });
    }

    private readonly record struct Pen16(Graphics G, Brush B)
    {
        public void Rect(float x, float y, float w, float h) => G.FillRectangle(B, x, y, w, h);
        public void Triangle(float x1, float y1, float x2, float y2, float x3, float y3) =>
            G.FillPolygon(B, new PointF[] { new(x1, y1), new(x2, y2), new(x3, y3) });
    }

    private IntPtr Draw(Action<Pen16> draw)
    {
        int size = _form.LogicalToDeviceUnits(16);
        using var bitmap = new Bitmap(size, size);
        using (Graphics g = Graphics.FromImage(bitmap))
        using (var brush = new SolidBrush(_lightIcons ? Color.White : Color.FromArgb(32, 32, 32)))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.ScaleTransform(size / 16f, size / 16f);
            draw(new Pen16(g, brush));
        }
        return bitmap.GetHicon();
    }

    private void DestroyIcons()
    {
        foreach (IntPtr icon in new[] { _prevIcon, _playIcon, _pauseIcon, _nextIcon })
            if (icon != IntPtr.Zero) DestroyIcon(icon);
        _prevIcon = _playIcon = _pauseIcon = _nextIcon = IntPtr.Zero;
    }

    #endregion

    public void Dispose()
    {
        _added = false;
        DestroyIcons();
        if (_taskbar != null) { Marshal.ReleaseComObject(_taskbar); _taskbar = null; }
    }

    #region Win32

    [StructLayout(LayoutKind.Sequential, Pack = 8, CharSet = CharSet.Unicode)]
    private struct THUMBBUTTON
    {
        public uint dwMask;
        public uint iId;
        public uint iBitmap;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szTip;
        public uint dwFlags;
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")]
    private class TaskbarListClass { }

    // 쓰지 않는 메서드도 vtable 순서를 맞추기 위해 선언한다.
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarList3
    {
        // ITaskbarList
        [PreserveSig] int HrInit();
        [PreserveSig] int AddTab(IntPtr hwnd);
        [PreserveSig] int DeleteTab(IntPtr hwnd);
        [PreserveSig] int ActivateTab(IntPtr hwnd);
        [PreserveSig] int SetActiveAlt(IntPtr hwnd);
        // ITaskbarList2
        [PreserveSig] int MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        // ITaskbarList3
        [PreserveSig] int SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        [PreserveSig] int SetProgressState(IntPtr hwnd, int flags);
        [PreserveSig] int RegisterTab(IntPtr hwndTab, IntPtr hwndMdi);
        [PreserveSig] int UnregisterTab(IntPtr hwndTab);
        [PreserveSig] int SetTabOrder(IntPtr hwndTab, IntPtr hwndInsertBefore);
        [PreserveSig] int SetTabActive(IntPtr hwndTab, IntPtr hwndMdi, uint reserved);
        [PreserveSig] int ThumbBarAddButtons(IntPtr hwnd, int count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] THUMBBUTTON[] buttons);
        [PreserveSig] int ThumbBarUpdateButtons(IntPtr hwnd, int count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] THUMBBUTTON[] buttons);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool IsWindowEnabled(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    #endregion
}
