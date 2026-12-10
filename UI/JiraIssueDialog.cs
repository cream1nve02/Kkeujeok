using Kkeujeok.Ai;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>
/// 이미 만든 Jira 이슈 보기: 요약 · 상태 · 담당 · 설명 표(증상/환경/진행/원인/해결) · 최근 댓글.
/// 읽기만 하고, [진행 추가] / [Jira 에서 열기] 중 무엇을 눌렀는지 Choice 로 돌려준다.
/// </summary>
internal sealed class JiraIssueDialog : Form
{
    public enum Action { None, AddProgress, OpenWeb }

    public Action Choice { get; private set; } = Action.None;

    public JiraIssueDialog(JiraClient.IssueView issue)
    {
        AutoScaleMode = AutoScaleMode.None; // 크기는 OnLoad 에서 화면 배율로
        Text = $"Jira {issue.Key}";
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;

        var view = new RichTextBox
        {
            Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, DetectUrls = true,
            BackColor = Theme.Surface, ForeColor = Theme.Text, Font = Theme.Body, ScrollBars = RichTextBoxScrollBars.Vertical,
        };
        view.LinkClicked += (_, e) => OpenUrl(e.LinkText);
        Fill(view, issue);
        Theme.UseDarkScrollBars(view);
        var frame = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, Padding = new Padding(18, 12, 10, 8) };
        frame.Controls.Add(view);

        var close = Button("닫기", Theme.TextDim, Action.None);
        close.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            BackColor = Theme.Background, Padding = new Padding(8, 6, 8, 6),
        };
        buttons.Controls.AddRange(new Control[] { close, Button("Jira 에서 열기", Theme.Text, Action.OpenWeb), Button("진행 추가", Theme.Accent, Action.AddProgress) });
        CancelButton = close;
        UiFactory.AddDocked(this, buttons, frame);
    }

    private static void Fill(RichTextBox box, JiraClient.IssueView issue)
    {
        var bold = new Font(Theme.Body, FontStyle.Bold);
        var title = new Font(Theme.Body.FontFamily, Theme.Body.Size * 1.2f, FontStyle.Bold);
        void Put(string text, Font font = null, Color? color = null)
        {
            box.SelectionStart = box.TextLength;
            box.SelectionFont = font ?? Theme.Body;
            box.SelectionColor = color ?? Theme.Text;
            box.AppendText(text);
        }

        Put($"{issue.Key}  ", title, Theme.Accent);
        Put(issue.Summary + "\n", title);

        var statusColor = issue.StatusCategory switch { "done" => Color.FromArgb(0x6C, 0xC0, 0x7A), "indeterminate" => Theme.Accent, _ => Theme.TextDim };
        Put(issue.Status.Length > 0 ? issue.Status : "상태 없음", bold, statusColor);
        var meta = new List<string> { issue.Assignee.Length > 0 ? "담당 " + issue.Assignee : "담당 없음" };
        if (issue.Priority.Length > 0) meta.Add("우선순위 " + issue.Priority);
        if (issue.Updated != DateTime.MinValue) meta.Add(issue.Updated.ToString("MM'/'dd HH:mm") + " 수정");
        Put("  ·  " + string.Join("  ·  ", meta) + "\n", null, Theme.TextDim);

        foreach (var (label, lines) in issue.Sections)
        {
            Put("\n");
            if (label.Length > 0) Put(label + "\n", bold, Theme.Warn);
            if (lines.Count == 0) Put("(비어 있음)\n", null, Theme.TextDim);
            foreach (var line in lines) Put(line + "\n");
        }
        if (issue.Sections.Count == 0) Put("\n(설명 없음)\n", null, Theme.TextDim);

        Put("\n");
        Put(issue.CommentTotal == 0 ? "댓글 없음\n"
            : issue.CommentTotal > issue.Comments.Count ? $"댓글 {issue.CommentTotal}개 · 최근 {issue.Comments.Count}개\n" : $"댓글 {issue.CommentTotal}개\n",
            bold, Theme.Warn);
        foreach (var c in issue.Comments)
        {
            Put($"{c.Author} · {c.Created:MM'/'dd HH:mm}\n", null, Theme.TextDim);
            Put((c.Text.Length > 0 ? c.Text : "(내용 없음)") + "\n\n");
        }
        box.SelectionStart = 0;
    }

    private Button Button(string text, Color color, Action action)
    {
        var b = UiFactory.TextButton(text, null);
        b.Dock = DockStyle.None;
        b.ForeColor = color;
        b.BackColor = Theme.Background;
        b.Font = Theme.Body;
        b.Padding = new Padding(10, 2, 10, 2);
        if (action != Action.None) b.Click += (_, _) => { Choice = action; DialogResult = DialogResult.OK; };
        return b;
    }

    private static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { /* 브라우저가 없으면 그냥 둔다 */ }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // 화면 배율에 맞춘 크기, 작업 영역 안 가운데
        var area = (Owner != null ? Screen.FromControl(Owner) : Screen.FromPoint(Cursor.Position)).WorkingArea;
        int w = Math.Min(LogicalToDeviceUnits(680), area.Width - 40), h = Math.Min(LogicalToDeviceUnits(820), area.Height - 40);
        MinimumSize = new Size(Math.Min(LogicalToDeviceUnits(420), w), Math.Min(LogicalToDeviceUnits(320), h));
        Bounds = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }
}
