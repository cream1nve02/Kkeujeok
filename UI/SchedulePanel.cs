using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Kkeujeok.Ai;
using Kkeujeok.Model;

namespace Kkeujeok.UI;

/// <summary>
/// 일정표 (업체 · Item · 종류 · 단계 · 시작 · 종료 · 현황 · 담당자 + 간트).
/// 이름을 넣으면 고른 유형(profile.json)의 단계가 오늘부터 잡히고, 표에서 바로 고친다.
/// 현황은 날짜로 예정/진행/지연이 자동으로 바뀌고, 완료·보류는 직접 표시한다.
/// </summary>
internal sealed class SchedulePanel : Panel
{
    // 하루 폭: 주간 보기는 날마다 칸이 보이게 넓게, 월간 보기는 두세 달이 한눈에
    private int DayWidthLogical => _settings.ScheduleWeekly ? 34 : 9;

    private readonly List<EvalItem> _items;
    private readonly List<string> _customers;
    private readonly SuggestBox _suggest = new();
    private bool _suggestForGrid; // 지금 목록이 업체 칸용인지 (아니면 위 입력칸의 "[업체")
    private readonly Action _save;
    private readonly Action<string> _sendToTodo;
    private readonly Func<IEnumerable<TaskItem>> _todos;
    private readonly WindowSettings _settings;
    private readonly Button _weekButton;
    private readonly Button _monthButton;
    private readonly Button _typeButton;
    private readonly ContextMenuStrip _typeMenu = new();

    private readonly TextBox _input = new();
    private readonly DataGridView _grid;
    private readonly Label _status;
    private readonly Label _emptyLabel;
    private readonly ContextMenuStrip _menu = new();
    private readonly CheckBox _showFinished;

    /// <summary>Jira 이슈 만들기 창에서 넣은 값 ("업체|칸" → JSON). 본창이 DashData.JiraPicks 를 넣어 준다.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public Dictionary<string, string> JiraPicks { get; set; } = new();

    /// <summary>우클릭 → 업체 모아보기 (업체 이름으로 찾기 창).</summary>
    public event Action<string> CustomerViewRequested;

    /// <summary>일정 표에서 할 일 글(업체·이름)을 고쳤을 때 (할 일 목록 다시 그리기용).</summary>
    public event Action TodosEdited;

    private DateTime _rangeStart; // 간트 첫날 (일요일)
    private int _rangeDays;
    private bool _filling;

    public SchedulePanel(List<EvalItem> items, List<string> customers, Func<IEnumerable<TaskItem>> todos, WindowSettings settings, Action save, Action<string> sendToTodo)
    {
        _items = items;
        _customers = customers;
        foreach (var c in items.Select(i => i.Customer?.Trim()).Where(c => !string.IsNullOrEmpty(c)))
            if (!_customers.Contains(c, StringComparer.OrdinalIgnoreCase)) _customers.Add(c);
        _todos = todos;
        _settings = settings;
        _save = save;
        _sendToTodo = sendToTodo;
        BackColor = Theme.Surface;

        _input.KeyDown += OnInputKeyDown;
        _input.TextChanged += (_, _) => SuggestForInput();
        _input.Leave += (_, _) => { if (!_suggestForGrid) _suggest.Close(); };
        _suggest.Picked += AcceptSuggestion;
        _suggest.ForgetRequested += name =>
        {
            _customers.RemoveAll(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
            _save();
            if (_suggestForGrid && _grid.EditingControl is TextBox tb) SuggestForCell(tb); else SuggestForInput();
        };
        _grid = BuildGrid();
        // 창이 비활성이어도 '마지막으로 일정 표를 보고 있었는지'를 기억 (Jira 단축키가 고른 일정으로 열리게)
        _grid.Enter += (_, _) => _gridPicked = true;
        _grid.Leave += (_, _) => _gridPicked = false;
        int lastWidth = 0;
        _grid.SizeChanged += (_, _) =>
        {
            // 창 폭이 바뀌면 간트 범위만 다시 맞춘다 (줄은 그대로)
            if (_showFinished == null || Math.Abs(_grid.Width - lastWidth) < 20) return; // 생성 중엔 건너뜀
            lastWidth = _grid.Width;
            ComputeRange(_items.Where(ShouldShow).ToList(), TimelineTodos());
            _grid.Invalidate();
        };

        _emptyLabel = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Theme.TextDim,
            TextAlign = ContentAlignment.MiddleCenter,
            Text = "할 일과 일정이 여기 타임라인에 같이 보입니다\n위 칸에 이름을 쓰고 Enter → 아래 [유형]의 단계가 오늘부터 잡힙니다",
        };
        var gridHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        gridHost.Controls.Add(_grid);
        gridHost.Controls.Add(_emptyLabel);

        _showFinished = new CheckBox
        {
            Text = "끝난 일도 보기",
            AutoSize = true,
            Dock = DockStyle.Right,
            ForeColor = Theme.TextDim,
            Font = Theme.Small,
            Padding = new Padding(0, 6, 8, 0),
        };
        _showFinished.CheckedChanged += (_, _) => Rebuild();
        _typeButton = UiFactory.TextButton("", (_, _) => _typeMenu.Show(_typeButton, new Point(0, -_typeMenu.PreferredSize.Height)));
        BuildTypeMenu();
        _weekButton = UiFactory.TextButton("주간", (_, _) => SetScale(true));
        _monthButton = UiFactory.TextButton("월간", (_, _) => SetScale(false));
        var footer = UiFactory.Footer(out _status, _showFinished,
            UiFactory.TextButton("엑셀로 복사", (_, _) => CopyForExcel(_items.Where(i => i.IsTest && ShouldShow(i)).ToList())), _monthButton, _weekButton, _typeButton);

        UiFactory.AddDocked(this, UiFactory.InputRow(_input, "일정·할 일 추가 · [업체] 이름 ~날짜 Enter · 종류는 아래 [유형]"), footer, gridHost);

        _menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        _menu.ForeColor = Theme.Text;
        _menu.Opening += BuildMenu;
        _grid.ContextMenuStrip = _menu;

        Rebuild();
    }

    private int TemplateIndex => Math.Clamp(_settings.ScheduleTemplate, 0, EvalItem.Templates.Count - 1);

    /// <summary>[유형]에서 '할 일'을 고른 상태 (ScheduleTemplate = -1): 입력이 단계 없는 할 일로 들어간다.</summary>
    private const int TodoType = -1;
    private bool TodoMode => _settings.ScheduleTemplate == TodoType;

