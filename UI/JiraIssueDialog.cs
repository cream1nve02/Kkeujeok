using Kkeujeok.Ai;
using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>
/// 만든 Jira 이슈를 이 창에서 보고 고친다: 요약 · 상태 · 설명 표의 칸(증상/환경/진행/원인/해결) · 댓글.
/// [저장]은 바뀐 것만 Jira 에 보낸다 (설명은 고친 칸만, 칸 안 이미지는 그대로).
/// </summary>
internal sealed class JiraIssueDialog : Form
{
    private const string CaptionTag = "caption";
    private const string ImageLine = "[이미지]";

    private readonly JiraSettings _jira;
    private readonly JiraClient.IssueView _issue;
    private readonly TextBox _summary;
    private readonly ComboBox _status;
    private readonly TextBox _comment;
    private readonly Label _note;
    private readonly Button _save;
    private readonly Panel _body;
    private readonly List<(string Label, string Original, TextBox Box)> _rows = new();
    private List<JiraClient.Transition> _transitions = new();

    /// <summary>저장 후 일정 표 상태줄에 띄울 한 줄 (아무것도 안 바꿨으면 "").</summary>
    public string Result { get; private set; } = "";

    public JiraIssueDialog(JiraSettings jira, JiraClient.IssueView issue)
    {
        _jira = jira;
        _issue = issue;
        AutoScaleMode = AutoScaleMode.None; // 칸 높이·창 크기는 OnLoad 에서 실제 글씨로
        Text = $"Jira {issue.Key}";
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;

        var rows = new List<Control>();

        // 상태 · 담당 · 우선순위 · 수정 시각
        var meta = new List<string> { issue.Assignee.Length > 0 ? "담당 " + issue.Assignee : "담당 없음" };
        if (issue.Priority.Length > 0) meta.Add("우선순위 " + issue.Priority);
        if (issue.Updated != DateTime.MinValue) meta.Add(issue.Updated.ToString("MM'/'dd HH:mm") + " 수정");
        rows.Add(Caption($"{issue.Key}  ·  " + string.Join("  ·  ", meta)));

        rows.Add(Caption("요약"));
        _summary = Box(issue.Summary, multiline: false);
        rows.Add(Frame(_summary, 1));

        rows.Add(Caption("상태"));
        _status = new ComboBox
        {
            Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
        };
        _status.Items.Add($"{issue.Status} (지금)");
        _status.SelectedIndex = 0;
        _status.Enabled = false; // 갈 수 있는 상태를 불러온 뒤에
        rows.Add(Frame(_status, 0));

        // 설명 표: 칸마다 한 줄 = 글머리표 하나, 앞에 공백 = 아래 단계
        foreach (var (label, lines) in issue.Sections)
        {
            int images = lines.Count(l => l.Trim() == ImageLine);
            string text = string.Join("\r\n", lines.Where(l => l.Trim() != ImageLine).Select(EditLine));
            rows.Add(Caption((label.Length > 0 ? label : "설명 (표 밖)") + (images > 0 ? $"  ·  이미지 {images}개 (그대로 둠)" : "")));
            var box = Box(text, multiline: true);
            box.ReadOnly = label.Length == 0; // 표 밖 글은 보기만 (어느 칸인지 알 수 없어서)
            rows.Add(Frame(box, Math.Clamp(box.Lines.Length + 1, 2, 10)));
            if (label.Length > 0) _rows.Add((label, Normalize(text), box));
        }

        // 댓글: 최근 것 보기 + 새 댓글
        rows.Add(Caption(issue.CommentTotal == 0 ? "댓글 없음"
            : issue.CommentTotal > issue.Comments.Count ? $"댓글 {issue.CommentTotal}개 · 최근 {issue.Comments.Count}개" : $"댓글 {issue.CommentTotal}개"));
        if (issue.Comments.Count > 0)
        {
            var old = Box(string.Join("\r\n\r\n", issue.Comments.Select(c => $"{c.Author} · {c.Created:MM'/'dd HH:mm}\r\n{c.Text.Replace("\n", "\r\n")}")), multiline: true);
            old.ReadOnly = true;
            old.ForeColor = Theme.TextDim;
            rows.Add(Frame(old, Math.Clamp(old.Lines.Length, 2, 8)));
        }
        rows.Add(Caption("새 댓글 (저장할 때 달림)"));
        _comment = Box("", multiline: true);
        rows.Add(Frame(_comment, 3));
        rows.Add(new Panel { Dock = DockStyle.Top, Height = 8 });

        _body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface, Padding = new Padding(16, 4, 16, 4) };
        UiFactory.AddDocked(_body, rows.ToArray());
        Theme.UseDarkScrollBars(_body);

