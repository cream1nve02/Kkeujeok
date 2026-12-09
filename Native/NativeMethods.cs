using System.Runtime.InteropServices;

namespace Kkeujeok.Native;

internal static class NativeMethods
{
    public const int WM_HOTKEY = 0x0312;
    public const int WM_PAINT = 0x000F;
    public const int WM_ACTIVATE = 0x0006;
    public const int WM_WINDOWPOSCHANGING = 0x0046;
    public const int WM_WINDOWPOSCHANGED = 0x0047;
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOMOVE = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_NOREPEAT = 0x4000;

    private const int SW_RESTORE = 9;
    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string lpClassName, string lpWindowName);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out RECT value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string appName, string idList);

    public static void BringWindowToFront(string title)
    {
        IntPtr hwnd = FindWindow(null, title);
        if (hwnd == IntPtr.Zero) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
    }

    /// <summary>Windows 11 다크 제목 표시줄 + 제목줄 색 지정 (지원 안 되는 OS면 조용히 무시).</summary>
    public static void ApplyDarkTitleBar(IntPtr hwnd, Color caption)
    {
        int on = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        int colorRef = caption.R | (caption.G << 8) | (caption.B << 16);
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref colorRef, sizeof(int));
    }

    /// <summary>스크롤바를 어두운 테마로.</summary>
    public static void ApplyDarkScrollBars(IntPtr hwnd) => SetWindowTheme(hwnd, "DarkMode_Explorer", null);

    /// <summary>컨트롤의 비주얼 스타일을 꺼서 BackColor 등 사용자 색을 쓰게 한다 (MonthCalendar 용).</summary>
    public static void DisableVisualStyles(IntPtr hwnd) => SetWindowTheme(hwnd, "", "");

    /// <summary>
    /// Windows 10/11 창은 바깥에 보이지 않는 크기조절 테두리가 있다.
    /// 실제 보이는 프레임과 Bounds 의 차이(좌/상/우/하)를 구한다.
    /// </summary>
    public static bool TryGetInvisibleBorder(IntPtr hwnd, Rectangle bounds, out Padding border)
    {
        border = Padding.Empty;
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out RECT frame, Marshal.SizeOf<RECT>()) != 0)
            return false;
        if (frame.Right <= frame.Left) return false;

        border = new Padding(
            frame.Left - bounds.Left,
            frame.Top - bounds.Top,
            bounds.Right - frame.Right,
            bounds.Bottom - frame.Bottom);

        // 값이 비정상이면 (DPI 가상화 등) 보정하지 않는다
        bool sane = border.Left is >= 0 and < 30 && border.Right is >= 0 and < 30
                 && border.Top is >= 0 and < 30 && border.Bottom is >= 0 and < 30;
        return sane;
    }
}
