using System.Text.Json.Nodes;
using Kkeujeok.Ai;
using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>
/// 만든 Jira 이슈를 이 창에서 보고 고친다: 요약 · 상태 · 설명 표의 칸(증상/환경/진행/원인/해결) · 댓글.
/// [저장]은 바뀐 것만 Jira 에 보낸다 (설명은 고친 칸만, 이미지는 [이미지 n] 줄 자리에).
/// </summary>
internal sealed class JiraIssueDialog : Form
{
    private const string CaptionTag = "caption";

    private readonly JiraSettings _jira;
    private readonly JiraClient.IssueView _issue;
    private readonly TextBox _summary;
    private readonly ComboBox _status;
    private readonly TextBox _comment;
    private readonly Label _note;
    private readonly Button _save;
    private readonly Panel _body;
    private readonly List<(string Label, List<string> Original, JiraTextEditor Editor)> _rows = new();
    private readonly Func<string, Task<byte[]>> _fetch; // 첨부파일 내용 받기 (시험 때 바꿔 끼울 수 있게)
    private List<JiraClient.Transition> _transitions = new();
    private readonly List<(string Name, byte[] Bytes)> _pending = new(); // 저장할 때 올릴 첨부
    private readonly FlowLayoutPanel _files;
    private readonly Label _filesCaption;
    private readonly ToolTip _tips = new();
    private readonly Panel _side;         // 오른쪽 항목 탭 (Jira 의 오른쪽 칸처럼)
    private readonly Panel _fieldsList;   // 항목 지금 값 (담당자 · 카메라 …): 이름 / 값 줄
    private List<JiraClient.Field> _fields = new();
    private Dictionary<string, JsonNode> _values = new();

    /// <summary>저장 후 일정 표 상태줄에 띄울 한 줄 (아무것도 안 바꿨으면 "").</summary>
    public string Result { get; private set; } = "";