        _save = Button("저장", Theme.Accent);
        _save.Click += async (_, _) => await SaveAsync();
        var web = Button("Jira 에서 열기", Theme.Text);
        web.Click += (_, _) => OpenUrl(JiraClient.IssueUrl(_jira, _issue.Key));
        var close = Button("닫기", Theme.TextDim);
        close.DialogResult = DialogResult.Cancel;
        CancelButton = close;
        _note = new Label { AutoSize = true, ForeColor = Theme.TextDim, Font = Theme.Small, Margin = new Padding(8, 10, 8, 0) };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            BackColor = Theme.Background, Padding = new Padding(8, 6, 8, 6),
        };
        buttons.Controls.AddRange(new Control[] { close, _save, web, _note });
        UiFactory.AddDocked(this, buttons, _body);
    }

    /// <summary>"  • 내용" → "  내용" (글머리표 기호만 뺀다, 단계 들여쓰기는 남김).</summary>
    private static string EditLine(string line)
    {
        int indent = line.Length - line.TrimStart().Length;
        string text = line.TrimStart();
        if (text.StartsWith("• ")) text = text[2..];
        return new string(' ', indent) + text;
    }

    private static string Normalize(string text) => string.Join("\n", Lines(text));

    private static List<string> Lines(string text) =>
        text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).ToList();

    // ───────────────────────── 저장 ─────────────────────────

    private async Task SaveAsync()
    {
        string summary = _summary.Text.Trim();
        if (summary.Length == 0) { MessageBox.Show(this, "요약을 비울 수 없어요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        bool summaryChanged = summary != _issue.Summary.Trim();
        var rows = _rows.Where(r => Normalize(r.Box.Text) != r.Original).ToDictionary(r => r.Label, r => Lines(r.Box.Text));
        var transition = _status.SelectedIndex > 0 ? _transitions[_status.SelectedIndex - 1] : null;
        string comment = _comment.Text.Trim();
        if (!summaryChanged && rows.Count == 0 && transition == null && comment.Length == 0) { Close(); return; }

        _save.Enabled = false;
        _note.Text = "저장 중…";
        var done = new List<string>();
        try
        {
            if (summaryChanged || rows.Count > 0)
            {
                var missing = await JiraClient.UpdateIssueAsync(_jira, _issue.Key, summaryChanged ? summary : null, rows);
                if (summaryChanged) done.Add("요약");
                done.AddRange(rows.Keys.Except(missing));
                if (missing.Count > 0)
                    MessageBox.Show(this, $"설명 표에서 '{string.Join("', '", missing)}' 칸을 찾지 못해 그 칸은 저장하지 않았어요.", Text,
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            if (comment.Length > 0) { await JiraClient.AddCommentAsync(_jira, _issue.Key, comment); done.Add("댓글"); _comment.Clear(); }
            if (transition != null) { await JiraClient.TransitionAsync(_jira, _issue.Key, transition.Id); done.Add("상태 → " + transition.To); }
        }
        catch (Exception ex)
        {
            // 저장된 것까지만 알리고 창은 그대로 둔다 (쓴 내용이 날아가지 않게)
            _note.Text = done.Count > 0 ? "일부만 저장됨: " + string.Join(", ", done) : "";
            _save.Enabled = true;
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        Result = $"Jira {_issue.Key} 저장: " + string.Join(", ", done);
        DialogResult = DialogResult.OK;
    }

    private async Task LoadTransitionsAsync()
    {
        try
        {
            _transitions = await JiraClient.TransitionsAsync(_jira, _issue.Key);
            foreach (var t in _transitions) _status.Items.Add(t.Name == t.To || t.To.Length == 0 ? $"→ {t.Name}" : $"→ {t.To} ({t.Name})");
            _status.Enabled = _transitions.Count > 0;
        }
        catch
        {
            _status.Items[0] = $"{_issue.Status} (바꿀 수 있는 상태를 못 불러옴)";
        }
    }

    // ───────────────────────── 모양 ─────────────────────────

    private static TextBox Box(string text, bool multiline) => new()
    {
        Text = text, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Multiline = multiline,
        AcceptsReturn = multiline, WordWrap = true,
        BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
    };

    private static Label Caption(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, Height = 28, ForeColor = Theme.TextDim, Font = Theme.Small, Tag = CaptionTag,
        TextAlign = ContentAlignment.BottomLeft, AutoEllipsis = true,
    };

    /// <param name="lines">글씨 줄 수 (0 = 칸이 스스로 정한 높이: 드롭다운)</param>
    private static Panel Frame(Control inner, int lines)
    {
        var frame = new Panel { Dock = DockStyle.Top, Height = 40, BackColor = Theme.Input, Tag = lines };
        frame.Controls.Add(inner);
        // 칸보다 내용이 길 때만 스크롤 막대
        if (inner is TextBox tb && tb.Multiline && tb.Lines.Length >= lines) { tb.ScrollBars = ScrollBars.Vertical; Theme.UseDarkScrollBars(tb); }
        return frame;
    }

    /// <summary>칸 높이를 지금 화면 배율에서 실제 그려지는 글씨 높이로 맞춘다.</summary>
    private void ApplyHeights()
    {
        int Px(int logical) => LogicalToDeviceUnits(logical);
        int LineHeight(Font f) => TextRenderer.MeasureText("가Ag", f).Height;
        _body.SuspendLayout();
        foreach (Control c in _body.Controls)
        {
            if (Equals(c.Tag, CaptionTag)) { c.Height = LineHeight(c.Font) + Px(10); continue; }
            if (c is not Panel frame || frame.Tag is not int lines || frame.Controls.Count != 1) continue;
            var inner = frame.Controls[0];
            frame.Padding = new Padding(Px(6), Px(5), Px(6), Px(4));
            frame.Height = lines > 0
                ? lines * LineHeight(inner.Font) + frame.Padding.Vertical + Px(4)
                : Math.Max(inner.PreferredSize.Height, LineHeight(inner.Font) + Px(6)) + frame.Padding.Vertical + Px(2);
        }
        _body.ResumeLayout();
    }

    private static Button Button(string text, Color color)
    {
        var b = UiFactory.TextButton(text, null);
        b.Dock = DockStyle.None;
        b.ForeColor = color;
        b.BackColor = Theme.Background;
        b.Font = Theme.Body;
        b.Padding = new Padding(10, 2, 10, 2);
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
        ApplyHeights();
        var area = (Owner != null ? Screen.FromControl(Owner) : Screen.FromPoint(Cursor.Position)).WorkingArea;
        int w = Math.Min(LogicalToDeviceUnits(760), area.Width - 40), h = Math.Min(LogicalToDeviceUnits(980), area.Height - 40);
        MinimumSize = new Size(Math.Min(LogicalToDeviceUnits(420), w), Math.Min(LogicalToDeviceUnits(320), h));
        Bounds = new Rectangle(area.Left + (area.Width - w) / 2, area.Top + (area.Height - h) / 2, w, h);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyHeights();
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _body.AutoScrollPosition = Point.Empty;
        _summary.SelectionStart = _summary.TextLength;
        await LoadTransitionsAsync();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }
}
