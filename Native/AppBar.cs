using System.Runtime.InteropServices;

namespace Kkeujeok.Native;

/// <summary>
/// 작업 표시줄처럼 화면 한쪽 영역을 예약한다 (SHAppBarMessage).
/// 예약된 동안 다른 창은 최대화해도 이 영역을 덮지 않는다.
/// </summary>
internal sealed class AppBar
{
    public const int ABN_POSCHANGED = 1;
    public const int ABN_FULLSCREENAPP = 2;

    private const uint ABM_NEW = 0;
    private const uint ABM_REMOVE = 1;
    private const uint ABM_QUERYPOS = 2;
    private const uint ABM_SETPOS = 3;
    private const uint ABM_ACTIVATE = 6;
    private const uint ABM_WINDOWPOSCHANGED = 9;
    private const uint ABE_LEFT = 0;
    private const uint ABE_RIGHT = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public NativeMethods.RECT rc;
        public IntPtr lParam;
    }

    [DllImport("shell32.dll")]
    private static extern UIntPtr SHAppBarMessage(uint dwMessage, ref APPBARDATA pData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);
    private const uint MONITOR_DEFAULTTONEAREST = 2;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public NativeMethods.RECT rcMonitor;
        public NativeMethods.RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr dpiContext);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeMethods.RECT rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out NativeMethods.RECT value, int size);

    private readonly IntPtr _hwnd;

    public AppBar(IntPtr hwnd)
    {
        _hwnd = hwnd;
        CallbackMessage = (int)RegisterWindowMessage("Kkeujeok.AppBar");
    }

    /// <summary>셸이 알림(ABN_*)을 보낼 때 쓰는 창 메시지 번호.</summary>
    public int CallbackMessage { get; }

    public bool IsRegistered { get; private set; }

    /// <summary>
    /// 창이 있는 모니터의 가까운 쪽 끝(왼쪽 절반이면 왼쪽, 아니면 오른쪽)에 지금 창 폭만큼 예약하고, 창을 그 자리에 옮긴다.
    /// 모니터마다 배율이 달라도 어긋나지 않게 모든 계산을 실제 픽셀(Per-Monitor 좌표)로 한다.
    /// </summary>
    /// <returns>왼쪽 끝에 붙였으면 true.</returns>
    public bool Dock()
    {
        IntPtr previous = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        try
        {
            GetWindowRect(_hwnd, out var win);
            if (DwmGetWindowAttribute(_hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<NativeMethods.RECT>()) != 0)
                frame = win;
            // 보이지 않는 크기조절 테두리 (좌/상/우/하)
            int bl = frame.Left - win.Left, bt = frame.Top - win.Top, br = win.Right - frame.Right, bb = win.Bottom - frame.Bottom;
            int width = frame.Right - frame.Left;

            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            GetMonitorInfo(MonitorFromWindow(_hwnd, MONITOR_DEFAULTTONEAREST), ref info);

            if (!IsRegistered)
            {
                var reg = NewData();
                reg.uCallbackMessage = (uint)CallbackMessage;
                IsRegistered = SHAppBarMessage(ABM_NEW, ref reg) != UIntPtr.Zero;
            }

            // 어떤 이유로 창이 커져 있어도 모니터 절반을 넘게 예약하지 않는다 (예약이 쌓여 화면을 다 먹는 것 방지)
            width = Math.Clamp(width, 200, (info.rcMonitor.Right - info.rcMonitor.Left) / 2);

            int windowCenter = (frame.Left + frame.Right) / 2;
            int monitorCenter = (info.rcMonitor.Left + info.rcMonitor.Right) / 2;
            bool left = windowCenter < monitorCenter;

            // 가로는 모니터 끝까지, 세로는 작업 표시줄을 피한 높이
            var data = NewData();
            data.uEdge = left ? ABE_LEFT : ABE_RIGHT;
            data.rc = new NativeMethods.RECT
            {
                Left = left ? info.rcMonitor.Left : info.rcMonitor.Right - width,
                Top = info.rcWork.Top,
                Right = left ? info.rcMonitor.Left + width : info.rcMonitor.Right,
                Bottom = info.rcWork.Bottom,
            };
            // 다른 앱바(작업 표시줄 등)와 겹치지 않게 셸이 조정한 뒤, 폭을 다시 맞춰 확정한다
            SHAppBarMessage(ABM_QUERYPOS, ref data);
            if (left) data.rc.Right = data.rc.Left + width;
            else data.rc.Left = data.rc.Right - width;
            SHAppBarMessage(ABM_SETPOS, ref data);

            var rc = data.rc;
            SetWindowPos(_hwnd, IntPtr.Zero, rc.Left - bl, rc.Top - bt,
                         rc.Right - rc.Left + bl + br, rc.Bottom - rc.Top + bt + bb,
                         SWP_NOZORDER | SWP_NOACTIVATE);
            return left;
        }
        finally
        {
            SetThreadDpiAwarenessContext(previous);
        }
    }

    public void Release()
    {
        if (!IsRegistered) return;
        var data = NewData();
        SHAppBarMessage(ABM_REMOVE, ref data);
        IsRegistered = false;
    }

    /// <summary>셸 권장사항: 창이 활성화되거나 움직이면 알려준다.</summary>
    public void NotifyActivated()
    {
        if (!IsRegistered) return;
        var data = NewData();
        SHAppBarMessage(ABM_ACTIVATE, ref data);
    }

    public void NotifyWindowPosChanged()
    {
        if (!IsRegistered) return;
        var data = NewData();
        SHAppBarMessage(ABM_WINDOWPOSCHANGED, ref data);
    }


    private APPBARDATA NewData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<APPBARDATA>(),
        hWnd = _hwnd,
    };
}