    public JiraIssueDialog(JiraSettings jira, JiraClient.IssueView issue, Func<string, Task<byte[]>> fetch = null)
    {
        _jira = jira;
        _issue = issue;
        _fetch = fetch ?? (id => JiraClient.DownloadAttachmentAsync(jira, id));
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

        // 항목 (담당자 · AE 담당자 · 카메라 · 프레임그래버 …): 지금 값 + [항목 바꾸기…] (바로 저장)
        // 항목 (담당자 · AE 담당자 · 카메라 · 프레임그래버 …)은 오른쪽 탭에: 지금 값 + [항목 바꾸기…] (바로 저장)
        _fieldsList = new Panel { Dock = DockStyle.Top, Height = 30, BackColor = Theme.Background };
        var sideTitle = new Label { Text = "항목  · 더블클릭해서 바꾸기", Dock = DockStyle.Top, Height = 30, ForeColor = Theme.Text, Font = new Font(Theme.Body, FontStyle.Bold), Tag = CaptionTag };
        _side = new Panel { Dock = DockStyle.Right, Width = 300, BackColor = Theme.Background, AutoScroll = true, Padding = new Padding(14, 8, 10, 8) };
        UiFactory.AddDocked(_side, sideTitle, _fieldsList);
        Theme.UseDarkScrollBars(_side);
        _side.Resize += (_, _) => LayoutFields();
        ShowFieldMessage("불러오는 중…");

        // 설명 표: Jira 처럼 왼쪽 색 칸(항목) + 오른쪽 내용 (글머리표 · 실제 이미지)
        rows.Add(Caption("설명  ·  Enter = 다음 글머리표 · Tab / Shift+Tab = 단계 · 이미지는 끌거나 잘라 붙여서 옮기기, 지우면 설명에서 빠짐 (첨부파일은 남음)"));
        foreach (var section in issue.Sections)
        {
            var editor = new JiraTextEditor { Dock = DockStyle.Fill, ReadOnly = section.Label.Length == 0 }; // 표 밖 글은 보기만
            editor.SetLines(section.Lines);
            rows.Add(SectionRow(section, editor));
            if (section.Label.Length > 0) _rows.Add((section.Label, editor.GetLines(), editor));
        }
        rows.Add(new Panel { Dock = DockStyle.Top, Height = 6 });
        foreach (var r in _rows) r.Editor.ImagePasted += image => AddPending($"캡처-{DateTime.Now:yyyyMMdd-HHmmss}.png", Png(image));

        // 첨부파일: 목록(누르면 열기) + 추가(버튼 · 끌어다 놓기 · 캡처 붙여넣기) → 저장할 때 올림
        _filesCaption = Caption("");
        rows.Add(_filesCaption);
        _files = new FlowLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
            BackColor = Theme.Surface, AllowDrop = true,
        };
        rows.Add(_files);
        RefreshFiles();
        // 파일 끌어다 놓기: 첨부 칸이나 창 빈 곳 어디든
        foreach (Control target in new Control[] { _files, _filesCaption, this })
        {
            target.AllowDrop = true;
            target.DragEnter += (_, e) => { if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true) e.Effect = DragDropEffects.Copy; };
            target.DragDrop += (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] paths) AddFiles(paths); };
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
        var sideLine = new Panel { Dock = DockStyle.Right, Width = 1, BackColor = Theme.Separator };
        UiFactory.AddDocked(this, buttons, _side, sideLine, _body);
    }

    private static List<string> Lines(string text) =>
        text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).Where(l => l.Trim().Length > 0).ToList();

    /// <summary>Jira 패널 색 (어두운 화면용): 배경, 글자, 기호.</summary>
    private static (Color Back, Color Fore, string Icon) PanelStyle(string panel) => panel switch
    {
        "info"    => (Color.FromArgb(0x1C, 0x2B, 0x41), Color.FromArgb(0x85, 0xB8, 0xFF), "ⓘ"),
        "note"    => (Color.FromArgb(0x2B, 0x27, 0x3F), Color.FromArgb(0xB8, 0xAC, 0xF6), "✎"),
        "success" => (Color.FromArgb(0x1C, 0x33, 0x29), Color.FromArgb(0x7E, 0xE2, 0xB8), "✔"),
        "warning" => (Color.FromArgb(0x33, 0x2E, 0x1B), Color.FromArgb(0xF5, 0xCD, 0x47), "⚠"),
        "error"   => (Color.FromArgb(0x42, 0x22, 0x1F), Color.FromArgb(0xFD, 0x98, 0x91), "⛔"),
        _         => (Theme.Background, Theme.Text, ""),
    };

    private const string SectionTag = "section";

    /// <summary>표 한 줄: 왼쪽 항목 칸(패널 색) + 오른쪽 내용 칸. 높이는 내용에 맞춰 늘어난다.</summary>
    private Panel SectionRow(JiraClient.DescSection section, JiraTextEditor editor)
    {
        var (back, fore, icon) = PanelStyle(section.Panel);
        var row = new Panel { Dock = DockStyle.Top, Height = 60, BackColor = Theme.Separator, Padding = new Padding(1), Tag = SectionTag };
        var chip = new Label
        {
            Text = section.Label.Length > 0 ? (icon.Length > 0 ? icon + "  " : "") + section.Label : "(표 밖)",
            Dock = DockStyle.Left, Width = 110, BackColor = back, ForeColor = fore,
            Font = new Font(Theme.Body, FontStyle.Bold), TextAlign = ContentAlignment.TopLeft, Padding = new Padding(8, 8, 4, 4),
        };
        var cell = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Input, Padding = new Padding(8, 6, 4, 4) };
        cell.Controls.Add(editor);
        var gap = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Theme.Separator };
        row.Controls.Add(cell);
        row.Controls.Add(gap);
        row.Controls.Add(chip);
        editor.ScrollBars = RichTextBoxScrollBars.None;
        editor.ContentsResized += (_, e) =>
        {
            int h = Math.Max(e.NewRectangle.Height, LogicalToDeviceUnits(28)) + cell.Padding.Vertical + row.Padding.Vertical + LogicalToDeviceUnits(4);
            if (row.Height != h) row.Height = h;
        };
        return row;
    }

    /// <summary>설명 속 이미지를 받아 칸 안 "[이미지 n]" 자리에 실제 그림으로 넣는다 (못 받으면 글자로 남아도 저장은 됨).</summary>
    private async Task LoadImagesAsync()
    {
        for (int i = 0; i < _issue.Media.Count; i++)
        {
            var att = JiraClient.AttachmentOf(_issue, _issue.Media[i]);
            if (att == null) continue;
            try
            {
                byte[] bytes = await _fetch(att.Id);
                if (IsDisposed) return;
                using var ms = new MemoryStream(bytes);
                using var image = Image.FromStream(ms);
                foreach (var r in _rows)
                {
                    int width = Math.Max(LogicalToDeviceUnits(120), r.Editor.ClientSize.Width - LogicalToDeviceUnits(24));
                    if (r.Editor.PlaceImage(i + 1, image, Math.Min(width, LogicalToDeviceUnits(520)))) break;
                }
            }
            catch { /* 못 받은 그림은 [이미지 n] 글자로 둔다 */ }
        }
    }

    // ───────────────────────── 첨부파일 ─────────────────────────

    private static byte[] Png(Image image)
    {
        using var ms = new MemoryStream();
        image.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        return ms.ToArray();
    }

    private static string SizeText(long bytes) =>
        bytes >= 1 << 20 ? $"{bytes / 1048576.0:0.#}MB" : bytes >= 1024 ? $"{bytes / 1024.0:0}KB" : $"{bytes}B";

    private void AddPending(string name, byte[] bytes)
    {
        _pending.Add((name, bytes));
        RefreshFiles();
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                if (info.Length > 50L << 20) { MessageBox.Show(this, $"{info.Name}: 50MB 넘는 파일은 Jira 에서 올려 주세요.", Text); continue; }
                _pending.Add((info.Name, File.ReadAllBytes(path)));
            }
            catch (Exception ex) { MessageBox.Show(this, $"{Path.GetFileName(path)}: {ex.Message}", Text); }
        }
        RefreshFiles();
    }

    /// <summary>첨부파일 칸을 다시 그린다: 있는 파일(누르면 열기) · 올릴 파일(누르면 빼기) · [+ 파일 추가].</summary>
    private void RefreshFiles()
    {
        int count = _issue.Attachments.Count;
        _filesCaption.Text = $"첨부파일 {count}개" + (_pending.Count > 0 ? $" · 올릴 파일 {_pending.Count}개 (저장할 때)" : "")
                             + "  ·  누르면 열기 · 파일을 여기로 끌어다 놓거나 설명 칸에 캡처를 Ctrl+V";
        _files.SuspendLayout();
        foreach (Control c in _files.Controls) c.Dispose();
        _files.Controls.Clear();
        foreach (var a in _issue.Attachments)
        {
            var chip = Chip($"{a.Filename}  {SizeText(a.Size)}", Theme.Text, Theme.Input);
            chip.Click += async (_, _) => await OpenAttachmentAsync(a);
            _files.Controls.Add(chip);
        }
        foreach (var (name, bytes) in _pending.ToList())
        {
            var chip = Chip($"⬆ {name}  {SizeText(bytes.Length)}  ✕", Theme.Accent, Theme.Selected);
            _tips.SetToolTip(chip, "저장할 때 올라가요 · 누르면 빼기");
            chip.Click += (_, _) => { _pending.RemoveAll(p => p.Name == name && p.Bytes == bytes); RefreshFiles(); };
            _files.Controls.Add(chip);
        }
        var add = Chip("+ 파일 추가", Theme.TextDim, Theme.Surface);
        add.Click += (_, _) =>
        {
            using var pick = new OpenFileDialog { Multiselect = true, Title = "Jira 에 첨부할 파일" };
            if (pick.ShowDialog(this) == DialogResult.OK) AddFiles(pick.FileNames);
        };
        _files.Controls.Add(add);
        _files.ResumeLayout();
    }

    private Label Chip(string text, Color fore, Color back) => new()
    {
        Text = text, AutoSize = true, ForeColor = fore, BackColor = back, Cursor = Cursors.Hand, Font = Theme.Body,
        Padding = new Padding(LogicalToDeviceUnits(8), LogicalToDeviceUnits(4), LogicalToDeviceUnits(8), LogicalToDeviceUnits(4)),
        Margin = new Padding(0, 0, LogicalToDeviceUnits(6), LogicalToDeviceUnits(6)),
    };

    /// <summary>첨부파일을 임시 폴더에 받아 기본 프로그램으로 연다.</summary>
    private async Task OpenAttachmentAsync(JiraClient.Attachment a)
    {
        try
        {
            _note.Text = $"받는 중… {a.Filename}";
            string dir = Path.Combine(Path.GetTempPath(), "Kkeujeok", "jira", _issue.Key);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, string.Concat(a.Filename.Split(Path.GetInvalidFileNameChars())));
            if (!File.Exists(path)) await File.WriteAllBytesAsync(path, await _fetch(a.Id));
            _note.Text = "";
            OpenUrl(path);
        }
        catch (Exception ex)
        {
            _note.Text = "";
            MessageBox.Show(this, $"{a.Filename} 을(를) 받지 못했어요.\n{ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ───────────────────────── 저장 ─────────────────────────

    private async Task SaveAsync()
    {
        string summary = _summary.Text.Trim();
        if (summary.Length == 0) { MessageBox.Show(this, "요약을 비울 수 없어요.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
        bool summaryChanged = summary != _issue.Summary.Trim();
        foreach (var r in _rows) r.Editor.ShareImages(_rows.Select(x => x.Editor)); // 다른 칸으로 옮긴 그림도 알아보게
        var rows = new Dictionary<string, List<string>>();
        foreach (var r in _rows)
        {
            var now = r.Editor.GetLines();
            if (!now.SequenceEqual(r.Original)) rows[r.Label] = now;
        }
        var transition = _status.SelectedIndex > 0 ? _transitions[_status.SelectedIndex - 1] : null;
        string comment = _comment.Text.Trim();
        if (!summaryChanged && rows.Count == 0 && transition == null && comment.Length == 0 && _pending.Count == 0) { Close(); return; }

        _save.Enabled = false;
        _note.Text = "저장 중…";
        var done = new List<string>();
        try
        {
            if (summaryChanged || rows.Count > 0)
            {
                var missing = await JiraClient.UpdateIssueAsync(_jira, _issue.Key, summaryChanged ? summary : null, rows, _issue.Media);
                if (summaryChanged) done.Add("요약");
                done.AddRange(rows.Keys.Except(missing));
                if (missing.Count > 0)
                    MessageBox.Show(this, $"설명 표에서 '{string.Join("', '", missing)}' 칸을 찾지 못해 그 칸은 저장하지 않았어요.", Text,
                                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            if (_pending.Count > 0)
            {
                int uploaded = 0;
                foreach (var (name, bytes) in _pending.ToList())
                {
                    _note.Text = $"첨부 올리는 중… {name}";
                    await JiraClient.UploadAttachmentAsync(_jira, _issue.Key, name, bytes);
                    _pending.RemoveAt(0);
                    uploaded++;
                }
                done.Add($"첨부 {uploaded}개");
                RefreshFiles();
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

    // ───────────────────────── 항목 ─────────────────────────

    private async Task LoadFieldsAsync()
    {
        try
        {
            (_fields, _values) = await JiraClient.EditFieldsAsync(_jira, _issue.Key);
            // 이슈 만들기와 같은 칸만 (profile.json 의 Jira.ShowFields), 담당자와 값이 든 칸은 늘 보임
            _fields = _fields.Where(f => f.Required || _jira.ShowFields.Count == 0 || _jira.ShowFields.Contains(f.Id)
                                         || f.Id == "assignee" || _values.ContainsKey(f.Id))
                             .Where(f => !_jira.ExtraFields.ContainsKey(f.Id)).ToList();
            ShowFields();
        }
        catch (Exception ex)
        {
            ShowFieldMessage("항목을 불러오지 못했어요\n" + ex.Message);
        }
    }

    /// <summary>항목마다 작은 회색 이름 / 그 아래 값 (비었으면 "없음"). 더블클릭 = 그 항목 바꾸기.</summary>
    private void ShowFields()
    {
        // 값이 있는 항목 먼저, 빈 항목은 뒤에
        var items = _fields.Select(f => (Field: f, Value: JiraClient.FieldText(_values.GetValueOrDefault(f.Id)).Replace("\n", " / ")))
                           .OrderBy(x => x.Value.Length == 0).ToList();
        if (items.Count == 0) { ShowFieldMessage("(바꿀 수 있는 항목 없음)"); return; }
        _fieldsList.SuspendLayout();
        foreach (Control c in _fieldsList.Controls) c.Dispose();
        _fieldsList.Controls.Clear();
        var labels = new List<Control>();
        foreach (var (field, value) in items)
        {
            var name = new Label { Text = field.Name + (field.Required ? " *" : ""), Dock = DockStyle.Top, ForeColor = Theme.TextDim, Font = Theme.Small, UseMnemonic = false, Tag = "name" };
            var val = new Label { Text = value.Length > 0 ? value : "없음", Dock = DockStyle.Top, ForeColor = value.Length > 0 ? Theme.Text : Theme.TextDim,
                                  Font = Theme.Body, UseMnemonic = false, Tag = "value" };
            foreach (var l in new[] { name, val })
            {
                l.Cursor = Cursors.Hand;
                _tips.SetToolTip(l, "더블클릭해서 바꾸기");
                l.DoubleClick += async (_, _) => await EditFieldAsync(field);
                l.MouseEnter += (_, _) => { name.BackColor = val.BackColor = Theme.Hover; };
                l.MouseLeave += (_, _) => { name.BackColor = val.BackColor = Theme.Background; };
            }
            labels.Add(name);
            labels.Add(val);
        }
        UiFactory.AddDocked(_fieldsList, labels.ToArray());
        _fieldsList.ResumeLayout();
        LayoutFields();
    }

    private void ShowFieldMessage(string text)
    {
        foreach (Control c in _fieldsList.Controls) c.Dispose();
        _fieldsList.Controls.Clear();
        _fieldsList.Controls.Add(new Label { Text = text, Dock = DockStyle.Top, ForeColor = Theme.TextDim, Font = Theme.Small, UseMnemonic = false, Tag = "value" });
        LayoutFields();
    }

    /// <summary>오른쪽 탭 폭에 맞춰 이름/값 줄 높이(줄바꿈 포함)를 다시 잰다.</summary>
    private void LayoutFields()
    {
        int w = Math.Max(LogicalToDeviceUnits(80), _side.ClientSize.Width - _side.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
        int total = 0;
        foreach (Control c in _fieldsList.Controls)
        {
            var size = TextRenderer.MeasureText(c.Text, c.Font, new Size(w, int.MaxValue), TextFormatFlags.WordBreak);
            c.Height = size.Height + LogicalToDeviceUnits(Equals(c.Tag, "value") ? 10 : 2);
            total += c.Height;
        }
        _fieldsList.Height = total + LogicalToDeviceUnits(4);
        foreach (Control c in _side.Controls)
            if (Equals(c.Tag, CaptionTag)) c.Height = TextRenderer.MeasureText("가", c.Font).Height + LogicalToDeviceUnits(14);
    }

        private bool _editingField;

    /// <summary>항목 하나 바꾸기 (더블클릭): 이슈 만들기와 같은 입력 칸, 바뀌었으면 바로 저장.</summary>
    private async Task EditFieldAsync(JiraClient.Field field)
    {
        if (_editingField) return;
        _editingField = true;
        var fields = new List<JiraClient.Field> { field };
        try
        {
            var users = new Dictionary<string, List<JiraClient.JiraUser>>();
            if (field.IsUser)
            {
                _note.Text = "사람 후보 불러오는 중…";
                users = await JiraClient.RecentUsersAsync(_jira, new[] { field.Id });
                _note.Text = "";
            }
            // 지금 들어 있는 사람 이름 (후보에 없어도 이름으로 보이게)
            var names = new Dictionary<string, string>();
            foreach (var v in _values.Values)
                foreach (var u in v is JsonArray arr ? arr.ToList() : new List<JsonNode> { v })
                    if (u is JsonObject uo && uo["accountId"] is JsonNode id && uo["displayName"] is JsonNode dn) names[id.ToString()] = dn.ToString();

            Dictionary<string, JsonNode> picked;
            using (var dialog = new JiraCreateDialog(null, _jira, fields, users, id => _values.GetValueOrDefault(id), names, _issue.Key) { TopMost = TopMost })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                picked = dialog.Values;
            }
            var changes = new Dictionary<string, JsonNode>();
            foreach (var f in fields)
            {
                var now = picked.GetValueOrDefault(f.Id);
                if (JiraClient.FieldKey(now) != JiraClient.FieldKey(_values.GetValueOrDefault(f.Id))) changes[f.Id] = now; // null = 비우기
            }
            if (changes.Count == 0) return;
            _note.Text = "항목 저장 중…";
            await JiraClient.SetFieldsAsync(_jira, _issue.Key, changes);
            await LoadFieldsAsync(); // 저장된 값으로 다시
            string what = field.Name;
            _note.Text = "항목 저장: " + what;
            Result = (Result.Length > 0 ? Result + " · " : $"Jira {_issue.Key} 저장: ") + what;
        }
        catch (Exception ex)
        {
            _note.Text = "";
            MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _editingField = false; }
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
            if (Equals(c.Tag, SectionTag))
            {
                foreach (Control part in c.Controls)
                {
                    if (part is Label chip) { chip.Width = Px(112); chip.Padding = new Padding(Px(8), Px(7), Px(4), Px(4)); }
                    else if (part.Controls.Count == 1) part.Padding = new Padding(Px(8), Px(6), Px(4), Px(4));
                }
                continue;
            }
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
        // 오른쪽 항목 탭만큼 넓게 (화면이 좁으면 탭을 줄임)
        int w = Math.Min(LogicalToDeviceUnits(1080), area.Width - 40), h = Math.Min(LogicalToDeviceUnits(980), area.Height - 40);
        _side.Width = Math.Min(LogicalToDeviceUnits(300), w / 3);
        _side.Padding = new Padding(LogicalToDeviceUnits(14), LogicalToDeviceUnits(8), LogicalToDeviceUnits(10), LogicalToDeviceUnits(8));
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
        await Task.WhenAll(LoadTransitionsAsync(), LoadImagesAsync(), LoadFieldsAsync());
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }
}