    private void BuildTypeMenu()
    {
        _typeMenu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        var choices = new List<(ToolStripMenuItem Item, int Index)>();
        void AddChoice(string text, int index)
        {
            var menuItem = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
            menuItem.Click += (_, _) => { _settings.ScheduleTemplate = index; _save(); UpdateTypeButton(); };
            _typeMenu.Items.Add(menuItem);
            choices.Add((menuItem, index));
        }
        AddChoice("할 일   (단계 없이 마감만)", TodoType);
        for (int i = 0; i < EvalItem.Templates.Count; i++)
        {
            var t = EvalItem.Templates[i];
            AddChoice($"{t.Name}   ({string.Join(" → ", t.Steps.Select(s => StepShort(s.Name)))})", i);
        }
        _typeMenu.Items.Add(new ToolStripSeparator());
        var editItem = new ToolStripMenuItem("유형 고치기… (profile.json, 고친 뒤 다시 켜기)") { ForeColor = Theme.TextDim };
        editItem.Click += (_, _) =>
        {
            try { System.Diagnostics.Process.Start("notepad.exe", $"\"{Profile.FilePath}\""); }
            catch (Exception ex) { MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle); }
        };
        _typeMenu.Items.Add(editItem);
        _typeMenu.Opening += (_, _) =>
        {
            foreach (var (item, index) in choices) item.Checked = TodoMode ? index == TodoType : index == TemplateIndex;
        };
        UpdateTypeButton();
    }

    /// <summary>"1.준비 (자료 조사, …)" → "준비"</summary>
    private static string StepShort(string step)
    {
        string s = step.Split('(')[0].Trim();
        int dot = s.IndexOf('.');
        return dot >= 0 && dot < 3 ? s[(dot + 1)..] : s;
    }

    private void UpdateTypeButton() => _typeButton.Text = TodoMode ? "유형: 할 일" : $"유형: {EvalItem.Templates[TemplateIndex].Name}";

    private void SetScale(bool weekly)
    {
        _settings.ScheduleWeekly = weekly;
        _save();
        Rebuild();
        BeginInvoke(ScrollToToday);
    }

    /// <summary>
    /// 타임라인에 같이 보이는 할 일: 안 끝난 것 전부(마감 순, 마감 없는 건 뒤),
    /// '끝난 일도 보기'면 최근 1주 안에 끝낸 것도.
    /// </summary>
    private List<TaskItem> TimelineTodos()
    {
        var since = DateTime.Today.AddDays(-7);
        // 테스트 단계에서 올라온 할 일은 그 단계 막대로 이미 보이므로 뺀다
        return _todos()
            .Where(t => t.StepId == null)
            .Where(t => !t.Done || (_showFinished?.Checked == true && t.DoneAt >= since))
            .OrderBy(t => t.Done)
            .ThenBy(t => t.DueDate ?? DateTime.MaxValue)
            .ThenBy(t => t.CreatedAt)
            .ToList();
    }

    private bool ShouldShow(EvalItem e) =>
        _showFinished.Checked
        || (e.IsTest ? !e.IsFinished : !e.IsFinished && e.Steps.Any(s => s.End >= DateTime.Today.AddDays(-7)));

    /// <summary>현황 글자. 일반 일정은 지나가면 '지남' (지연이 아님).</summary>
    private static string StateOf(EvalItem item, EvalStep step, DateTime today)
    {
        string state = step.StatusText(today);
        return !item.IsTest && state == "지연" ? "지남" : state;
    }

    // ───────────────────────── 표 ─────────────────────────

    private DataGridView BuildGrid()
    {
        var grid = new KeyGrid
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackgroundColor = Theme.Surface,
            GridColor = Theme.Separator,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            AllowUserToOrderColumns = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            MultiSelect = false,
            EditMode = DataGridViewEditMode.EditOnKeystrokeOrF2,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            ScrollBars = ScrollBars.Both,
            Font = Theme.Content,
        };
        grid.ColumnHeadersHeight = grid.LogicalToDeviceUnits(44);
        grid.RowTemplate.Height = grid.LogicalToDeviceUnits(30);
        grid.DefaultCellStyle.BackColor = Theme.Surface;
        grid.DefaultCellStyle.ForeColor = Theme.Text;
        grid.DefaultCellStyle.SelectionBackColor = Theme.Selected;
        grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        grid.DefaultCellStyle.Padding = new Padding(4, 0, 4, 0);
        grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Background;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextDim;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Background;
        grid.ColumnHeadersDefaultCellStyle.Font = Theme.Small;
        grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        Theme.UseDarkScrollBars(grid);

        // 창이 좁아도 간트가 보이게: 이름·단계·날짜·현황만 고정, 담당자는 간트 쪽으로
        AddText("Customer", "업체", 70, frozen: true, center: true);
        AddText("Item", "Item", 110, frozen: true);
        AddText("Kind", "종류", 92, frozen: true, center: true);
        AddText("Jira", "Jira", 52, frozen: true, center: true); // Jira 설정이 있을 때만 보임
        AddText("Step", "단계", 150, frozen: true);
        AddText("Start", "시작", 46, frozen: true, center: true);
        AddText("End", "종료", 46, frozen: true, center: true);
        AddText("Status", "현황", 40, frozen: true, center: true, readOnly: true);
        AddText("Owner", "담당자", 56, frozen: false);
        AddText("Gantt", "", 100, frozen: false, readOnly: true);
        foreach (var n in new[] { "Customer", "Kind", "Jira", "Start", "End", "Status", "Owner" }) grid.Columns[n].DefaultCellStyle.Font = Theme.ContentSmall;

        grid.CellPainting += OnCellPainting;
        grid.CellParsing += OnCellParsing;
        grid.CellValueChanged += OnCellValueChanged;
        grid.CellDoubleClick += OnCellDoubleClick;
        grid.CellClick += OnJiraCellClick;
        grid.CellMouseEnter += (_, e) =>
            grid.Cursor = e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == "Jira"
                          && grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Value is string { Length: > 0 } ? Cursors.Hand : Cursors.Default;
        grid.DataError += (_, e) => e.ThrowException = false;
        grid.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            var hit = grid.HitTest(e.X, e.Y);
            if (hit.RowIndex >= 0) grid.CurrentCell = grid.Rows[hit.RowIndex].Cells[Math.Max(0, Math.Min(hit.ColumnIndex, 7))];
        };
        grid.KeyDown += OnGridKeyDown;
        grid.KeyHook = OnGridEditKey;
        grid.EditingControlShowing += (_, e) =>
        {
            if (e.Control is not TextBox tb) return;
            tb.TextChanged -= OnCellEditTextChanged; // 편집 칸은 재사용되므로 한 번만
            tb.TextChanged += OnCellEditTextChanged;
        };
        grid.CellEndEdit += (_, _) => { if (_suggestForGrid) _suggest.Close(); };
        // 가로 스크롤은 화면을 통째로 밀어 고정 칸 위에 간트 잔상이 남는다: 다시 그린다
        grid.Scroll += (_, e) => { if (e.ScrollOrientation == ScrollOrientation.HorizontalScroll) grid.Invalidate(); };
        return grid;

        void AddText(string name, string header, int width, bool frozen, bool center = false, bool readOnly = false)
        {
            var col = new DataGridViewTextBoxColumn
            {
                Name = name,
                HeaderText = header,
                Width = grid.LogicalToDeviceUnits(width),
                Frozen = frozen,
                ReadOnly = readOnly,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            if (center) col.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            grid.Columns.Add(col);
        }
    }

    /// <summary>모델 → 표. 일정마다 단계 줄을 늘어놓고, 이름은 첫 줄에만.</summary>
    private void Rebuild()
    {
        var (row0, col0) = (_grid.CurrentCell?.RowIndex ?? -1, _grid.CurrentCell?.ColumnIndex ?? 0);
        int scroll = _grid.Rows.Count > 0 ? _grid.FirstDisplayedScrollingRowIndex : 0;

        var visible = _items.Where(ShouldShow).ToList();
        var todos = TimelineTodos();
        ComputeRange(visible, todos);
        _weekButton.ForeColor = _settings.ScheduleWeekly ? Theme.Accent : Theme.TextDim;
        _monthButton.ForeColor = _settings.ScheduleWeekly ? Theme.TextDim : Theme.Accent;

        _grid.Columns["Jira"].Visible = Profile.Current.Jira.IsConfigured;
        _filling = true;
        _grid.Rows.Clear();
        var today = DateTime.Today;
        // 할 일: 맨 위에. 시작 = 추가한 날, 종료 = 마감
        for (int i = 0; i < todos.Count; i++)
        {
            var t = todos[i];
            int? left = t.DaysUntilDue(today);
            string state = t.Done ? "완료"
                         : left is null ? "진행"
                         : left < 0 ? "지연" : left == 0 ? "오늘" : $"D-{left}";
            // 업체 = 앞의 [업체] 또는 한 번 쓴 업체 이름으로 시작하면 그 이름, 종류 칸에 '할 일'
            var (customer, rest) = TodoCustomer(t);
            int r = _grid.Rows.Add(customer, rest, "할 일", "", "", Short(t.CreatedAt), t.DueDate is DateTime due ? Short(due) : "", state, "", "");
            var row = _grid.Rows[r];
            row.Tag = t;
            foreach (DataGridViewCell cell in row.Cells)
                cell.ReadOnly = cell.OwningColumn.Name is not ("Customer" or "Item"); // 업체·이름만 고칠 수 있음
            row.Cells["Kind"].Style.ForeColor = Theme.TextDim;
            row.Cells["Status"].Style.ForeColor = t.Done ? Theme.TextDim
                : left < 0 ? Theme.Danger : left <= 2 ? Theme.Warn : left is null ? Theme.Accent : Theme.TextDim;
            if (t.Done) row.Cells["Item"].Style.ForeColor = Theme.TextDim;
        }

        // 예전에 넣은 일반 일정 (지금은 새로 만들지 않음): 날짜순으로 한 줄씩
        var events = visible.Where(v => !v.IsTest && v.Steps.Count > 0).OrderBy(v => v.Steps[0].Start).ToList();
        for (int i = 0; i < events.Count; i++)
        {
            var item = events[i];
            var st = item.Steps[0];
            string state = StateOf(item, st, today);
            int r = _grid.Rows.Add("", i == 0 ? "일정" : "", "", "", st.Name, Short(st.Start), Short(st.End), state, st.Owner, "");
            var row = _grid.Rows[r];
            row.Tag = (item, st);
            row.Cells["Item"].ReadOnly = true;
            row.Cells["Kind"].ReadOnly = true;
            row.Cells["Customer"].ReadOnly = true;
            row.Cells["Status"].Style.ForeColor = state == "지남" ? Theme.TextDim : StatusColor(state);
            if (i == 0) { row.Cells["Item"].Style.Font = Theme.ContentHeading; row.Cells["Item"].Style.ForeColor = Theme.TextDim; }
        }

        foreach (var item in visible.Where(v => v.IsTest))
        {
            for (int i = 0; i < item.Steps.Count; i++)
            {
                var st = item.Steps[i];
                int r = _grid.Rows.Add(i == 0 ? item.Customer : "", i == 0 ? item.Name : "", i == 0 ? item.Kind : "", i == 0 ? JiraText(item) : "", st.Name, Short(st.Start), Short(st.End), st.StatusText(today), st.Owner, "");
                var row = _grid.Rows[r];
                row.Tag = (item, st);
                row.Cells["Item"].ReadOnly = i != 0;
                row.Cells["Kind"].ReadOnly = i != 0;
                row.Cells["Customer"].ReadOnly = i != 0;
                row.Cells["Jira"].ReadOnly = i != 0;
                row.Cells["Kind"].Style.ForeColor = KindColor(item.Kind);
                row.Cells["Status"].Style.ForeColor = StatusColor(st.StatusText(today));
                if (i == 0)
                {
                    row.Cells["Item"].Style.Font = Theme.ContentHeading;
                    row.Cells["Item"].ToolTipText = ItemTip(item);
                    var jira = row.Cells["Jira"];
                    jira.Style.ForeColor = item.JiraKey.Length > 0 ? Theme.Accent : Theme.TextDim;
                    jira.ToolTipText = item.JiraKey.Length > 0
                        ? $"{item.JiraKey} · 눌러서 이슈 보기 / 진행 추가 / 열기"
                        : "눌러서 Jira 이슈 만들기 · 이미 있는 이슈는 번호를 쳐서 연결";
                }
            }
            if (item.Steps.Count == 0 && item.IsTest)
            {
                int r = _grid.Rows.Add(item.Customer, item.Name, item.Kind, JiraText(item), "(단계 없음 · 우클릭으로 추가)", "", "", "", "", "");
                _grid.Rows[r].Tag = (item, (EvalStep)null);
            }
        }
        _filling = false;

        bool empty = visible.Count == 0 && todos.Count == 0;
        _emptyLabel.Visible = empty;
        _grid.Visible = !empty;
        if (!empty)
        {
            if (row0 >= 0 && row0 < _grid.Rows.Count) _grid.CurrentCell = _grid.Rows[row0].Cells[col0];
            if (scroll > 0 && scroll < _grid.Rows.Count) _grid.FirstDisplayedScrollingRowIndex = scroll;
        }
        UpdateStatus(todos);
    }

    /// <summary>남은 일 한 줄: 이번 주(토요일까지) · 이번 달 안에 걸린 안 끝난 단계와 마감 할 일, 지연.</summary>
    private void UpdateStatus(List<TaskItem> todos)
    {
        var today = DateTime.Today;
        var weekEnd = today.AddDays(6 - (int)today.DayOfWeek);
        var monthEnd = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
        var steps = _items.SelectMany(e => e.Steps.Where(s => e.IsTest || s.End >= today))
                          .Where(s => s.Status is not (StepStatus.Done or StepStatus.Hold)).ToList();

        var open = todos.Where(t => !t.Done).ToList();
        int Left(DateTime until) => steps.Count(s => s.Start <= until) + open.Count(t => t.DueDate <= until);
        int late = steps.Count(s => s.End.Date < today) + open.Count(t => t.DueDate < today);
        int week = Left(weekEnd), month = Left(monthEnd);

        _status.Text = week + month + late == 0 ? "" : $"남은 일 · 이번 주 {week} · 이번 달 {month}" + (late > 0 ? $" · 지연 {late}" : "");
        _status.ForeColor = late > 0 ? Theme.Danger : Theme.TextDim;
    }

    /// <summary>종류별 글자색: 이슈 = 빨강, 기본 유형 = 파랑, 다른 유형 = 노랑, 그 밖 = 흐리게.</summary>
    private static Color KindColor(string kind)
    {
        if (string.IsNullOrEmpty(kind)) return Theme.TextDim;
        if (kind.Contains("이슈") || kind.Contains("issue", StringComparison.OrdinalIgnoreCase)) return Theme.Danger;
        int index = EvalItem.Templates.ToList().FindIndex(t => t.Kind == kind);
        return index == 0 ? Theme.Accent : index > 0 ? Theme.Warn : Theme.TextDim;
    }

    private static string Short(DateTime d) => d.ToString("M'/'d");

    /// <summary>Item 칸 툴팁: 마무리 기록, Jira 키.</summary>
    private static string ItemTip(EvalItem item)
    {
        var lines = new List<string>();
        if (item.Cause.Length > 0) lines.Add("원인: " + item.Cause);
        if (item.Fix.Length > 0) lines.Add((item.IsIssue ? "조치: " : "결과: ") + item.Fix);
        if (item.JiraKey.Length > 0) lines.Add("Jira " + item.JiraKey);
        return string.Join("\n", lines);
    }

    private static Color StatusColor(string status) => status switch
    {
        "완료" => Theme.TextDim,
        "지연" => Theme.Danger,
        "진행" => Theme.Accent,
        "보류" => Theme.Warn,
        _ => Theme.Text,
    };

    private static (EvalItem Item, EvalStep Step) TagOf(DataGridViewRow row) =>
        row?.Tag is ValueTuple<EvalItem, EvalStep> t ? t : (null, null);

    // ───────────────────────── 편집 ─────────────────────────

    /// <summary>"12/7", "12-7", "2026-12-07", "7"(이번 달 7일) 을 날짜로.</summary>
    private void OnCellParsing(object sender, DataGridViewCellParsingEventArgs e)
    {
        string name = _grid.Columns[e.ColumnIndex].Name;
        if (name is not ("Start" or "End")) return;
        if (TryParseDate(e.Value as string, out var d))
        {
            e.Value = Short(d);
            e.ParsingApplied = true;
            _parsedDate = d;
        }
        else
        {
            _parsedDate = null;
        }
    }

    private DateTime? _parsedDate;

    private static bool TryParseDate(string text, out DateTime date)
    {
        date = default;
        text = (text ?? "").Trim().Replace('.', '-').Replace('/', '-');
        if (text.Length == 0) return false;
        var today = DateTime.Today;
        string[] formats = { "yyyy-M-d", "yy-M-d", "M-d", "d" };
        if (!DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return false;
        if (!text.Contains('-')) date = new DateTime(today.Year, today.Month, Math.Min(date.Day, DateTime.DaysInMonth(today.Year, today.Month)));
        else if (text.Count(c => c == '-') == 1)
        {
            // 연도 없이 쓴 날짜: 반년 넘게 지난 날짜면 내년으로
            date = new DateTime(today.Year, date.Month, date.Day);
            if (date < today.AddMonths(-6)) date = date.AddYears(1);
        }
        return true;
    }

    private void OnCellValueChanged(object sender, DataGridViewCellEventArgs e)
    {
        if (_filling || e.RowIndex < 0) return;
        var row = _grid.Rows[e.RowIndex];
        if (row.Tag is TaskItem todo) { EditTodoCell(todo, _grid.Columns[e.ColumnIndex].Name, (row.Cells[e.ColumnIndex].Value as string ?? "").Trim()); return; }
        var (item, step) = TagOf(row);
        if (item == null) return;
        string name = _grid.Columns[e.ColumnIndex].Name;
        string value = (row.Cells[e.ColumnIndex].Value as string ?? "").Trim();

        switch (name)
        {
            case "Item" when value.Length > 0: item.Name = value; break;
            case "Kind": item.Kind = value; break;
            case "Jira": item.JiraKey = NormalizeKey(value); break;
            case "Customer": item.Customer = value; RememberCustomer(value); break;
            case "Owner" when step != null: step.Owner = value; break;
            case "Step" when step != null && value.Length > 0:
                step.Name = value;
                if (!item.IsTest) item.Name = value;
                break;
            case "Start" when step != null && _parsedDate is DateTime start:
                // 시작을 옮기면 기간은 그대로 두고 종료도 같이 옮긴다
                var length = step.End - step.Start;
                step.Start = start;
                step.End = start + length;
                break;
            case "End" when step != null && _parsedDate is DateTime end:
                step.End = end < step.Start ? step.Start : end;
                break;
        }
        _parsedDate = null;
        _save();
        BeginInvoke(Rebuild); // 편집이 끝난 뒤 다시 그린다 (현황·막대·제품명 정리)
    }

    private void OnCellDoubleClick(object sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0) return;
        if (_grid.Rows[e.RowIndex].Tag is TaskItem todoRow)
        {
            if (_grid.Columns[e.ColumnIndex].Name is "Customer" or "Item") _grid.BeginEdit(true);
            else ToggleTodo(todoRow); // 현황·막대 등 나머지 칸 = 완료 전환
            return;
        }
        var (_, step) = TagOf(_grid.Rows[e.RowIndex]);
        if (step == null) return;
        string name = _grid.Columns[e.ColumnIndex].Name;
        if (name == "Jira") return; // 한 번 누르면 메뉴
        if (name is "Status" or "Gantt")
            SetStatus(step, step.Status == StepStatus.Done ? StepStatus.Auto : StepStatus.Done);
        else
            _grid.BeginEdit(true);
    }

    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        if (_grid.CurrentRow?.Tag is TaskItem todoRow && e.KeyCode == Keys.Space && !_grid.IsCurrentCellInEditMode)
        {
            ToggleTodo(todoRow);
            e.Handled = true;
            return;
        }
        var (item, step) = TagOf(_grid.CurrentRow);
        if (item == null) return;
        switch (e.KeyCode)
        {
            case Keys.Delete when step != null && !_grid.IsCurrentCellInEditMode:
                if (!item.IsTest) { if (Confirm($"'{item.Name}' 일정을 지울까요?")) { _items.Remove(item); Changed(); } }
                else if (Confirm($"'{step.Name}' 단계를 지울까요?")) { item.Steps.Remove(step); Changed(); }
                e.Handled = true;
                break;
            case Keys.Space when step != null && !_grid.IsCurrentCellInEditMode:
                SetStatus(step, step.Status == StepStatus.Done ? StepStatus.Auto : StepStatus.Done);
                e.Handled = true;
                break;
        }
    }

    private void SetStatus(EvalStep step, StepStatus status)
    {
        var item = _items.FirstOrDefault(i => i.Steps.Contains(step));
        bool wasFinished = item?.IsFinished == true;
        step.Status = status;
        Changed();
        // 마지막 단계를 끝내 일정이 끝났으면 마무리 기록
        if (item is { IsTest: true, IsFinished: true } && !wasFinished && !item.HasRecord) AskRecord(item);
    }

    /// <summary>마무리 기록 받기 (원인·조치 또는 결과). 건너뛰면 그대로.</summary>
    private void AskRecord(EvalItem item)
    {
        using var dialog = new WrapUpDialog(item) { TopMost = FindForm()?.TopMost ?? false };
        if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
        item.Cause = item.IsIssue ? dialog.Cause : item.Cause;
        item.Fix = dialog.Fix;
        Changed();
        if (item.HasRecord) _status.Text = "마무리 기록을 남겼어요 · Ctrl+F 로 찾을 수 있어요";
    }

    /// <summary>찾기 창에서 고른 일정으로 간다 (끝난 일정이면 '끝난 일도 보기'를 켠다).</summary>
    public void Reveal(EvalItem item)
    {
        if (!ShouldShow(item)) _showFinished.Checked = true; // Rebuild 됨
        else Rebuild();
        foreach (DataGridViewRow row in _grid.Rows)
        {
            if (TagOf(row).Item != item) continue;
            _grid.CurrentCell = row.Cells["Item"];
            if (!row.Displayed) _grid.FirstDisplayedScrollingRowIndex = row.Index;
            break;
        }
        _grid.Focus();
    }

    /// <summary>할 일의 업체 / 이름. 앞에 [업체] 가 있거나, 한 번 쓴 업체 이름(긴 것 먼저)으로 시작하면 그 업체.</summary>
    private (string Customer, string Text) TodoCustomer(TaskItem t)
    {
        var (customer, rest) = EvalItem.SplitCustomer(t.Text);
        if (customer.Length > 0) return (customer, rest);
        string text = t.Text.Trim();
        foreach (var c in _customers.Where(c => c.Length > 0).OrderByDescending(c => c.Length))
            if (text.Length > c.Length && text.StartsWith(c, StringComparison.OrdinalIgnoreCase) && char.IsWhiteSpace(text[c.Length]))
                return (text[..c.Length], text[c.Length..].Trim());
        return ("", text);
    }

    /// <summary>표에서 할 일 완료 / 완료 취소 (완료 기록은 할 일 목록과 같음).</summary>
    private void ToggleTodo(TaskItem todo)
    {
        todo.Done = !todo.Done;
        todo.DoneAt = todo.Done ? DateTime.Now : null;
        _status.Text = todo.Done ? $"'{todo.Text}' 완료" : $"'{todo.Text}' 완료 취소";
        TodosEdited?.Invoke();
        Changed();
    }

    /// <summary>표에서 할 일의 업체·이름을 고치면 할 일 글을 "[업체] 이름" 으로 다시 쓴다.</summary>
    private void EditTodoCell(TaskItem todo, string column, string value)
    {
        var (customer, rest) = TodoCustomer(todo);
        if (column == "Customer") customer = value;
        else if (column == "Item" && value.Length > 0) rest = value;
        else return;
        todo.Text = customer.Length > 0 ? $"[{customer}] {rest}" : rest;
        RememberCustomer(customer);
        TodosEdited?.Invoke();
        Changed();
    }

    private void Changed()
    {
        _save();
        Rebuild();
    }

    private bool Confirm(string text) =>
        MessageBox.Show(FindForm(), text, Program.WindowTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    // ───────────────────────── 업체 자동완성 ─────────────────────────

    private void RememberCustomer(string name)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0) return;
        _customers.RemoveAll(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
        _customers.Insert(0, name); // 최근 쓴 게 위로
        if (_customers.Count > 200) _customers.RemoveRange(200, _customers.Count - 200);
    }

    /// <summary>후보 보여 주기. 입력과 똑같은 하나만 남으면 닫는다.</summary>
    private void ShowSuggestions(Control anchor, string typed, bool forGrid)
    {
        var matches = Hangul.Filter(_customers, typed);
        if (matches.Count == 1 && string.Equals(matches[0], typed.Trim(), StringComparison.OrdinalIgnoreCase)) matches.Clear();
        _suggestForGrid = forGrid;
        _suggest.ShowFor(anchor, matches);
    }

    /// <summary>위 입력칸: "[" 로 시작하고 "]" 를 아직 안 닫았으면 업체 후보.</summary>
    private void SuggestForInput()
    {
        string t = _input.Text;
        if (t.StartsWith('[') && !t.Contains(']') && _input.Focused) ShowSuggestions(_input, t[1..], forGrid: false);
        else if (!_suggestForGrid) _suggest.Close();
    }

    private void OnCellEditTextChanged(object sender, EventArgs e)
    {
        if (sender is TextBox tb) SuggestForCell(tb);
    }

    private void SuggestForCell(TextBox tb)
    {
        bool customerCell = _grid.IsCurrentCellInEditMode && _grid.CurrentCell?.OwningColumn.Name == "Customer";
        if (customerCell && tb.Text.Trim().Length > 0) ShowSuggestions(tb, tb.Text, forGrid: true);
        else if (_suggestForGrid) _suggest.Close();
    }

    /// <summary>후보 확정 (Enter 또는 클릭).</summary>
    private void AcceptSuggestion(string name)
    {
        _suggest.Close();
        if (_suggestForGrid)
        {
            if (_grid.EditingControl is TextBox tb) tb.Text = name;
            _grid.EndEdit();
        }
        else
        {
            _input.Text = $"[{name}] ";
            _input.SelectionStart = _input.TextLength;
            _input.Focus();
        }
    }

    /// <summary>업체 칸 편집 중 ↑↓/Enter/Tab/Esc 는 목록이 먼저 받는다.</summary>
    private bool OnGridEditKey(Keys key)
    {
        if (!_suggestForGrid || !_suggest.IsOpen) return false;
        switch (key)
        {
            case Keys.Up: _suggest.MoveSelection(-1); return true;
            case Keys.Down: _suggest.MoveSelection(+1); return true;
            case Keys.Escape: _suggest.Close(); return true;
            case Keys.Enter or Keys.Tab:
                if (_suggest.Selected is string s && _grid.EditingControl is TextBox tb) tb.Text = s;
                _suggest.Close();
                return false; // 나머지(값 확정·이동)는 표가 원래대로
        }
        return false;
    }

    /// <summary>편집 중 방향키·Enter 를 가로챌 수 있는 표.</summary>
    private sealed class KeyGrid : DataGridView
    {
        public Func<Keys, bool> KeyHook;
        protected override bool ProcessDialogKey(Keys keyData) =>
            KeyHook?.Invoke(keyData) == true || base.ProcessDialogKey(keyData);
        protected override bool ProcessDataGridViewKey(KeyEventArgs e) =>
            KeyHook?.Invoke(e.KeyData) == true || base.ProcessDataGridViewKey(e);
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (!_suggestForGrid && _suggest.IsOpen)
        {
            switch (e.KeyCode)
            {
                case Keys.Up: _suggest.MoveSelection(-1); e.SuppressKeyPress = e.Handled = true; return;
                case Keys.Down: _suggest.MoveSelection(+1); e.SuppressKeyPress = e.Handled = true; return;
                case Keys.Escape: _suggest.Close(); e.SuppressKeyPress = e.Handled = true; return;
                case Keys.Enter when _suggest.Selected is string s:
                    e.SuppressKeyPress = e.Handled = true;
                    AcceptSuggestion(s);
                    return;
            }
        }
        if (e.KeyCode != Keys.Enter) return;
        e.SuppressKeyPress = true;
        string name = _input.Text.Trim();
        if (name.Length == 0) return;

        // 할 일: [유형]이 '할 일'이거나 "할 일 …"으로 시작하면 단계 없이 할 일 목록으로 (마감 ~날짜, [업체] 그대로)
        bool prefixed = name.StartsWith("할 일 ") || name.StartsWith("할일 ");
        if (TodoMode || prefixed)
        {
            string text = (name.StartsWith("할 일 ") ? name[4..] : name.StartsWith("할일 ") ? name[3..] : name).Trim();
            if (text.Length == 0) return;
            RememberCustomer(EvalItem.SplitCustomer(text).Customer);
            _input.Clear();
            _sendToTodo(text);
            _status.Text = $"'{text}' 할 일 추가 · 줄의 현황 칸을 두 번 누르거나 Space = 완료";
            return;
        }

        // 담당자는 마지막으로 쓴 이름을 그대로
        string owner = _items.SelectMany(i => i.Steps).Select(s => s.Owner).LastOrDefault(o => o.Length > 0) ?? "";
        // 끝의 "~목", "~12/10" = 이슈 대응이면 현장 가는 날
        var (title, target) = DueParser.Parse(name, DateTime.Today);
        var (customer, itemName) = EvalItem.SplitCustomer(title); // 앞의 [업체]
        title = itemName;
        int template = EvalItem.GuessTemplate(title, TemplateIndex);
        var created = EvalItem.Create(title, DateTime.Today, owner, template, target);
        created.Customer = customer;
        RememberCustomer(customer);
        _items.Add(created);
        _input.Clear();
        Changed();
        ScrollToToday();
        _status.Text = $"'{title}' 추가 ({EvalItem.Templates[template].Name}) · 날짜 칸을 눌러 고치세요 (예: 12/15) · 단계는 우클릭으로 추가/삭제";

    }

    // ───────────────────────── 우클릭 메뉴 ─────────────────────────

    private void BuildMenu(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _menu.Items.Clear();
        var (item, step) = TagOf(_grid.CurrentRow);
        if (item == null) { e.Cancel = true; return; }

        if (!item.IsTest && step != null)
        {
            Add(step.Status == StepStatus.Done ? "완료 취소" : "완료로 표시",
                () => SetStatus(step, step.Status == StepStatus.Done ? StepStatus.Auto : StepStatus.Done));
            Add("할 일로 보내기", () => { _sendToTodo($"{step.Name} ~{step.Start:M'/'d}"); _status.Text = "할 일에 추가했어요"; });
            Add("일정 삭제", () => { if (Confirm($"'{item.Name}' 일정을 지울까요?")) { _items.Remove(item); Changed(); } });
            foreach (ToolStripItem i in _menu.Items) i.ForeColor = Theme.Text;
            return;
        }

        if (step != null)
        {
            Add(step.Status == StepStatus.Done ? "완료 취소" : "완료로 표시",
                () => SetStatus(step, step.Status == StepStatus.Done ? StepStatus.Auto : StepStatus.Done));
            Add(step.Status == StepStatus.Hold ? "보류 해제" : "보류",
                () => SetStatus(step, step.Status == StepStatus.Hold ? StepStatus.Auto : StepStatus.Hold));
            Add("할 일로 보내기", () => { _sendToTodo($"{item.Name} {step.Name} ~{step.End:M'/'d}"); _status.Text = "할 일에 추가했어요"; });
            _menu.Items.Add(new ToolStripSeparator());
            Add("아래에 단계 추가", () => InsertStep(item, item.Steps.IndexOf(step) + 1));
            Add("다음 단계들 날짜 이어 붙이기", () => ChainFrom(item, step));
            Add("단계 삭제", () => { if (Confirm($"'{step.Name}' 단계를 지울까요?")) { item.Steps.Remove(step); Changed(); } });
            _menu.Items.Add(new ToolStripSeparator());
        }
        else
        {
            Add("단계 추가", () => InsertStep(item, item.Steps.Count));
        }
        Add(item.IsFinished ? "일정 다시 열기" : "일정 끝내기 (모든 단계 완료)", () =>
        {
            bool reopen = item.IsFinished;
            foreach (var s in item.Steps) s.Status = reopen ? StepStatus.Auto : StepStatus.Done;
            Changed();
            if (!reopen) AskRecord(item);
        });
        Add(item.HasRecord ? "마무리 기록 고치기…" : "마무리 기록 남기기…", () => AskRecord(item));
        if (item.Customer.Length > 0)
            Add($"'{item.Customer}' 모아보기", () => CustomerViewRequested?.Invoke(item.Customer));
        if (item.JiraKey.Length > 0)
        {
            Add($"Jira {item.JiraKey} 보기…", () => ShowJiraIssue(item));
            Add($"Jira {item.JiraKey} 진행 추가…", () => AddJiraProgress(item));
            Add($"Jira {item.JiraKey} 열기", () => OpenUrl(JiraClient.IssueUrl(Profile.Current.Jira, item.JiraKey)));
        }
        else
            Add("Jira 이슈 만들기…", () => CreateJiraIssue(item));
        _menu.Items.Add(new ToolStripSeparator());
        Add("이 일정 엑셀로 복사", () => CopyForExcel(new List<EvalItem> { item }));
        Add("일정 삭제", () => { if (Confirm($"'{item.Name}' 일정을 모두 지울까요?")) { _items.Remove(item); Changed(); } });
        foreach (ToolStripItem i in _menu.Items) i.ForeColor = Theme.Text;

        void Add(string text, Action action) => _menu.Items.Add(text, null, (_, _) => action());
    }

    // ───────────────────────── Jira ─────────────────────────

    private bool _gridPicked;

    /// <summary>
    /// Jira 단축키 (Ctrl+Alt+J): 일정 표에서 고른 줄이 있으면 그 일정으로
    /// (이슈가 없으면 만들기, 있으면 이슈 보기), 아니면 새 이슈 일정을 만들면서 이슈 만들기.
    /// </summary>
    public void JiraHotkey()
    {
        var (item, _) = _gridPicked ? TagOf(_grid.CurrentRow) : (null, null);
        if (item == null || !item.IsTest) { CreateJiraIssue(null); return; } // 단계 없는 행사(IsTest=false)는 이슈 대상 아님
        if (item.JiraKey.Length > 0) ShowJiraIssue(item);
        else CreateJiraIssue(item);
    }

    /// <summary>새 이슈 일정 (유형 = 이슈 대응). 요약 칸에 쓴 "[업체] 이름"으로 이름을 정한다.</summary>
    private EvalItem NewIssueItem()
    {
        int template = EvalItem.Templates.ToList().FindIndex(t => t.Kind.Contains("이슈") || t.Kind.Contains("issue", StringComparison.OrdinalIgnoreCase));
        if (template < 0) template = EvalItem.GuessTemplate("이슈", TemplateIndex);
        string owner = _items.SelectMany(i => i.Steps).Select(s => s.Owner).LastOrDefault(o => o.Length > 0) ?? "";
        return EvalItem.Create("", DateTime.Today, owner, template);
    }

    /// <param name="item">null 이면 새 이슈 일정: 이슈를 만들기로 하면 그때 일정에 추가된다.</param>
    private async void CreateJiraIssue(EvalItem item)
    {
        bool isNew = item == null;
        item ??= NewIssueItem();
        var jira = Profile.Current.Jira;
        if (!jira.IsConfigured)
        {
            MessageBox.Show(FindForm(),
                "profile.json 의 \"Jira\" 칸에 주소(BaseUrl)와 프로젝트 키(ProjectKey)를 적고 Kkeujeok 을 다시 켜 주세요.\n" +
                "Jira Cloud 면 Email 에 로그인 이메일도 적습니다.\n\n확인을 누르면 profile.json 을 엽니다.",
                Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            try { System.Diagnostics.Process.Start("notepad.exe", $"\"{Profile.FilePath}\""); } catch { /* 메모장이 없으면 그냥 둔다 */ }
            return;
        }
        if (JiraClient.Token.Length == 0)
        {
            MessageBox.Show(FindForm(),
                $"Jira 토큰이 없습니다. 토큰은 파일에 적지 않고 {JiraClient.TokenVariable} 사용자 환경 변수로 넣습니다.\n\n" +
                "1. 토큰 만들기: Jira Cloud = id.atlassian.com → 보안 → API 토큰 / Server = 프로필 → 개인 액세스 토큰\n" +
                "2. Windows 검색 → '계정의 환경 변수 편집' → 새로 만들기\n" +
                $"   이름 {JiraClient.TokenVariable}, 값 = 만든 토큰\n" +
                "3. 다시 [Jira 이슈 만들기]",
                Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        // 이슈 만들기 칸 (프로젝트 설정) + 사람 칸 후보 (최근 이슈에서)
        _status.Text = "Jira 칸 정보 불러오는 중…";
        List<JiraClient.Field> fields;
        Dictionary<string, List<JiraClient.JiraUser>> users;
        try
        {
            fields = (await JiraClient.CreateFieldsAsync(jira))
                .Where(f => f.Required || jira.ShowFields.Count == 0 || jira.ShowFields.Contains(f.Id))
                .Where(f => !jira.ExtraFields.ContainsKey(f.Id)) // 고정값은 창에 안 보임
                .ToList();
            users = await JiraClient.RecentUsersAsync(jira, fields.Where(f => f.IsUser).Select(f => f.Id));
        }
        catch (Exception ex)
        {
            _status.Text = "Jira 에 연결하지 못했어요";
            MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _status.Text = "";

        // 지난번 값: 같은 업체에서 넣은 값 → 아무 업체에서나 마지막 값
        JsonNode Last(string field)
        {
            string json = JiraPicks.GetValueOrDefault($"{item.Customer}|{field}") ?? JiraPicks.GetValueOrDefault($"*|{field}");
            try { return json == null ? null : JsonNode.Parse(json); } catch { return null; }
        }

        string summary;
        Dictionary<string, JsonNode> values;
        JsonNode description;
        var knownNames = JiraPicks.Where(kv => kv.Key.StartsWith('@')).ToDictionary(kv => kv.Key[1..], kv => kv.Value);
        using (var dialog = new JiraCreateDialog(item, jira, fields, users, Last, knownNames) { TopMost = FindForm()?.TopMost ?? false })
        {
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            summary = dialog.Summary;
            values = dialog.Values;
            description = JiraClient.TableDescription(jira, dialog.DescriptionRows);
            foreach (var (id, name) in dialog.UserNames) JiraPicks["@" + id] = name; // 다음에 이름으로 보이게
        }
        if (isNew)
        {
            // 이슈를 못 만들어도 쓴 내용이 남게 일정부터 추가 (Jira 칸에서 다시 만들기)
            (item.Customer, item.Name) = EvalItem.SplitCustomer(summary);
            RememberCustomer(item.Customer);
            _items.Add(item);
            Changed();
            Reveal(item);
        }

        _status.Text = "Jira 이슈 만드는 중…";
        string key;
        try
        {
            key = await JiraClient.CreateIssueAsync(jira, summary, description, values);
        }
        catch (Exception ex)
        {
            _status.Text = "Jira 이슈를 만들지 못했어요";
            MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        foreach (var (field, value) in values)
        {
            string json = value.ToJsonString();
            JiraPicks[$"{item.Customer}|{field}"] = json;
            JiraPicks[$"*|{field}"] = json;
        }
        item.JiraKey = key;
        // "Jira 이슈 등록" 같은 단계는 끝난 걸로
        foreach (var st in item.Steps.Where(st => st.Name.Contains("jira", StringComparison.OrdinalIgnoreCase)))
            st.Status = StepStatus.Done;
        Changed();
        _status.Text = $"Jira {key} 만들었어요 · 우클릭 → 'Jira {key} 열기'";
    }

    /// <summary>Jira 칸 글자: 키가 있으면 번호(1021), 없으면 "+ 만들기".</summary>
    private static string JiraText(EvalItem item) =>
        item.JiraKey.Length > 0 ? item.JiraKey[(item.JiraKey.LastIndexOf('-') + 1)..] : item.IsIssue ? "+ 만들기" : "+";

    /// <summary>"1021" → "ISSUE-1021", "issue-1021" → "ISSUE-1021", 주소를 붙여넣어도 키만. 비우거나 "+ 만들기" 그대로면 연결 해제.</summary>
    private static string NormalizeKey(string text)
    {
        text = text.Trim();
        var m = System.Text.RegularExpressions.Regex.Match(text, @"([A-Za-z][A-Za-z0-9_]*-\d+)\s*$|/browse/([A-Za-z][A-Za-z0-9_]*-\d+)");
        if (m.Success) return (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).ToUpperInvariant();
        if (text.Length > 0 && text.All(char.IsDigit) && Profile.Current.Jira.ProjectKey.Length > 0)
            return $"{Profile.Current.Jira.ProjectKey.ToUpperInvariant()}-{text}";
        return "";
    }

    /// <summary>Jira 칸 한 번 누르기: 키가 있으면 진행 추가·열기, 없으면 만들기·번호로 연결.</summary>
    private void OnJiraCellClick(object sender, DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0 || e.ColumnIndex < 0 || _grid.Columns[e.ColumnIndex].Name != "Jira") return;
        var cell = _grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
        if (cell.ReadOnly || cell.Value is not string { Length: > 0 }) return;
        var (item, _) = TagOf(_grid.Rows[e.RowIndex]);
        if (item == null) return;

        var menu = new ContextMenuStrip { Renderer = _menu.Renderer, Font = _menu.Font };
        void Item(string text, Action act) => menu.Items.Add(text, null, (_, _) => act()).ForeColor = Theme.Text;
        if (item.JiraKey.Length > 0)
        {
            Item("이슈 보기…", () => ShowJiraIssue(item));
            Item("진행 추가…", () => AddJiraProgress(item));
            Item($"{item.JiraKey} 열기", () => OpenUrl(JiraClient.IssueUrl(Profile.Current.Jira, item.JiraKey)));
            Item("다른 이슈로 바꾸기 (번호 입력)", () => EditJiraCell(cell));
            Item("연결 끊기", () => { item.JiraKey = ""; Changed(); });
        }
        else
        {
            Item("Jira 이슈 만들기…", () => CreateJiraIssue(item));
            Item("이미 있는 이슈 연결 (번호 입력)", () => EditJiraCell(cell));
        }
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        var rect = _grid.GetCellDisplayRectangle(e.ColumnIndex, e.RowIndex, false);
        menu.Show(_grid, new Point(rect.Left, rect.Bottom));
    }

    private void EditJiraCell(DataGridViewCell cell)
    {
        _grid.CurrentCell = cell;
        _grid.BeginEdit(false);
        if (_grid.EditingControl is TextBox tb) { tb.Text = ""; }
    }

    /// <summary>만든 이슈 보기·고치기 (요약·상태·설명 표·댓글).</summary>
    private async void ShowJiraIssue(EvalItem item)
    {
        var jira = Profile.Current.Jira;
        if (!jira.IsConfigured || JiraClient.Token.Length == 0)
        {
            MessageBox.Show(FindForm(), "Jira 설정이나 토큰이 없어요. 'Jira 이슈 만들기'와 같은 설정을 씁니다.",
                            Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        _status.Text = $"Jira {item.JiraKey} 불러오는 중…";
        JiraClient.IssueView issue;
        try { issue = await JiraClient.GetIssueAsync(jira, item.JiraKey); }
        catch (Exception ex)
        {
            _status.Text = $"Jira {item.JiraKey} 를 불러오지 못했어요";
            MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        _status.Text = $"Jira {item.JiraKey} · {issue.Status}";
        using var dialog = new JiraIssueDialog(jira, issue) { TopMost = FindForm()?.TopMost ?? false };
        dialog.ShowDialog(FindForm());
        if (dialog.Result.Length > 0) _status.Text = dialog.Result; // 항목은 바로 저장되므로 닫기로 끝내도 알림
    }

    private async void AddJiraProgress(EvalItem item)
    {
        var jira = Profile.Current.Jira;
        if (!jira.IsConfigured || JiraClient.Token.Length == 0)
        {
            MessageBox.Show(FindForm(), "Jira 설정이나 토큰이 없어요. 'Jira 이슈 만들기'와 같은 설정을 씁니다.",
                            Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        List<string> lines;
        using (var dialog = new JiraProgressDialog(item) { TopMost = FindForm()?.TopMost ?? false })
        {
            if (dialog.ShowDialog(FindForm()) != DialogResult.OK) return;
            lines = dialog.Lines;
        }
        _status.Text = $"Jira {item.JiraKey} 에 붙이는 중…";
        try
        {
            bool inDescription = await JiraClient.AddProgressAsync(jira, item.JiraKey, lines);
            _status.Text = inDescription
                ? $"Jira {item.JiraKey} 진행에 {lines.Count}줄 붙였어요"
                : $"Jira {item.JiraKey} 설명에 '진행' 칸이 없어 댓글로 남겼어요";
        }
        catch (Exception ex)
        {
            _status.Text = "Jira 에 붙이지 못했어요";
            MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle); }
    }

    private void InsertStep(EvalItem item, int index)
    {
        var before = index > 0 ? item.Steps[index - 1] : null;
        var start = before?.End ?? DateTime.Today;
        item.Steps.Insert(index, new EvalStep { Name = $"{index + 1}.새 단계", Owner = before?.Owner ?? "", Start = start, End = start.AddDays(2) });
        Changed();
    }

    /// <summary>앞 단계가 늘어났을 때: 이 단계 다음부터 각 단계 기간은 그대로 두고 앞 단계 끝나는 날 다음 날로 붙인다.</summary>
    private void ChainFrom(EvalItem item, EvalStep step)
    {
        int i = item.Steps.IndexOf(step);
        for (int k = i + 1; k < item.Steps.Count; k++)
        {
            var prev = item.Steps[k - 1];
            var cur = item.Steps[k];
            var length = cur.End - cur.Start;
            cur.Start = prev.End.AddDays(1);
            cur.End = cur.Start + length;
        }
        Changed();
        _status.Text = "다음 단계 날짜를 이어 붙였어요";
    }

    // ───────────────────────── 엑셀 ─────────────────────────

    /// <summary>일정표 열 순서 (Item, 담당자, 단계, 시작, 종료, 현황) 로 탭 구분 복사. 이름은 첫 줄에만.</summary>
    private void CopyForExcel(List<EvalItem> items)
    {
        if (items.Count == 0) return;
        var today = DateTime.Today;
        var b = new StringBuilder();
        foreach (var item in items)
        {
            for (int i = 0; i < item.Steps.Count; i++)
            {
                var s = item.Steps[i];
                b.Append(i == 0 ? item.Name : "").Append('\t')
                 .Append(s.Owner).Append('\t')
                 .Append(s.Name).Append('\t')
                 .Append(s.Start.ToString("yyyy-MM-dd")).Append('\t')
                 .Append(s.End.ToString("yyyy-MM-dd")).Append('\t')
                 .Append(s.StatusText(today)).Append("\r\n");
            }
        }
        try
        {
            Clipboard.SetText(b.ToString());
            _status.Text = "복사했어요 · 엑셀 Item 칸에 붙여 넣으면 6칸(Item~현황)에 들어가요";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _status.Text = "클립보드를 다른 프로그램이 쓰는 중이에요. 다시 눌러 주세요";
        }
    }

    // ───────────────────────── 간트 ─────────────────────────

    /// <summary>
    /// 간트 범위: 가장 이른 날짜(주간 4주 전 / 월간 8주 전까지)가 든 주 일요일부터,
    /// 가장 늦은 날짜나 (주간 3주 / 월간 10주) 뒤 중 늦은 쪽까지.
    /// </summary>
    private void ComputeRange(List<EvalItem> items, List<TaskItem> todos)
    {
        var today = DateTime.Today;
        bool weekly = _settings.ScheduleWeekly;
        var dates = items.SelectMany(i => i.Steps).SelectMany(s => new[] { s.Start, s.End })
                         .Concat(todos.Select(t => t.CreatedAt.Date))
                         .Concat(todos.Where(t => t.DueDate != null).Select(t => t.DueDate.Value.Date)).ToList();
        var first = dates.Count > 0 ? dates.Min() : today;
        var last = dates.Count > 0 ? dates.Max() : today;
        var earliest = today.AddDays(weekly ? -28 : -56);
        if (first < earliest) first = earliest;
        if (first > today) first = today;
        var latest = today.AddDays(weekly ? 21 : 70);
        if (last < latest) last = latest;
        // 창이 넓으면(모니터 전체) 빈 곳 없이 오른쪽 끝까지 채운다
        int frozen = _grid.Columns.GetColumnsWidth(DataGridViewElementStates.Frozen);
        int fit = (_grid.ClientSize.Width - frozen - _grid.Columns["Owner"].Width) / Math.Max(1, DayWidth);
        var startGuess = first.AddDays(-(int)first.DayOfWeek);
        if ((last - startGuess).Days < fit) last = startGuess.AddDays(fit);

        _rangeStart = first.AddDays(-(int)first.DayOfWeek);
        var rangeEnd = last.AddDays(7 - (int)last.DayOfWeek);
        _rangeDays = (rangeEnd - _rangeStart).Days;
        _grid.Columns["Gantt"].Width = Math.Max(_grid.LogicalToDeviceUnits(60), _rangeDays * DayWidth);
    }

    private int DayWidth => _grid.LogicalToDeviceUnits(DayWidthLogical);

    private int XOf(DateTime d, Rectangle cell) => cell.Left + (d.Date - _rangeStart).Days * DayWidth;

    private void ScrollToToday()
    {
        if (!_grid.Visible || _rangeDays == 0) return;
        // 오늘 1주 전이 왼쪽 끝에 오게. 범위 시작이 3주 안쪽이면 스크롤하지 않음 (담당자 칸이 보이게)
        int days = (DateTime.Today.AddDays(_settings.ScheduleWeekly ? -2 : -7) - _rangeStart).Days;
        int x = days < (_settings.ScheduleWeekly ? 3 : 14) ? 0 : _grid.Columns["Owner"].Width + days * DayWidth;
        try { _grid.HorizontalScrollingOffset = x; } catch { /* 스크롤할 만큼 넓지 않음 */ }
        _grid.Invalidate();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated) BeginInvoke(ScrollToToday);
    }

    private void OnCellPainting(object sender, DataGridViewCellPaintingEventArgs e)
    {
        if (e.ColumnIndex < 0 || _grid.Columns[e.ColumnIndex].Name != "Gantt") return;
        var g = e.Graphics;
        var r = e.CellBounds;
        var today = DateTime.Today;

        bool header = e.RowIndex < 0;
        // 가로로 스크롤하면 이 칸의 왼쪽이 고정 칸 밑으로 들어간다: 그 부분은 그리지 않는다
        int frozenRight = _grid.Columns.GetColumnsWidth(DataGridViewElementStates.Frozen);
        int clipLeft = Math.Max(r.Left, frozenRight); // TextRenderer 는 Graphics 클립을 무시하므로 글자는 직접 거른다
        var oldClip = g.Clip;
        g.SetClip(Rectangle.FromLTRB(clipLeft, r.Top, r.Right, r.Bottom), System.Drawing.Drawing2D.CombineMode.Intersect);
        using (var bg = new SolidBrush(header ? Theme.Background : Theme.Surface)) g.FillRectangle(bg, r);

        using var weekPen = new Pen(Theme.Separator);
        using var dayPen = new Pen(Color.FromArgb(0x2E, 0x31, 0x38));
        int half = r.Height / 2;
        bool weekly = _settings.ScheduleWeekly;
        var rangeEnd = _rangeStart.AddDays(_rangeDays);

        if (!header)
        {
            // 지난 날은 어둡게 (남은 구간이 눈에 띄게), 주간 보기에선 주말도 살짝 어둡게
            using var past = new SolidBrush(Color.FromArgb(0x1C, 0x1E, 0x23));
            int px = Math.Min(r.Right, XOf(today, r));
            if (px > r.Left) g.FillRectangle(past, r.Left, r.Top, px - r.Left, r.Height);
            if (weekly)
            {
                using var weekend = new SolidBrush(Color.FromArgb(0x26, 0x28, 0x2E));
                for (var d = _rangeStart; d < rangeEnd; d = d.AddDays(1))
                    if (d >= today && d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                        g.FillRectangle(weekend, XOf(d, r), r.Top, DayWidth, r.Height);
            }
        }

        for (var d = _rangeStart; d < rangeEnd; d = d.AddDays(1))
        {
            bool weekStart = d.DayOfWeek == DayOfWeek.Sunday;
            if (!weekly && !weekStart) continue;
            int x = XOf(d, r);
            g.DrawLine(weekStart ? weekPen : dayPen, x, header ? r.Top + half : r.Top, x, r.Bottom);
            if (!header) continue;

            // 머리줄 아래 칸: 주간 = 날마다 "9 수", 월간 = 주 시작일
            var cell = new Rectangle(x, r.Top + half, (weekly ? 1 : 7) * DayWidth, half);
            if (cell.Left < clipLeft) continue;
            string text = weekly ? $"{d.Day} {"일월화수목금토"[(int)d.DayOfWeek]}" : d.Day.ToString();
            Color color = d == today ? Theme.Danger
                        : weekly && d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ? Color.FromArgb(0x70, 0x74, 0x7E)
                        : Theme.TextDim;
            TextRenderer.DrawText(g, text, Theme.Small, cell, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        if (header)
        {
            // 월 이름: 그 달이 보이는 구간 왼쪽에. 구간이 너무 좁으면(범위 첫 달이 며칠뿐) 생략
            for (var m = new DateTime(_rangeStart.Year, _rangeStart.Month, 1); m < rangeEnd; m = m.AddMonths(1))
            {
                var from = m < _rangeStart ? _rangeStart : m;
                var to = m.AddMonths(1) < rangeEnd ? m.AddMonths(1) : rangeEnd;
                int x = XOf(from, r), w = XOf(to, r) - x;
                if (m >= _rangeStart) g.DrawLine(weekPen, x, r.Top, x, r.Bottom);
                if (x < clipLeft) { w -= clipLeft - x; x = clipLeft; } // 고정 칸에 가린 달은 보이는 곳부터
                if (w < _grid.LogicalToDeviceUnits(40)) continue;
                TextRenderer.DrawText(g, $"{m.Month}월", Theme.Tab, new Rectangle(x + 4, r.Top, w - 4, half), Theme.Text,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }
        }
        if (header) g.DrawLine(weekPen, r.Left, r.Top + half, r.Right, r.Top + half);
        using (var bottom = new Pen(Theme.Separator)) g.DrawLine(bottom, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);

        // 할 일: 추가한 날 → 마감(없으면 오늘, 끝냈으면 끝낸 날) 가는 막대 + 마감 ◆
        if (!header && e.RowIndex < _grid.Rows.Count && _grid.Rows[e.RowIndex].Tag is TaskItem todo)
        {
            int? left = todo.DaysUntilDue(today);
            var from = todo.CreatedAt.Date;
            var to = todo.Done && todo.DoneAt is DateTime doneAt ? doneAt.Date : todo.DueDate?.Date ?? today;
            if (to < from) to = from;
            Color color = todo.Done ? Theme.AccentDim
                        : left < 0 ? Theme.Danger : left <= 2 ? Theme.Warn : Theme.Accent;

            var mode = g.SmoothingMode;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            int cy = r.Top + r.Height / 2, thick = Math.Max(4, r.Height / 5);
            int x1 = XOf(from, r) + 1, x2 = XOf(to.AddDays(1), r) - 1;
            var bar = new Rectangle(x1, cy - thick / 2, Math.Max(3, x2 - x1), thick);
            using (var path = Theme.RoundedRect(bar, thick / 2))
            using (var fill = new SolidBrush(Color.FromArgb(todo.Done ? 110 : 150, color)))
                g.FillPath(fill, path);
            if (todo.DueDate is DateTime due && !todo.Done)
            {
                int cx = XOf(due, r) + DayWidth / 2, k = r.Height / 4;
                using var brush = new SolidBrush(color);
                g.FillPolygon(brush, new[] { new Point(cx, cy - k), new Point(cx + k, cy), new Point(cx, cy + k), new Point(cx - k, cy) });
            }
            g.SmoothingMode = mode;
        }

        if (!header && e.RowIndex < _grid.Rows.Count)
        {
            var (_, step) = TagOf(_grid.Rows[e.RowIndex]);
            if (step != null)
            {
                var (barItem, _) = TagOf(_grid.Rows[e.RowIndex]);
                string status = StateOf(barItem, step, today);
                Color color = !barItem.IsTest && status is "예정" or "진행" ? Color.FromArgb(0x3D, 0xB8, 0x8F)
                            : status == "지남" ? Theme.AccentDim
                            : status switch
                {
                    "완료" => Theme.AccentDim,
                    "지연" => Theme.Danger,
                    "진행" => Theme.Accent,
                    "보류" => Theme.Warn,
                    _ => Color.FromArgb(0x5A, 0x5E, 0x68),
                };
                int x1 = XOf(step.Start, r), x2 = XOf(step.End.AddDays(1), r);
                int pad = r.Height / 4;
                var bar = new Rectangle(x1 + 1, r.Top + pad, Math.Max(3, x2 - x1 - 2), r.Height - pad * 2);
                using var path = Theme.RoundedRect(bar, Math.Min(4, bar.Height / 2));
                using var brush = new SolidBrush(color);
                var mode = g.SmoothingMode;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.FillPath(brush, path);
                g.SmoothingMode = mode;
                var label = Rectangle.FromLTRB(Math.Max(bar.Left, clipLeft) + 4, bar.Top, bar.Right - 4, bar.Bottom);
                if (weekly && label.Width > _grid.LogicalToDeviceUnits(40))
                    TextRenderer.DrawText(g, step.Name, Theme.Small, label, Color.White,
                        TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        // 오늘 선
        int tx = XOf(today, r) + DayWidth / 2;
        if (tx >= r.Left && tx <= r.Right)
        {
            using var todayPen = new Pen(Theme.Danger, Math.Max(1, _grid.LogicalToDeviceUnits(2) / 2));
            g.DrawLine(todayPen, tx, header ? r.Top + half : r.Top, tx, r.Bottom);
        }
        g.Clip = oldClip;
        e.Handled = true;
    }

    public void ApplyTextScale()
    {
        _grid.Font = Theme.Content;
        _grid.RowTemplate.Height = _grid.LogicalToDeviceUnits(Theme.Scaled(30));
        foreach (DataGridViewRow row in _grid.Rows) row.Height = _grid.RowTemplate.Height;
        Rebuild();
    }

    public void FocusInput() => _input.Focus();

    /// <summary>자정이 지나면 현황(지연 등)이 바뀌므로 다시 그린다.</summary>
    public void RefreshToday() => Rebuild();

    protected override void Dispose(bool disposing)
    {
        if (disposing) { _menu.Dispose(); _typeMenu.Dispose(); }
        base.Dispose(disposing);
    }
}
