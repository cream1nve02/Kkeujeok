using System.Drawing.Imaging;
using System.Text;
using System.Text.RegularExpressions;
using Kkeujeok.Ai;

namespace Kkeujeok.UI;

/// <summary>
/// Jira 설명 표의 한 칸을 Jira 처럼 고치는 칸: 글머리표(Enter = 다음 글머리표, Tab / Shift+Tab = 단계),
/// 이미지는 실제 그림으로 보이고 끌거나 잘라 붙여서 옮길 수 있다.
/// 줄 주고받기 형식: "• 내용"(앞 공백 2칸 = 한 단계), "[이미지 n]", 그 밖은 그냥 문단.
/// </summary>
internal sealed class JiraTextEditor : RichTextBox
{
    // 그림마다 표시 폭(twip)을 서로 다르게 해서, 옮긴 뒤에도 어느 이미지인지 알아본다
    private readonly Dictionary<int, int> _imageByGoal = new();
    private readonly Dictionary<int, int> _goalByImage = new();
    private static readonly Regex GoalRx = new(@"\\picwgoal(\d+)");

    public JiraTextEditor()
    {
        BorderStyle = BorderStyle.None;
        BackColor = Theme.Input;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AcceptsTab = true;
        DetectUrls = false;
        EnableAutoDragDrop = true; // 그림을 끌어서 옮기기
        ScrollBars = RichTextBoxScrollBars.Vertical;
        HideSelection = true;
    }

    /// <summary>밖에서 복사한 그림(캡처)을 붙여 넣었을 때. 칸 안에 넣지 않고 받는 쪽(첨부)으로 넘긴다.</summary>
    public event Action<Image> ImagePasted;

    private int Step => LogicalToDeviceUnits(20);

    /// <summary>줄들로 내용을 채운다 ("[이미지 n]" 은 그림이 오기 전까지 글자로 둔다).</summary>
    public void SetLines(IEnumerable<string> lines)
    {
        Clear();
        _imageByGoal.Clear();
        _goalByImage.Clear();
        BulletIndent = LogicalToDeviceUnits(12);
        bool first = true;
        foreach (var raw in lines)
        {
            if (!first) AppendText("\n");
            first = false;
            string text = raw.Trim();
            int indent = JiraClient.ImageNumber(text) > 0 ? 0 : raw.Length - raw.TrimStart().Length; // 그림은 들여쓰지 않음
            bool bullet = text.StartsWith("• ");
            if (bullet) text = text[2..];
            int start = TextLength;
            AppendText(text);
            Select(start, 0);
            SelectionBullet = bullet;
            SelectionIndent = (indent / 2) * Step;
        }
        if (first) { Select(0, 0); SelectionBullet = true; } // 빈 칸: 글머리표로 시작
        Select(0, 0);
    }

    /// <summary>"[이미지 n]" 글자 자리에 실제 그림을 넣는다 (폭 maxWidth 픽셀 이하로 줄임).</summary>
    public bool PlaceImage(int number, Image image, int maxWidth)
    {
        string mark = JiraClient.ImageLine(number);
        int at = Find(mark, RichTextBoxFinds.MatchCase | RichTextBoxFinds.NoHighlight);
        if (at < 0) return false;

        int w = Math.Min(image.Width, maxWidth);
        int h = (int)Math.Round(image.Height * (double)w / image.Width);
        using var scaled = new Bitmap(image, new Size(w, h));
        using var png = new MemoryStream();
        scaled.Save(png, ImageFormat.Png);

        // 표시 크기(twip): 이미지마다 다른 값이 되게 1씩 비켜 둔다
        int goal = (int)Math.Round(w * 1440.0 / DeviceDpi);
        while (_imageByGoal.ContainsKey(goal)) goal++;
        int goalH = (int)Math.Round(h * 1440.0 / DeviceDpi);
        _imageByGoal[goal] = number;
        _goalByImage[number] = goal;

        var rtf = new StringBuilder(@"{\rtf1\ansi{\pict\pngblip");
        rtf.Append($@"\picw{w}\pich{h}\picwgoal{goal}\pichgoal{goalH} ");
        foreach (byte b in png.ToArray()) rtf.Append(b.ToString("x2"));
        rtf.Append("}}");

        Select(at, mark.Length);
        SelectionBullet = false;
        SelectionIndent = 0;
        SelectedRtf = rtf.ToString();
        Select(0, 0);
        return true;
    }

    /// <summary>지금 내용을 줄들로 (SetLines 와 같은 형식, 그림은 "[이미지 n]").</summary>
    public List<string> GetLines()
    {
        var result = new List<string>();
        int keepStart = SelectionStart, keepLength = SelectionLength;
        string all = Text;
        int pos = 0;
        foreach (var para in all.Split('\n'))
        {
            int len = para.Length;
            if (len > 0)
            {
                Select(pos, len);
                bool hasObject = (SelectionType & RichTextBoxSelectionTypes.Object) != 0;
                string text = para.Replace("\uFFFC", "").Trim();
                if (text.Length > 0)
                {
                    Select(pos, 0);
                    int level = SelectionIndent <= 0 ? 0 : (int)Math.Round(SelectionIndent / (double)Step);
                    result.Add(new string(' ', level * 2) + (SelectionBullet ? "• " : "") + text);
                }
                if (hasObject)
                {
                    Select(pos, len);
                    foreach (Match m in GoalRx.Matches(SelectedRtf ?? ""))
                        if (int.TryParse(m.Groups[1].Value, out int goal) && _imageByGoal.TryGetValue(goal, out int n))
                            result.Add(JiraClient.ImageLine(n));
                }
            }
            pos += len + 1;
        }
        Select(keepStart, keepLength);
        return result;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Tab / Shift+Tab: 글머리표 단계
        if (e.KeyCode == Keys.Tab && !e.Control && !e.Alt)
        {
            int level = Math.Max(0, (int)Math.Round(SelectionIndent / (double)Step) + (e.Shift ? -1 : 1));
            SelectionBullet = true;
            SelectionIndent = level * Step;
            e.SuppressKeyPress = e.Handled = true;
            return;
        }
        // 붙여넣기: 이 칸들끼리 옮기는 그림(RTF)은 그대로, 밖의 그림은 첨부로 넘기고, 그 밖은 글자만
        if ((e.Control && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert))
        {
            e.SuppressKeyPress = e.Handled = true;
            if (Clipboard.ContainsText(TextDataFormat.Rtf) && Clipboard.GetText(TextDataFormat.Rtf).Contains(@"\picwgoal"))
                SelectedRtf = Clipboard.GetText(TextDataFormat.Rtf);
            else if (Clipboard.ContainsImage() && Clipboard.GetImage() is Image pasted)
                ImagePasted?.Invoke(pasted);
            else if (Clipboard.ContainsText())
                SelectedText = Clipboard.GetText().Replace("\r\n", "\n");
            return;
        }
        base.OnKeyDown(e);
    }

    /// <summary>다른 칸에서 옮겨 온 그림도 알아보게, 번호표를 서로 나눠 쓴다.</summary>
    public void ShareImages(IEnumerable<JiraTextEditor> editors)
    {
        foreach (var other in editors)
            foreach (var (goal, n) in other._imageByGoal)
                _imageByGoal.TryAdd(goal, n);
    }
}
