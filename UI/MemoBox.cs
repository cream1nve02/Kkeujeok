using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Kkeujeok.UI;

/// <summary>
/// 메모장. 저장은 그냥 텍스트지만, 줄 모양을 보고 꾸며서 보여준다.
///   ◆ 12월 8일 화요일      그날 처음 쓸 때 자동으로 붙는 날짜 머리줄
///   ────────────          구분선: 빈 줄에서 스페이스+Enter, "---"+Enter, 또는 Ctrl+Enter
///   13:05  내용           줄 앞의 시각 (Ctrl+D 로 넣기, 구분선 뒤엔 자동)
/// </summary>
internal sealed partial class MemoBox : RichTextBox
{
    private const string HeaderMark = "◆ ";
    private const int DividerLength = 18;
    private static readonly string Divider = new('─', DividerLength);

    [GeneratedRegex(@"^◆ \d{1,2}월 \d{1,2}일 \S+$")]
    private static partial Regex HeaderLine();

    [GeneratedRegex(@"^─{3,}\s*$")]
    private static partial Regex DividerLine();

    /// <summary>줄 앞의 시각: "13:05 " 또는 예전 형식 "[12-08 13:05] ".</summary>
    [GeneratedRegex(@"^(\d{1,2}:\d{2}|\[\d{2}-\d{2} \d{1,2}:\d{2}\])(?=\s|$)")]
    private static partial Regex TimePrefix();

    private static readonly Color DividerColor = Color.FromArgb(0x4A, 0x4E, 0x57);
    private static readonly Font DividerTextFont = new("Malgun Gothic", 5f);

    private bool _styling;
    private int _lastLength;
    private object _textDocument; // 꾸미기가 실행 취소(Ctrl+Z) 기록에 섞이지 않도록 TOM 으로 잠시 멈춘다

    public MemoBox()
    {
        BorderStyle = BorderStyle.None;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Content;
        WordWrap = true;
        AcceptsTab = true;
        DetectUrls = false;
        ScrollBars = RichTextBoxScrollBars.Vertical;
        Theme.UseDarkScrollBars(this);
    }

    public static string TodayHeader(DateTime day) => HeaderMark + day.ToString("M월 d일 dddd", new System.Globalization.CultureInfo("ko-KR"));

    /// <summary>저장된 메모를 불러온다 (실행 취소 기록도 비운다).</summary>
    public void LoadText(string text)
    {
        _styling = true;
        Text = (text ?? "").Replace("\r\n", "\n");
        _styling = false;
        _lastLength = TextLength;
        RestyleAll();
        ClearUndo();
        Select(TextLength, 0);
    }

    /// <summary>본문 글씨 배율이 바뀐 뒤.</summary>
    public void ApplyTextScale()
    {
        Font = Theme.Content;
        RestyleAll();
    }

    // ───────────────────────── 입력 ─────────────────────────

