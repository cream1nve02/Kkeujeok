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
    private readonly List<(JiraClient.DescriptionRow Row, TextBox Box)> _description = new();
    private readonly SuggestBox _suggest = new();
    private readonly IReadOnlyDictionary<string, string> _knownNames;
    private readonly Panel _body;
    private UserBox _activeUserBox;
    private readonly bool _editing;

    /// <param name="last">칸 id → 처음 넣어 둘 값 (만들 때 = 지난번 값, 고칠 때 = 지금 값, 없으면 null)</param>
    /// <param name="editKey">이미 있는 이슈의 항목 고치기면 그 키 (요약·설명 칸 없이 항목 칸만)</param>
    public JiraCreateDialog(EvalItem item, JiraSettings jira, List<JiraClient.Field> fields,
                            Dictionary<string, List<JiraClient.JiraUser>> users, Func<string, JsonNode> last,
                            IReadOnlyDictionary<string, string> knownNames, string editKey = null)
    {
        bool editing = _editing = editKey != null;
        _jira = jira;
        _knownNames = knownNames;
        _suggest.Picked += name => _activeUserBox?.Accept(name);
        // 칸 높이는 글씨 높이로 계산하므로 자동 배율은 끈다 (이중 배율·잘림 방지)
        AutoScaleMode = AutoScaleMode.None;
        Text = editing ? $"Jira {editKey} 항목 바꾸기" : $"Jira 이슈 만들기 · {jira.ProjectKey} / {jira.IssueType}";
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 980); // 실제 크기는 OnLoad 에서 화면 배율에 맞춰 다시 정하고, 화면보다 크면 줄인다
        MinimumSize = new Size(LogicalToDeviceUnits(480), LogicalToDeviceUnits(400));

        var rows = new List<Control>();
        _summary = new TextBox
        {
            Text = editing ? editKey : item.FullName, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
        };
        if (!editing) { rows.Add(Caption("요약 *")); rows.Add(Frame(_summary, Lines(1))); }

        // 설명 표: Jira 이슈 양식과 같은 항목. 줄마다 글머리표 하나. (고칠 때는 이슈 창에서 직접)
        foreach (var r in editing ? Enumerable.Empty<JiraClient.DescriptionRow>() : DefaultRows(item))
        {
            var box = new TextBox
            {
                Text = r.Text, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Multiline = true,
                AcceptsReturn = true, WordWrap = true,
                BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
            };
            rows.Add(Caption("설명 · " + r.Label));
            rows.Add(Frame(box, Lines(r.Label is "진행" or "환경" ? 4 : 3)));
            Theme.UseDarkScrollBars(box);
            _description.Add((r, box));
        }

        foreach (var f in fields)
        {
            var fieldUsers = (users.GetValueOrDefault(f.Id) ?? new()).ToList();
            var input = BuildInput(f, fieldUsers, last(f.Id) ?? f.Default, out int height);
            rows.Add(Caption(f.Name + (f.Required ? " *" : "")));
            if (input == null)
            {
                rows.Add(new Label { Text = "여기서는 넣을 수 없는 칸이에요 · Jira 에서 입력", Dock = DockStyle.Top, Height = 24, ForeColor = Theme.TextDim, Font = Theme.Small, Tag = CaptionTag });
                continue;
            }
            rows.Add(Frame(input, height));
            _inputs.Add((f, input, fieldUsers));
        }
        rows.Add(new Panel { Dock = DockStyle.Top, Height = 8 });

        var body = _body = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.Surface, Padding = new Padding(16, 4, 16, 4) };
        UiFactory.AddDocked(body, rows.ToArray());
        Theme.UseDarkScrollBars(body);
        body.Scroll += (_, _) => _suggest.Close(); // 목록이 칸에서 떨어져 떠 있지 않게
        body.MouseWheel += (_, _) => _suggest.Close();

        var ok = Button(editing ? "저장" : "만들기", Theme.Accent);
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

    /// <summary>설명 표 (줄마다 글머리표).</summary>
    public List<JiraClient.DescriptionRow> DescriptionRows =>
        _description.Select(d => d.Row with { Text = d.Box.Text }).ToList();

    /// <summary>처음 채워 둘 설명: 진행 = 일정 단계, 원인·해결 = 마무리 기록.</summary>
    private static IEnumerable<JiraClient.DescriptionRow> DefaultRows(EvalItem item)
    {
        string progress = string.Join("\r\n", item.Steps.Select(st =>
            $"{st.Start:MM'/'dd} {st.ShortName}" + (st.End.Date != st.Start.Date ? $" (~{st.End:MM'/'dd})" : "") +
            (st.Status == StepStatus.Done ? " 완료" : "")));
        yield return new("증상", "error", "");
        yield return new("환경", "note", "카메라(펌웨어) : \r\n보드(펌웨어) : \r\nSDK버전 : ");
        yield return new("진행", "warning", progress);
        yield return new("원인", "success", item.Cause);
        yield return new("해결", "info", item.Fix);
    }

    /// <summary>
    /// 칸 높이를 지금 화면 배율에서 실제로 그려지는 글씨 높이로 맞춘다.
    /// (글씨는 배율을 따라 커지는데 픽셀로 고정한 높이는 그대로라 잘리던 문제)
    /// </summary>
    private void ApplyHeights()
    {
        int Px(int logical) => LogicalToDeviceUnits(logical);
        int LineHeight(Font f) => TextRenderer.MeasureText("가Ag", f).Height;
        _body.SuspendLayout();
        foreach (Control c in _body.Controls)
        {
            if (Equals(c.Tag, CaptionTag)) { c.Height = LineHeight(c.Font) + Px(8); continue; }
            if (c is not Panel frame || frame.Tag is not int lines || frame.Controls.Count != 1) continue;
            var inner = frame.Controls[0];
            frame.Padding = new Padding(Px(6), Px(5), Px(6), Px(4));
            int pad = frame.Padding.Vertical;
            frame.Height = lines switch
            {
                < 0 => -lines * LineHeight(inner.Font) + pad + Px(4),
                AutoHeight when inner is CheckedListBox list => Math.Max(1, list.Items.Count) * (list.ItemHeight + Px(2)) + pad + Px(4),
                AutoHeight => Math.Max(inner.PreferredSize.Height, LineHeight(inner.Font) + Px(6)) + pad + Px(2),
                _ => lines,
            };
        }
        _body.ResumeLayout();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyHeights();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        ApplyHeights();
        int Px(int logical) => LogicalToDeviceUnits(logical);
        // 항목 고치기는 칸 수만큼만 (한 칸이면 작은 창), 만들기는 큰 창
        int content = _body.Controls.Cast<Control>().Sum(c => c.Height) + _body.Padding.Vertical
                      + Controls.OfType<FlowLayoutPanel>().Sum(b => b.Height) + Px(24);
        if (_editing) MinimumSize = new Size(Px(360), Px(140));
        ClientSize = _editing ? new Size(Px(520), Math.Max(Px(120), content)) : new Size(Px(760), Px(980));
        // 큰 창으로 열되, 화면(작업 영역) 안에 들어가게
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(Width, area.Width - 40), Math.Min(Height, area.Height - 40));
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _summary.Focus();
        _body.AutoScrollPosition = Point.Empty; // 맨 위부터 보이게
        _summary.SelectionStart = _summary.TextLength;
    }

    /// <summary>고른 사람 id → 이름 (다음에 이름으로 보여 주려고 기억).</summary>
    public Dictionary<string, string> UserNames =>
        _inputs.Select(i => i.Input).OfType<UserBox>().SelectMany(b => b.Picked).GroupBy(u => u.Id)
               .ToDictionary(g => g.Key, g => g.First().Name);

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
        height = AutoHeight; // 드롭다운·날짜 칸: 칸이 스스로 정한 높이
        if (f.IsUser)
        {
            height = Lines(1);
            var initialIds = (initial is JsonArray arr ? arr.ToList() : new List<JsonNode> { initial })
                .Select(JiraClient.UserIdOf).Where(id => id.Length > 0).ToList();
            var box = new UserBox(this, f.IsMulti, users, initialIds, _knownNames);
            _tips.SetToolTip(box, f.IsMulti ? "이름을 쳐서 찾기 · 여러 명은 이어서 계속" : "이름을 쳐서 찾기");
            return box;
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
                height = Lines(multi ? 3 : 1);
                return new TextBox
                {
                    Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, Multiline = multi,
                    BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
                    Text = initial is JsonValue ? initial.ToString() : JiraClient.FieldText(initial).Replace("\n", "\r\n"),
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
        height = AutoHeight;
        return list;
    }

    // ───────────────────────── 값 ─────────────────────────

    private JsonNode ValueOf(JiraClient.Field f, Control input, List<JiraClient.JiraUser> users)
    {
        switch (input)
        {
            case UserBox ub:
                var picked = ub.Picked;
                if (picked.Count == 0) return null;
                if (!f.IsMulti) return JiraClient.UserValue(_jira, picked[0].Id);
                return new JsonArray(picked.Select(u => (JsonNode)JiraClient.UserValue(_jira, u.Id)).ToArray());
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
        {
            if (input is UserBox ub && ub.Unknown.Count > 0)
            {
                missing = $"{f.Name}: '{string.Join("', '", ub.Unknown)}' 을(를) 목록에서 골라 주세요";
                return false;
            }
            if (f.Required && ValueOf(f, input, users) == null) names.Add(f.Name);
        }
        missing = string.Join(", ", names);
        return names.Count == 0;
    }

    private void ShowMissing(string missing) =>
        MessageBox.Show(this, missing.Contains("골라") ? missing : $"필수 칸을 채워 주세요: {missing}", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);

    // ───────────────────────── 모양 ─────────────────────────

    private static Label Caption(string text) => new()
    {
        Text = text, Dock = DockStyle.Top, Height = 28, ForeColor = Theme.TextDim, Font = Theme.Small, Tag = CaptionTag,
        TextAlign = ContentAlignment.BottomLeft,
    };

    /// <summary>글씨 n줄이 잘리지 않는 칸 높이 (화면 배율·글씨 크기를 따라감).</summary>
    /// 실제 높이는 화면에 그려질 글씨로 ApplyHeights 에서 잰다 (음수 = 줄 수 표시).
    private static int Lines(int n) => -n;
    private const int AutoHeight = 0;
    private const string CaptionTag = "caption";

    private static Panel Frame(Control inner, int height)
    {
        var frame = new Panel { Dock = DockStyle.Top, Height = Math.Max(height, 30), BackColor = Theme.Input, Tag = height };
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

    // ───────────────────────── 사람 칸 ─────────────────────────

    /// <summary>
    /// 이름을 쳐서 고르는 사람 칸. 누르면 자주 쓴 사람, 치면 걸러서(초성 가능) 보여 주고,
    /// 잠깐 멈추면 Jira 에서도 찾아 후보에 더한다. 여러 명 칸은 "가, 나, " 처럼 이어서.
    /// </summary>
    private sealed class UserBox : TextBox
    {
        private readonly JiraCreateDialog _owner;
        private readonly bool _multi;
        private readonly List<JiraClient.JiraUser> _known; // 후보 (자주 쓴 순 + 찾아 온 사람)
        private readonly System.Windows.Forms.Timer _searchDelay = new() { Interval = 350 };
        private string _searched = "";
        private List<string> _remoteHits = new(); // _searched 로 Jira 에서 찾은 이름 (이메일로 걸린 사람도 있어 그대로 보여 줌)
        private bool _accepting;

        public UserBox(JiraCreateDialog owner, bool multi, List<JiraClient.JiraUser> recent, List<string> initialIds,
                       IReadOnlyDictionary<string, string> knownNames)
        {
            _owner = owner;
            _multi = multi;
            _known = recent.ToList();
            foreach (var id in initialIds.Where(id => _known.All(u => u.Id != id)))
                _known.Insert(0, new JiraClient.JiraUser(id, knownNames.GetValueOrDefault(id) ?? id));
            Dock = DockStyle.Fill;
            BorderStyle = BorderStyle.None;
            BackColor = Theme.Input;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            PlaceholderText = "이름 입력";
            var names = initialIds.Select(id => _known.First(u => u.Id == id).Name).ToList();
            Text = names.Count == 0 ? "" : string.Join(", ", names) + (_multi ? ", " : "");

            _searchDelay.Tick += async (_, _) => { _searchDelay.Stop(); await SearchRemoteAsync(); };
        }

        /// <summary>쉼표 뒤 지금 치는 부분.</summary>
        private string Token => Text[(Text.LastIndexOf(',') + 1)..].Trim();

        /// <summary>적힌 이름 중 후보에 있는 사람.</summary>
        public List<JiraClient.JiraUser> Picked => Names().Select(Find).Where(u => u != null).Distinct().ToList();

        /// <summary>적혔지만 후보에 없는 이름.</summary>
        public List<string> Unknown => Names().Where(n => Find(n) == null).ToList();

        private IEnumerable<string> Names() =>
            Text.Split(',').Select(n => n.Trim()).Where(n => n.Length > 0).Take(_multi ? int.MaxValue : 1);

        private JiraClient.JiraUser Find(string name) =>
            _known.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));

        public void Accept(string name)
        {
            _accepting = true;
            int comma = Text.LastIndexOf(',');
            string prefix = _multi && comma >= 0 ? Text[..(comma + 1)].TrimEnd() + " " : "";
            Text = prefix + name + (_multi ? ", " : "");
            SelectionStart = TextLength;
            _accepting = false;
            _owner._suggest.Close();
            Focus();
        }

        private void ShowSuggestions()
        {
            if (!Focused) return;
            var already = new HashSet<string>(Names().Take(Math.Max(0, Names().Count() - (Token.Length > 0 ? 1 : 0))), StringComparer.OrdinalIgnoreCase);
            var names = _known.Select(u => u.Name).Where(n => !already.Contains(n)).Distinct();
            var matches = Hangul.Filter(names, Token);
            if (Token.Length > 0 && string.Equals(Token, _searched, StringComparison.OrdinalIgnoreCase))
                matches = matches.Concat(_remoteHits.Where(n => !already.Contains(n))).Distinct().Take(10).ToList();
            if (matches.Count == 1 && string.Equals(matches[0], Token, StringComparison.OrdinalIgnoreCase)) matches.Clear();
            _owner._activeUserBox = this;
            _owner._suggest.ShowFor(Parent ?? this, matches);
        }

        private async Task SearchRemoteAsync()
        {
            string q = Token;
            if (q.Length == 0 || q == _searched) return;
            _searched = q;
            try
            {
                var found = await JiraClient.SearchUsersAsync(_owner._jira, q);
                foreach (var u in found.Where(u => _known.All(k => k.Id != u.Id))) _known.Add(u);
                _remoteHits = found.Select(u => u.Name).ToList();
            }
            catch { /* 찾기 실패는 조용히: 최근 목록으로만 */ }
            if (!IsDisposed && Token == q) ShowSuggestions();
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            if (_accepting) return;
            ShowSuggestions();
            _searchDelay.Stop();
            _searchDelay.Start();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            ShowSuggestions();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            if (_owner._activeUserBox == this) _owner._suggest.Close();
        }

        protected override bool IsInputKey(Keys keyData) =>
            (keyData is Keys.Up or Keys.Down or Keys.Enter or Keys.Escape && _owner._suggest.IsOpen) || base.IsInputKey(keyData);

        protected override void OnKeyDown(KeyEventArgs e)
        {
            var suggest = _owner._suggest;
            if (suggest.IsOpen && _owner._activeUserBox == this)
            {
                switch (e.KeyCode)
                {
                    case Keys.Up: suggest.MoveSelection(-1); e.Handled = e.SuppressKeyPress = true; return;
                    case Keys.Down: suggest.MoveSelection(+1); e.Handled = e.SuppressKeyPress = true; return;
                    case Keys.Escape: suggest.Close(); e.Handled = e.SuppressKeyPress = true; return;
                    case Keys.Enter or Keys.Tab when suggest.Selected is string s:
                        Accept(s); e.Handled = e.SuppressKeyPress = true; return;
                }
            }
            base.OnKeyDown(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _searchDelay.Dispose();
            base.Dispose(disposing);
        }
    }

    protected override bool ProcessDialogKey(Keys keyData)
    {
        // 후보 목록이 열려 있으면 Enter/Esc 는 사람 칸이 먼저 (창의 만들기·취소로 가지 않게)
        if (_suggest.IsOpen && _activeUserBox?.Focused == true && keyData is Keys.Enter or Keys.Escape) return false;
        return base.ProcessDialogKey(keyData);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _tips.Dispose();
        base.Dispose(disposing);
    }
}
