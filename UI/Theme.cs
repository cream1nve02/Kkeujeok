using System.Drawing.Drawing2D;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>색상, 글꼴, 아이콘 글리프를 한곳에 모은다.</summary>
internal static class Theme
{
    public static readonly Color Background = Color.FromArgb(0x1C, 0x1D, 0x21);
    public static readonly Color Surface    = Color.FromArgb(0x25, 0x27, 0x2C);
    public static readonly Color Input      = Color.FromArgb(0x30, 0x32, 0x38);
    public static readonly Color Hover      = Color.FromArgb(0x2E, 0x31, 0x37);
    public static readonly Color Selected   = Color.FromArgb(0x34, 0x3A, 0x48);
    public static readonly Color Separator  = Color.FromArgb(0x31, 0x33, 0x39);
    public static readonly Color CheckBorder = Color.FromArgb(0x7A, 0x7E, 0x88);
    public static readonly Color Text       = Color.FromArgb(0xE8, 0xE9, 0xEC);
    public static readonly Color TextDim    = Color.FromArgb(0x8E, 0x92, 0x9B);
    public static readonly Color Accent     = Color.FromArgb(0x5B, 0x8C, 0xFF);
    public static readonly Color AccentDim  = Color.FromArgb(0x3F, 0x5F, 0xA8); // 완료 체크박스 (기록은 덜 튀게)
    public static readonly Color Warn       = Color.FromArgb(0xE0, 0xA0, 0x58); // 오늘·내일 마감, 오래 묵은 할 일
    public static readonly Color Danger     = Color.FromArgb(0xEB, 0x6A, 0x6A); // 마감 지남

    private const string UiFont = "Malgun Gothic";

    public static readonly Font Body  = new(UiFont, 10f);
    public static readonly Font Small = new(UiFont, 9f);
    public static readonly Font Tab   = new(UiFont, 9.5f, FontStyle.Bold);
    public static readonly Font Clock = new("Segoe UI Semilight", 24f);
    public static readonly Font Icon  = new("Segoe MDL2 Assets", 10f);

    // ── 본문 글씨 (할 일·메모·회의록). 사용자가 Ctrl+ +/- 로 키우고 줄인다 ──
    // 헤더·탭·입력칸처럼 높이가 고정된 곳은 위의 고정 글꼴을 그대로 쓴다.

    public static readonly double[] TextScaleSteps = { 0.85, 1.0, 1.15, 1.3, 1.5, 1.75, 2.0 };

    public static double TextScale { get; private set; } = 1.0;
    public static Font Content        { get; private set; } = new(UiFont, 10f);
    public static Font ContentSmall   { get; private set; } = new(UiFont, 9f);
    public static Font ContentHeading { get; private set; } = new(UiFont, 9f, FontStyle.Bold);
    public static Font ContentIcon    { get; private set; } = new("Segoe MDL2 Assets", 7f);

    /// <summary>본문 글씨 배율이 바뀌면 알린다 (화면들은 글꼴을 다시 받고 줄 높이를 다시 잰다).</summary>
    public static event Action TextScaleChanged;

    /// <summary>기준값(96 DPI 픽셀)을 본문 글씨 배율만큼 키운다.</summary>
    public static int Scaled(int logical) => (int)Math.Round(logical * TextScale);

    public static void SetTextScale(double scale)
    {
        scale = Math.Clamp(scale, TextScaleSteps[0], TextScaleSteps[^1]);
        if (Math.Abs(scale - TextScale) < 0.001) return;
        TextScale = scale;
        // 예전 글꼴은 아직 컨트롤이 들고 있을 수 있어 바로 Dispose 하지 않는다 (GC 가 정리)
        float s = (float)scale;
        Content        = new Font(UiFont, 10f * s);
        ContentSmall   = new Font(UiFont, 9f * s);
        ContentHeading = new Font(UiFont, 9f * s, FontStyle.Bold);
        ContentIcon    = new Font("Segoe MDL2 Assets", 7f * s);
        TextScaleChanged?.Invoke();
    }

    /// <summary>단계 하나 크게(+1) / 작게(-1).</summary>
    public static void StepTextScale(int direction)
    {
        int current = Array.FindIndex(TextScaleSteps, v => v >= TextScale - 0.001);
        if (current < 0) current = TextScaleSteps.Length - 1;
        int next = Math.Clamp(current + direction, 0, TextScaleSteps.Length - 1);
        SetTextScale(TextScaleSteps[next]);
    }

    public static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void UseDarkScrollBars(Control control)
    {
        if (control.IsHandleCreated) NativeMethods.ApplyDarkScrollBars(control.Handle);
        control.HandleCreated += (_, _) => NativeMethods.ApplyDarkScrollBars(control.Handle);
    }
}

/// <summary>Segoe MDL2 Assets 아이콘 코드.</summary>
internal static class Glyph
{
    public const string Pin = "";
    public const string Pinned = "";
    public const string DockRight = "";
    public const string Fill = ""; // FullScreen
    public const string Brightness = "";
    public const string FontSize = ""; // FontSize
    public const string Search = "";
}

/// <summary>어두운 우클릭 메뉴.</summary>
internal sealed class DarkMenuColors : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.Input;
    public override Color MenuBorder => Theme.Separator;
    public override Color MenuItemBorder => Theme.Selected;
    public override Color MenuItemSelected => Theme.Selected;
    public override Color MenuItemSelectedGradientBegin => Theme.Selected;
    public override Color MenuItemSelectedGradientEnd => Theme.Selected;
    public override Color ImageMarginGradientBegin => Theme.Input;
    public override Color ImageMarginGradientMiddle => Theme.Input;
    public override Color ImageMarginGradientEnd => Theme.Input;
    public override Color SeparatorDark => Theme.Separator;
    public override Color SeparatorLight => Theme.Input;
}
