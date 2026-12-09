using System.Text.Json.Nodes;
using Kkeujeok.Ai;
using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>
/// Jira 이슈 만들기 창: 제목 + Jira 가 알려 주는 칸들 (필수 칸은 *).
/// 칸 종류마다: 사람 = 최근 이슈에 있던 사람 중 고르기, 목록 = 드롭다운, 여러 개 = 체크, 날짜/숫자/글 = 입력.
/// </summary>
internal sealed class JiraCreateDialog : Form
{
    private const string Empty = "(비움)";
    private const string Searchable = "search";
    /// <summary>이보다 항목이 많으면 체크 목록 대신 쳐서 찾는 칸.</summary>
    private const int ManyChoices = 12;

    private readonly JiraSettings _jira;
    private readonly TextBox _summary;
    private readonly List<(JiraClient.Field Field, Control Input, List<JiraClient.JiraUser> Users)> _inputs = new();
    private readonly ToolTip _tips = new();

    /// <param name="last">칸 id → 지난번에 넣은 값 (없으면 null)</param>
    public JiraCreateDialog(EvalItem item, JiraSettings jira, List<JiraClient.Field> fields,
                            Dictionary<string, List<JiraClient.JiraUser>> users, Func<string, JsonNode> last)
    {
        _jira = jira;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"Jira 이슈 만들기 · {jira.ProjectKey} / {jira.IssueType}";
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(480, Math.Min(720, 140 + fields.Count * 60));
        MinimumSize = new Size(380, 300);

        var rows = new List<Control> { Caption("요약 *") };
        _summary = new TextBox
        {
            Text = item.FullName, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
        };
        rows.Add(Frame(_summary, 34));

        foreach (var f in fields)
        {
            var fieldUsers = (users.GetValueOrDefault(f.Id) ?? new()).ToList();
            var input = BuildInput(f, fieldUsers, last(f.Id) ?? f.Default, out int height);
            rows.Add(Caption(f.Name + (f.Required ? " *" : "")));
            if (input == null)
            {
                rows.Add(new Label { Text = "여기서는 넣을 수 없는 칸이에요 · Jira 에서 입력", Dock = DockStyle.Top, Height = 24, ForeColor = Theme.TextDim, Font = Theme.Small });
                continue;
            }
            rows.Add(Frame(input, height));
            _inputs.Add((f, input, fieldUsers));
        }
        rows.Add(new Panel { Dock = DockStyle.Top, Height = 8 });

        var body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface, Padding = new Padding(16, 4, 16, 4) };
        UiFactory.AddDocked(body, rows.ToArray());
        Theme.UseDarkScrollBars(body);