    protected override void OnKeyDown(KeyEventArgs e)
    {
        switch (e.KeyData)
        {
            case Keys.Control | Keys.D:
                Insert(TimeStamp());
                break;
            case Keys.Control | Keys.Enter:
                InsertDivider(replaceCurrentLine: false);
                break;
            case Keys.Enter when ShouldTurnIntoDivider():
                InsertDivider(replaceCurrentLine: true);
                break;
            case Keys.Control | Keys.V:
            case Keys.Shift | Keys.Insert:
                // 서식 없이 글자만 붙여넣기
                if (Clipboard.ContainsText()) { EnsureTodayHeader(); Insert(Clipboard.GetText().Replace("\r\n", "\n")); }
                break;
            // RichTextBox 기본 서식 단축키(굵게·정렬·줄간격 등)는 막는다
            case Keys.Control | Keys.B: case Keys.Control | Keys.I: case Keys.Control | Keys.U:
            case Keys.Control | Keys.L: case Keys.Control | Keys.E: case Keys.Control | Keys.J:
            case Keys.Control | Keys.D5: case Keys.Control | Keys.Shift | Keys.L:
            case Keys.Control | Keys.Shift | Keys.Oemcomma: case Keys.Control | Keys.Shift | Keys.OemPeriod:
                break;
            default:
                base.OnKeyDown(e);
                return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        if (!char.IsControl(e.KeyChar)) EnsureTodayHeader();
        base.OnKeyPress(e);
    }

    /// <summary>
    /// 메모 끝에 이어 쓰는데 오늘 날짜 머리줄이 아직 없으면 먼저 붙인다.
    /// (위쪽 예전 메모를 고칠 때는 붙이지 않는다)
    /// </summary>
    private void EnsureTodayHeader()
    {
        if (SelectionStart + SelectionLength < TextLength) return;
        string header = TodayHeader(DateTime.Today);
        if (Text.Split('\n').Any(line => line == header)) return;

        string text = Text;
        int lineStart = text.LastIndexOf('\n', Math.Max(0, SelectionStart - 1)) + 1;
        if (SelectionStart > 0 && text[SelectionStart - 1] != '\n' && SelectionStart > lineStart)
            return; // 줄 중간에서 이어 쓰는 중이면 그대로 둔다

        string before = text.Length == 0 || text.EndsWith('\n') ? "" : "\n";
        Insert(before + header + "\n" + TimeStamp());
    }

    private bool ShouldTurnIntoDivider()
    {
        if (SelectionLength > 0) return false;
        string line = CurrentLine(out int start);
        if (SelectionStart != start + line.Length) return false; // 줄 끝에서만
        return line == "---" || (line.Length > 0 && line.Trim().Length == 0); // "---" 또는 공백만 (스페이스+Enter)
    }

    private void InsertDivider(bool replaceCurrentLine)
    {
        string line = CurrentLine(out int start);
        if (replaceCurrentLine)
        {
            Select(start, line.Length);
            Insert(Divider + "\n" + TimeStamp());
            return;
        }
        // 줄 중간이면 줄을 바꾸고 구분선
        string prefix = SelectionStart == start && line.Length == 0 ? "" : "\n";
        Insert(prefix + Divider + "\n" + TimeStamp());
    }

    private static string TimeStamp() => DateTime.Now.ToString("HH:mm") + "  ";

    private void Insert(string text) => SelectedText = text;

    private string CurrentLine(out int start)
    {
        string text = Text;
        int caret = Math.Min(SelectionStart, text.Length);
        start = caret == 0 ? 0 : text.LastIndexOf('\n', caret - 1) + 1;
        int end = text.IndexOf('\n', caret);
        if (end < 0) end = text.Length;
        return text[start..end];
    }

    // ───────────────────────── 꾸미기 ─────────────────────────

    protected override void OnTextChanged(EventArgs e)
    {
        if (_styling) return;
        int delta = TextLength - _lastLength;
        _lastLength = TextLength;
        // 한두 글자 입력은 그 근처 줄만, 붙여넣기·삭제처럼 큰 변화는 전체를 다시 꾸민다
        if (Math.Abs(delta) <= 2) RestyleAround(SelectionStart);
        else RestyleAll();
        base.OnTextChanged(e);
    }

    private void RestyleAll() => Restyle(0, TextLength);

    /// <summary>position 이 있는 줄과 그 앞뒤 한 줄씩.</summary>
    private void RestyleAround(int position)
    {
        string text = Text;
        position = Math.Clamp(position, 0, text.Length);
        int lineStart = position == 0 ? 0 : text.LastIndexOf('\n', position - 1) + 1;
        int from = lineStart == 0 ? 0 : text.LastIndexOf('\n', Math.Max(0, lineStart - 2)) + 1;
        int lineEnd = text.IndexOf('\n', position);
        int next = lineEnd < 0 ? -1 : text.IndexOf('\n', lineEnd + 1);
        int to = next < 0 ? text.Length : next;
        Restyle(from, to);
    }

    /// <summary>[from, to) 에 걸친 줄들을 줄 모양에 맞게 꾸민다.</summary>
    private void Restyle(int from, int to)
    {
        if (!IsHandleCreated) return;
        string text = Text;
        from = Math.Clamp(from, 0, text.Length);
        to = Math.Clamp(to, from, text.Length);
        from = from == 0 ? 0 : text.LastIndexOf('\n', from - 1) + 1;

        _styling = true;
        var (selStart, selLength) = (SelectionStart, SelectionLength);
        var scroll = GetScrollPos();
        IntPtr eventMask = SendMessage(Handle, EM_SETEVENTMASK, IntPtr.Zero, IntPtr.Zero);
        SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        SuspendUndo(true);
        try
        {
            using var headerFont = new Font(Theme.Content.FontFamily, Theme.Content.Size * 1.05f, FontStyle.Bold);
            int lineStart = from;
            while (lineStart <= to)
            {
                int lineEnd = text.IndexOf('\n', lineStart);
                if (lineEnd < 0) lineEnd = text.Length;
                StyleLine(text[lineStart..lineEnd], lineStart, lineEnd, headerFont);
                if (lineEnd >= text.Length) break;
                lineStart = lineEnd + 1;
            }
        }
        finally
        {
            Select(selStart, selLength);
            // 이어서 치는 글자는 보통 글씨로
            SelectionFont = Theme.Content;
            SelectionColor = Theme.Text;
            SuspendUndo(false);
            SetScrollPos(scroll);
            SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            SendMessage(Handle, EM_SETEVENTMASK, IntPtr.Zero, eventMask);
            Invalidate();
            _styling = false;
        }
    }

    private void StyleLine(string line, int start, int end, Font headerFont)
    {
        // 줄 끝의 줄바꿈 문자까지 포함해야 문단 서식이 그 줄에 붙는다
        int paraEnd = Math.Min(end + 1, TextLength);
        Select(start, paraEnd - start);

        if (HeaderLine().IsMatch(line))
        {
            SelectionFont = headerFont;
            SelectionColor = Theme.Text;
            SetParagraph(spaceBefore: start == 0 ? 0 : 14, spaceAfter: 4);
            Select(start, Math.Min(1, line.Length));
            SelectionColor = Theme.Accent; // ◆ 만 강조색
            return;
        }
        if (DividerLine().IsMatch(line))
        {
            // 글자는 작게 숨기고, 그 자리에 창 폭만큼 선을 직접 그린다 (WndProc)
            SelectionFont = DividerTextFont;
            SelectionColor = BackColor;
            SetParagraph(spaceBefore: 6, spaceAfter: 6);
            return;
        }

        SelectionFont = Theme.Content;
        SelectionColor = Theme.Text;
        SetParagraph(spaceBefore: 0, spaceAfter: 0);
        var time = TimePrefix().Match(line);
        if (time.Success)
        {
            Select(start, time.Length);
            SelectionColor = Theme.Accent;
            SelectionFont = Theme.ContentSmall;
        }
    }

    // ───────────────────────── Win32 / TOM ─────────────────────────

    private const int WM_USER = 0x0400;
    private const int WM_SETREDRAW = 0x000B;
    private const int EM_SETEVENTMASK = WM_USER + 69;
    private const int EM_SETPARAFORMAT = WM_USER + 71;
    private const int EM_GETOLEINTERFACE = WM_USER + 60;
    private const int EM_GETSCROLLPOS = WM_USER + 221;
    private const int EM_SETSCROLLPOS = WM_USER + 222;
    private const uint PFM_SPACEBEFORE = 0x40;
    private const uint PFM_SPACEAFTER = 0x80;
    private const uint PFM_LINESPACING = 0x100;
    private const int TomSuspend = -9999995;
    private const int TomResume = -9999994;

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ParaFormat2
    {
        public int cbSize;
        public uint dwMask;
        public ushort wNumbering;
        public ushort wEffects;
        public int dxStartIndent;
        public int dxRightIndent;
        public int dxOffset;
        public ushort wAlignment;
        public short cTabCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
        public int[] rgxTabs;
        public int dySpaceBefore;
        public int dySpaceAfter;
        public int dyLineSpacing;
        public short sStyle;
        public byte bLineSpacingRule;
        public byte bOutlineLevel;
        public ushort wShadingWeight;
        public ushort wShadingStyle;
        public ushort wNumberingStart;
        public ushort wNumberingStyle;
        public ushort wNumberingTab;
        public ushort wBorderSpace;
        public ushort wBorderWidth;
        public ushort wBorders;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref ParaFormat2 lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Point lParam);

    /// <summary>선택한 문단의 위/아래 여백(pt)과 줄 간격(1.15줄).</summary>
    private void SetParagraph(int spaceBefore, int spaceAfter)
    {
        var pf = new ParaFormat2
        {
            cbSize = Marshal.SizeOf<ParaFormat2>(),
            dwMask = PFM_SPACEBEFORE | PFM_SPACEAFTER | PFM_LINESPACING,
            rgxTabs = new int[32],
            dySpaceBefore = spaceBefore * 20, // twips
            dySpaceAfter = spaceAfter * 20,
            dyLineSpacing = 23,               // 규칙 5: dyLineSpacing/20 줄
            bLineSpacingRule = 5,
        };
        SendMessage(Handle, EM_SETPARAFORMAT, IntPtr.Zero, ref pf);
    }

    private Point GetScrollPos()
    {
        var p = Point.Empty;
        SendMessage(Handle, EM_GETSCROLLPOS, IntPtr.Zero, ref p);
        return p;
    }

    private void SetScrollPos(Point p) => SendMessage(Handle, EM_SETSCROLLPOS, IntPtr.Zero, ref p);

    private void SuspendUndo(bool suspend)
    {
        try
        {
            if (_textDocument == null)
            {
                IntPtr unknown = IntPtr.Zero;
                SendMessage(Handle, EM_GETOLEINTERFACE, IntPtr.Zero, ref unknown);
                if (unknown == IntPtr.Zero) return;
                _textDocument = Marshal.GetObjectForIUnknown(unknown);
                Marshal.Release(unknown);
            }
            ((dynamic)_textDocument).Undo(suspend ? TomSuspend : TomResume);
        }
        catch
        {
            _textDocument = null; // 못 쓰면 꾸미기도 실행 취소 기록에 들어갈 뿐, 동작은 같다
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref IntPtr lParam);

    private const int WM_PAINT = 0x000F;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WM_PAINT && !_styling) DrawDividers();
    }

    /// <summary>구분선 줄마다 창 폭 가득 얇은 선을 그린다.</summary>
    private void DrawDividers()
    {
        string text = Text;
        if (text.IndexOf('─') < 0) return;
        using var g = CreateGraphics();
        using var pen = new Pen(DividerColor, Math.Max(1, LogicalToDeviceUnits(1)));
        int lineHeight = TextRenderer.MeasureText("─", DividerTextFont).Height;
        int start = 0;
        while (start <= text.Length)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            if (DividerLine().IsMatch(text[start..end]))
            {
                var p = GetPositionFromCharIndex(start);
                if (p.Y > -lineHeight && p.Y < ClientSize.Height)
                {
                    int y = p.Y + lineHeight / 2;
                    g.DrawLine(pen, 0, y, ClientSize.Width - LogicalToDeviceUnits(10), y);
                }
            }
            if (end >= text.Length) break;
            start = end + 1;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RestyleAll();
    }

    protected override void Dispose(bool disposing)
    {
        if (_textDocument != null) { try { Marshal.ReleaseComObject(_textDocument); } catch { } _textDocument = null; }
        base.Dispose(disposing);
    }
}