        var ok = Button("만들기", Theme.Accent);
        var cancel = Button("취소", Theme.TextDim);
        cancel.DialogResult = DialogResult.Cancel;
        ok.Click += (_, _) => { if (Validate(out string missing)) DialogResult = DialogResult.OK; else ShowMissing(missing); };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            BackColor = Theme.Background, Padding = new Padding(8, 6, 8, 6),
        };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        CancelButton = cancel;

        UiFactory.AddDocked(this, buttons, body);
    }

    public string Summary => _summary.Text.Trim();

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _summary.Focus();
        if (_summary.Parent?.Parent is ScrollableControl body) body.AutoScrollPosition = Point.Empty; // 맨 위부터 보이게
        _summary.SelectionStart = _summary.TextLength;
    }

    /// <summary>값이 있는 칸만: 칸 id → Jira 값.</summary>
    public Dictionary<string, JsonNode> Values
    {
        get
        {
            var values = new Dictionary<string, JsonNode>();
            foreach (var (f, input, users) in _inputs)
                if (ValueOf(f, input, users) is JsonNode v) values[f.Id] = v;
            return values;
        }
    }

    // ───────────────────────── 칸 만들기 ─────────────────────────

    private Control BuildInput(JiraClient.Field f, List<JiraClient.JiraUser> users, JsonNode initial, out int height)
    {
        height = 40; // 드롭다운·날짜 칸이 잘리지 않게
        if (f.IsUser && !f.IsMulti)
        {
            var ids = new HashSet<string>(users.Select(u => u.Id));
            string pick = JiraClient.UserIdOf(initial);
            var list = users.ToList();
            if (pick.Length > 0 && !ids.Contains(pick)) list.Insert(0, new JiraClient.JiraUser(pick, pick)); // 지난번 사람이 최근 목록에 없으면
            users.Clear(); users.AddRange(list);
            return Combo(list.Select(u => u.Name), list.FindIndex(u => u.Id == pick));
        }
        if (f.IsUser && f.IsMulti)
        {
            var picked = new HashSet<string>((initial as JsonArray ?? new JsonArray()).Select(JiraClient.UserIdOf));
            return Checks(users.Select(u => (u.Name, picked.Contains(u.Id))), out height);
        }
        if (f.Choices.Count > ManyChoices)
        {
            // 항목이 많은 칸(제품 목록 등): 쳐서 찾는 칸, 하나 고르기
            string id = (initial as JsonArray)?.FirstOrDefault()?["id"]?.ToString() ?? initial?["id"]?.ToString() ?? "";
            var box = new ComboBox
            {
                Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDown, FlatStyle = FlatStyle.Flat,
                BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body, Tag = Searchable,
                AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.ListItems,
                MaxDropDownItems = 15,
            };
            box.Items.AddRange(f.Choices.Select(c => (object)c.Label).ToArray());
            box.Text = f.Choices.FirstOrDefault(c => c.Id == id)?.Label ?? "";
            _tips.SetToolTip(box, "글자를 쳐서 찾기");
            return box;
        }
        if (f.Choices.Count > 0 && !f.IsMulti)
        {
            string id = initial?["id"]?.ToString() ?? "";
            return Combo(f.Choices.Select(c => c.Label), f.Choices.FindIndex(c => c.Id == id));
        }
        if (f.Choices.Count > 0 && f.IsMulti)
        {
            var picked = new HashSet<string>((initial as JsonArray ?? new JsonArray()).Select(v => v?["id"]?.ToString() ?? ""));
            return Checks(f.Choices.Select(c => (c.Label, picked.Contains(c.Id))), out height);
        }
        switch (f.Type)
        {
            case "date":
            case "datetime":
                var picker = new DateTimePicker
                {
                    Dock = DockStyle.Fill, ShowCheckBox = true, Checked = false, Format = DateTimePickerFormat.Custom,
                    CustomFormat = f.Type == "date" ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm",
                    CalendarMonthBackground = Theme.Input,
                };
                if (initial is JsonValue && DateTime.TryParse(initial.ToString(), out var d)) { picker.Value = d; picker.Checked = true; }
                return picker;
            case "number":
            case "string":
                bool multi = f.Custom.EndsWith(":textarea", StringComparison.Ordinal);
                height = multi ? 64 : 34;
                return new TextBox
                {
                    Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Multiline = multi,
                    BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
                    Text = initial is JsonValue ? initial.ToString() : "",
                };
        }
        return null;
    }

    private static ComboBox Combo(IEnumerable<string> labels, int selected)
    {
        var box = new ComboBox
        {
            Dock = DockStyle.Fill, DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
        };
        box.Items.Add(Empty);
        box.Items.AddRange(labels.Cast<object>().ToArray());
        box.SelectedIndex = selected + 1; // -1(없음) → (비움)
        return box;
    }

    private static CheckedListBox Checks(IEnumerable<(string Label, bool Checked)> items, out int height)
    {
        var list = new CheckedListBox
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, CheckOnClick = true,
            BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body, IntegralHeight = false,
        };
        foreach (var (label, on) in items) list.Items.Add(label, on);
        height = Math.Max(1, list.Items.Count) * (list.ItemHeight + 2) + 8;
        return list;
    }

    // ───────────────────────── 값 ─────────────────────────

    private JsonNode ValueOf(JiraClient.Field f, Control input, List<JiraClient.JiraUser> users)
    {
        switch (input)
        {
            case ComboBox search when Equals(search.Tag, Searchable):
                var choice = f.Choices.FirstOrDefault(c => string.Equals(c.Label, search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
                if (choice == null) return null;
                var one = new JsonObject { ["id"] = choice.Id };
                return f.IsMulti ? new JsonArray(one) : one;
            case ComboBox box when box.SelectedIndex > 0:
                int i = box.SelectedIndex - 1;
                return f.IsUser ? JiraClient.UserValue(_jira, users[i].Id) : new JsonObject { ["id"] = f.Choices[i].Id };
            case CheckedListBox list when list.CheckedIndices.Count > 0:
                var arr = new JsonArray();
                foreach (int k in list.CheckedIndices)
                    arr.Add(f.IsUser ? JiraClient.UserValue(_jira, users[k].Id) : new JsonObject { ["id"] = f.Choices[k].Id });
                return arr;
            case DateTimePicker picker when picker.Checked:
                // date = "2026-12-09", datetime = "2026-12-09T14:00:00.000+0900"
                return JsonValue.Create(f.Type == "date"
                    ? picker.Value.ToString("yyyy-MM-dd")
                    : picker.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'.000'") + picker.Value.ToString("zzz").Replace(":", ""));
            case TextBox text when text.Text.Trim().Length > 0:
                if (f.Type == "number")
                    return double.TryParse(text.Text.Trim(), out double n) ? JsonValue.Create(n) : JsonValue.Create(text.Text.Trim());
                return JiraClient.TextValue(_jira, f, text.Text.Trim());
        }
        return null;
    }

    private bool Validate(out string missing)
    {
        var names = new List<string>();
        if (Summary.Length == 0) names.Add("요약");
        foreach (var (f, input, users) in _inputs)
            if (f.Required && ValueOf(f, input, users) == null) names.Add(f.Name);
        missing = string.Join(", ", names);
        return names.Count == 0;
    }

    private void ShowMissing(string missing) =>
        MessageBox.Show(this, $"필수 칸을 채워 주세요: {missing}", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

    // ───────────────────────── 모양 ─────────────────────────

    private static Label Caption(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, Height = 28, ForeColor = Theme.TextDim, Font = Theme.Small,
        TextAlign = ContentAlignment.BottomLeft,
    };

    private static Panel Frame(Control inner, int height)
    {
        var frame = new Panel { Dock = DockStyle.Top, Height = height, BackColor = Theme.Input, Padding = new Padding(6, 5, 6, 3) };
        frame.Controls.Add(inner);
        return frame;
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

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }
}
