using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Kkeujeok.Ai;
using Kkeujeok.Model;
using Kkeujeok.Native;
using Kkeujeok.Storage;

namespace Kkeujeok.UI;

/// <summary>
/// 화면 오른쪽에 붙여두는 대시보드 창.
///   상단: 시계/날짜/남은 할 일 + [투명도][오른쪽 자리 고정][항상 위]
///   탭  : 할 일 (진행 중 + 날짜별 완료 기록) / 메모 / 회의록 (녹음 → 받아쓰기 → AI 정리)
/// 단축키: Ctrl+Alt+D (어디서든 창 불러오기), Ctrl+1~3 (탭), Ctrl+R (녹음 시작/끝내기), Ctrl+N (입력칸),
///         Ctrl + +/-/0 또는 Ctrl+휠 (글씨 크기), 메모에서 Ctrl+D (시간) · Ctrl+Enter (구분선)
/// </summary>
internal sealed class MainForm : Form, IMessageFilter
{
    private const int HotkeyId = 0x5D01;
    private const int JiraHotkeyId = 0x5D02; // Ctrl+Alt+J: Jira 이슈 만들기
    private const int DefaultWidth = 360;
    private static readonly double[] OpacitySteps = { 1.0, 0.9, 0.8, 0.7 };

    private readonly DataStore _store;
    private readonly DashData _data;
    private readonly ToolTip _tips = new();
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 600 };
    private readonly System.Windows.Forms.Timer _clockTimer = new() { Interval = 1000 };

    private bool _applyingBounds;
    private Rectangle _dockedBounds;
    private AppBar _appBar;
    private long _lastReserveTick;
    private bool _dockedLeft;
    private bool _userSizing;
    private bool _hotkeyRegistered;
    private bool _jiraHotkeyRegistered;

    // 헤더
    private Label _dateLabel;
    private Button _fontButton;
    private readonly ContextMenuStrip _fontMenu = new() { Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()) };
    private Button _pinButton;
    private Button _dockButton;
    private Button _opacityButton;

    // 탭
    private readonly List<Button> _tabButtons = new();
    private readonly List<Control> _pages = new();
    private int _activeTab;

    // 할 일
    private TextBox _todoInput;
    private Button _todoFold;
    private Panel _todoFooter;
    private TaskListBox _todoList;
    private Label _todoStatus;

    // 메모
    private MemoBox _memoBox;
    private Label _memoStatus;
    private bool _loadingMemo;

    // 회의록
    private readonly MeetingPipeline _pipeline;
    private MeetingsPanel _meetingsPanel;
    private bool _closingAfterRecording;

    // 클립보드
    private ClipboardPanel _clipboardPanel;
    private SchedulePanel _schedulePanel;
    private SplitContainer _mainSplit;
    private Control _tabBar;
    private bool _layoutReady; // 저장된 일정 높이를 적용한 뒤부터 경계선 이동을 저장

    private DateTime _shownDate;

    public MainForm(DataStore store)
    {
        _store = store;
        _data = store.Load();
        _pipeline = new MeetingPipeline(store.DataDir);
        Theme.SetTextScale(_data.Window.TextScale);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = Program.WindowTitle;
        BackColor = Theme.Background;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(280, 420);
        KeyPreview = true;

        var content = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        _pages.Add(BuildTodoPage());
        _pages.Add(BuildMemoPage());
        _pages.Add(BuildMeetingPage());
        _pages.Add(BuildClipboardPage());
        foreach (var page in _pages)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            content.Controls.Add(page);
        }

        // 위: 탭(할 일/메모/회의록/클립), 아래: 일정 (항상 보임, 경계선을 끌어 높이 조절)
        _mainSplit = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BackColor = Theme.Background,
            SplitterWidth = 6,
        };
        _mainSplit.Panel1.BackColor = Theme.Surface;
        _mainSplit.Panel2.BackColor = Theme.Surface;
        _tabBar = BuildTabBar();
        UiFactory.AddDocked(_mainSplit.Panel1, _tabBar, content);
        var schedule = BuildSchedulePage();
        schedule.Dock = DockStyle.Fill;
        _mainSplit.Panel2.Controls.Add(schedule);
        _mainSplit.SplitterMoved += (_, _) =>
        {
            if (!_layoutReady || _mainSplit.Height <= 0 || TodoFolded) return;
            _data.Window.ScheduleShare = Math.Clamp(1.0 - (double)_mainSplit.SplitterDistance / _mainSplit.Height, 0.1, 0.9);
            ScheduleSave();
        };
        _mainSplit.SizeChanged += (_, _) => ApplyScheduleShare();

        UiFactory.AddDocked(this, BuildHeader(), _mainSplit);
        ResumeLayout(false);
        PerformLayout();

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveNow(); };
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        Theme.TextScaleChanged += OnTextScaleChanged;
        Application.AddMessageFilter(this);

        LoadDataIntoUi();
        RestoreWindow();
        SetTodoCollapsed(_data.Window.TodoCollapsed);
        SwitchTab(_data.Window.ActiveTab);
    }

    // ───────────────────────── 화면 구성 ─────────────────────────

    private Control BuildHeader()
    {
        var header = new Panel
        {
            Dock = DockStyle.Top,
            Height = 40,
            BackColor = Theme.Background,
            Padding = new Padding(16, 4, 8, 4),
        };

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
        };
        _opacityButton = UiFactory.IconButton(Glyph.Brightness, Theme.Background, _tips, "투명도", (_, _) => CycleOpacity());
        _dockButton = UiFactory.IconButton(Glyph.DockRight, Theme.Background, _tips, "자리 고정", (_, _) => ToggleReserve());
        _pinButton = UiFactory.IconButton(Glyph.Pin, Theme.Background, _tips, "항상 위", (_, _) => ToggleTopMost());
        var searchButton = UiFactory.IconButton(Glyph.Search, Theme.Background, _tips, "찾기 · 할 일·일정·메모·회의록 (Ctrl+F)", (_, _) => OpenSearch(null));
        _fontButton = UiFactory.IconButton(Glyph.FontSize, Theme.Background, _tips, "글씨 크기",
                                           (_, _) => _fontMenu.Show(_fontButton, 0, _fontButton.Height));
        BuildFontMenu();
        buttons.Controls.AddRange(new Control[] { searchButton, _fontButton, _opacityButton, _dockButton, _pinButton });

        // 한 줄: [마감 요약 ........ 버튼들]  (시계·날짜는 작업표시줄에 있으니 생략)
        _dateLabel = new Label
        {
            Dock = DockStyle.Fill,
            Font = Theme.Small,
            ForeColor = Theme.TextDim,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
        };
        UiFactory.AddDocked(header, buttons, _dateLabel);
        return header;
    }

    private Control BuildTabBar()
    {
        string[] names = { "할 일", "메모", "회의록", "클립" };
        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 38,
            ColumnCount = names.Length,
            RowCount = 1,
            BackColor = Theme.Background,
            Padding = new Padding(6, 0, 6, 0),
            Margin = Padding.Empty,
        };
        bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        for (int i = 0; i < names.Length; i++)
        {
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / names.Length));
            int tabIndex = i;
            var button = new Button
            {
                Text = names[i],
                Dock = DockStyle.Fill,
                Margin = Padding.Empty,
                FlatStyle = FlatStyle.Flat,
                Font = Theme.Tab,
                BackColor = Theme.Background,
                ForeColor = Theme.TextDim,
                Cursor = Cursors.Hand,
                TabStop = false,
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = Theme.Hover;
            button.FlatAppearance.MouseDownBackColor = Theme.Hover;
            button.Click += (_, _) => SwitchTab(tabIndex);
            button.Paint += (_, e) => DrawTabUnderline(e.Graphics, button, tabIndex);
            _tips.SetToolTip(button, $"Ctrl+{i + 1}");
            bar.Controls.Add(button, i, 0);
            _tabButtons.Add(button);
        }
        return bar;
    }

    private void DrawTabUnderline(Graphics g, Button button, int tabIndex)
    {
        if (tabIndex != _activeTab) return;
        int h = LogicalToDeviceUnits(3);
        int inset = LogicalToDeviceUnits(16);
        using var brush = new SolidBrush(Theme.Accent);
        g.FillRectangle(brush, inset, button.Height - h, button.Width - inset * 2, h);
    }

    private Control BuildTodoPage()
    {
        _todoInput = new TextBox();
        _todoInput.KeyDown += (_, e) => OnInputEnter(e, _todoInput, _todoList);

        _todoList = new TaskListBox
        {
            Dock = DockStyle.Fill,
            EmptyText = "할 일이 없습니다.\n아래 일정 입력칸에서 [유형: 할 일]로 추가",
        };
        _todoList.ItemsChanged += (_, _) =>
        {
            SyncSchedule(ScheduleSync.Source.Todos); // 단계에서 온 할 일을 체크했으면 단계도 완료
            RefreshTodoStatus();
            _schedulePanel?.RefreshToday();
            ScheduleSave();
        };

        _todoFold = UiFactory.TextButton("", (_, _) => SetTodoCollapsed(!_data.Window.TodoCollapsed));
        _todoFooter = UiFactory.Footer(out _todoStatus,
            UiFactory.TextButton("월간보고", (_, _) => OpenReport(new MonthlyReport(DateTime.Today))), _todoFold);
        var footer = _todoFooter;
        _tips.SetToolTip(_todoStatus, "체크한 항목은 완료한 날짜별로 아래에 쌓입니다. 날짜 줄을 누르면 펼치기/접기");

        var page = new Panel { BackColor = Theme.Surface };
        // 할 일 입력은 아래 일정 입력칸 하나로 ([유형: 할 일]), 여기는 목록(완료 기록·순서)만
        footer.Dock = DockStyle.Top;
        UiFactory.AddDocked(page, footer, _todoList);
        return page;
    }

    private Control BuildMemoPage()
    {
        _memoBox = new MemoBox { Dock = DockStyle.Fill };
        _memoBox.TextChanged += (_, _) =>
        {
            if (_loadingMemo) return;
            _data.Memo = _memoBox.Text;
            _memoStatus.Text = "편집 중…";
            ScheduleSave();
        };

        var editorArea = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Surface,
            Padding = new Padding(14, 12, 4, 4),
        };
        editorArea.Controls.Add(_memoBox);

        var footer = UiFactory.Footer(out _memoStatus);
        _tips.SetToolTip(_memoStatus, "Ctrl+D : 지금 시각 넣기\n빈 줄에서 스페이스+Enter · ---+Enter · Ctrl+Enter : 구분선");

        var page = new Panel { BackColor = Theme.Surface };
        UiFactory.AddDocked(page, footer, editorArea);
        return page;
    }

    private Control BuildMeetingPage()
    {
        _meetingsPanel = new MeetingsPanel(_data.Meetings, _pipeline, ScheduleSave,
                                           items => _todoList.AddItems(items));
        _meetingsPanel.MicProblemFound += problem => ShowBalloon("회의 녹음", problem);
        return _meetingsPanel;
    }

    private ReportForm _reportForm;

    private void OpenReport(PeriodReport report)
    {
        SaveNow(); // 방금 고친 메모·할 일까지 반영되게
        if (_reportForm == null || _reportForm.IsDisposed)
        {
            _reportForm = new ReportForm(_data, _pipeline.LoadNotes, _store.DataDir, report) { TopMost = TopMost };
            _reportForm.Show(this);
        }
        else
        {
            _reportForm.Open(report);
            _reportForm.Activate();
        }
    }

    /// <summary>창 크기가 바뀌어도 일정 영역 비율을 유지한다.</summary>
    private void ApplyScheduleShare()
    {
        int h = _mainSplit.Height;
        if (h < 100) return;
        bool ready = _layoutReady;
        _layoutReady = false;
        // 할 일 탭에서 목록을 접었으면 탭 줄 + 진행 줄만 남기고 나머지는 일정 표
        int distance = TodoFolded
            ? _tabBar.Height + _todoFooter.Height + 2
            : (int)(h * (1.0 - _data.Window.ScheduleShare));
        try { _mainSplit.SplitterDistance = Math.Clamp(distance, 30, h - 60); }
        catch (InvalidOperationException) { /* 너무 작을 때 */ }
        _layoutReady = ready;
    }

    private Control BuildSchedulePage()
    {
        _schedulePanel = new SchedulePanel(_data.Evaluations, _data.Customers, () => _data.Todos, _data.Window,
                                           () => { SyncSchedule(ScheduleSync.Source.Schedule); ScheduleSave(); },
                                           text =>
                                           {
                                               var (body, due) = DueParser.Parse(text, DateTime.Today); // "… ~12/9" 는 마감으로
                                               _todoList.AddItems(new[] { new TaskItem { Text = body, DueDate = due } });
                                           });
        _schedulePanel.CustomerViewRequested += name => OpenSearch(name);
        _schedulePanel.JiraPicks = _data.JiraPicks;
        _schedulePanel.TodosEdited += () => { _todoList.RefreshView(); RefreshTodoStatus(); };
        return _schedulePanel;
    }

    // ───────────────────────── 찾기 ─────────────────────────

    private SearchForm _searchForm;

    /// <summary>찾기 창. query 가 있으면 바로 찾는다 (업체 모아보기).</summary>
    private void OpenSearch(string query)
    {
        SaveNow();
        if (_searchForm == null || _searchForm.IsDisposed)
        {
            _searchForm = new SearchForm(_data, _pipeline.LoadNotes, OpenHit) { TopMost = TopMost };
            _searchForm.Show(this);
        }
        _searchForm.Activate();
        if (query != null) _searchForm.Search(query);
    }

    /// <summary>찾은 것으로 간다: 할 일·메모는 그 탭에서 줄을 고르고, 일정은 일정표에서, 회의록은 회의록 창.</summary>
    private void OpenHit(SearchHit hit)
    {
        switch (hit.Target)
        {
            case TaskItem t:
                SwitchTab(0);
                _todoList.Reveal(t);
                Activate();
                break;
            case EvalItem e:
                Activate();
                _schedulePanel.Reveal(e);
                break;
            case Meeting m:
                SwitchTab(2);
                _meetingsPanel.OpenNotes(m);
                break;
            case string line:
                SwitchTab(1);
                Activate();
                int at = _memoBox.Text.IndexOf(line, StringComparison.Ordinal);
                if (at >= 0)
                {
                    _memoBox.Select(at, line.Length);
                    _memoBox.ScrollToCaret();
                }
                break;
        }
    }

    // ───────────────────────── 아침 알림 ─────────────────────────

    private NotifyIcon _notifyIcon;

    /// <summary>profile.json 의 BriefingTime 이 지나면 하루 한 번: 마감·지연·오늘 시작하는 일.</summary>
    private void MaybeBrief(DateTime now)
    {
        if (!_layoutReady || Profile.Current.Briefing is not TimeSpan at) return;
        if (_data.Window.LastBriefing?.Date == now.Date || now.TimeOfDay < at) return;
        _data.Window.LastBriefing = now.Date;
        ScheduleSave();

        var (title, text) = Briefing.Build(_data, now.Date);
        if (text.Length > 0) ShowBalloon(title, text);
    }

    /// <summary>윈도우 알림. 누르면 창이 앞으로 나온다.</summary>
    private void ShowBalloon(string title, string text)
    {
        if (_notifyIcon == null)
        {
            _notifyIcon = new NotifyIcon { Icon = Icon, Text = Program.WindowTitle };
            _notifyIcon.BalloonTipClicked += (_, _) => SummonFromHotkey();
            _notifyIcon.Click += (_, _) => SummonFromHotkey();
        }
        _notifyIcon.Visible = true;
        _notifyIcon.ShowBalloonTip(10000, title, text, ToolTipIcon.None);
    }

    private Control BuildClipboardPage()
    {
        _clipboardPanel = new ClipboardPanel(_data.Clips, ScheduleSave, AppendToMemo,
                                             text => _todoList.AddItems(new[] { new TaskItem { Text = text } }));
        return _clipboardPanel;
    }

    /// <summary>메모 맨 끝에 새 줄로 붙인다.</summary>
    private void AppendToMemo(string text)
    {
        string current = _memoBox.Text;
        string prefix = current.Length == 0 || current.EndsWith('\n') ? "" : "\n";
        _memoBox.Select(current.Length, 0);
        _memoBox.SelectedText = prefix + text.Replace("\r\n", "\n");
    }

    // ───────────────────────── 데이터 ↔ 화면 ─────────────────────────

    /// <summary>테스트 단계 ↔ 할 일 맞추기. 할 일 목록이 바뀌면 화면도 갱신.</summary>
    private void SyncSchedule(ScheduleSync.Source source)
    {
        if (!ScheduleSync.Run(_data, source, DateTime.Today)) return;
        _todoList?.RefreshView();
        RefreshTodoStatus();
    }

    private void LoadDataIntoUi()
    {
        ScheduleSync.Run(_data, ScheduleSync.Source.None, DateTime.Today); // 오늘 시작하는 단계는 할 일로
        _todoList.Bind(_data.Todos);
        RefreshTodoStatus();

        _loadingMemo = true;
        _memoBox.LoadText(_data.Memo);
        _loadingMemo = false;
        _memoStatus.Text = "자동 저장 · Ctrl+Enter 구분선";

        UpdateClock();

        if (_store.LoadWarning != null)
            BeginInvoke(() => MessageBox.Show(this, _store.LoadWarning, Program.WindowTitle,
                                              MessageBoxButtons.OK, MessageBoxIcon.Warning));
    }

    private void OnInputEnter(KeyEventArgs e, TextBox input, TaskListBox list)
    {
        if (e.KeyCode != Keys.Enter) return;
        e.SuppressKeyPress = true; // 띵 소리 방지
        string text = input.Text.Trim();
        if (text.Length == 0) return;
        list.AddItem(text);
        input.Clear();
    }

    private void RefreshTodoStatus()
    {
        int left = _todoList.OpenCount;
        int doneToday = _todoList.DoneTodayCount;
        _todoStatus.Text = _data.Todos.Count == 0 ? "" : $"진행 중 {left} · 오늘 완료 {doneToday}";
        _tabButtons[0].Text = left > 0 ? $"할 일 {left}" : "할 일";
        UpdateClock();
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        if (now.Date != _shownDate)
        {
            // 자정이 지나면 "오늘/어제" 묶음과 항목 날짜 표시를 다시 계산
            // (RefreshTodoStatus 가 다시 UpdateClock 을 부르므로 날짜를 먼저 기록해 재귀를 막는다)
            bool firstRun = _shownDate == default;
            _shownDate = now.Date;
            if (!firstRun)
            {
                ScheduleSync.Run(_data, ScheduleSync.Source.None, now.Date); // 새로 시작하는 단계는 할 일로
                _todoList.RefreshView(); RefreshTodoStatus(); _schedulePanel.RefreshToday(); ScheduleSave();
            }
        }
        if (_tabButtons.Count > 2)
        {
            string meetingTab = _meetingsPanel.IsRecording ? "● 녹음 중" : "회의록";
            if (_tabButtons[2].Text != meetingTab) _tabButtons[2].Text = meetingTab;
            _tabButtons[2].ForeColor = _meetingsPanel.IsRecording ? Theme.Danger : _activeTab == 2 ? Theme.Text : Theme.TextDim;
        }
        var open = _data.Todos.Where(t => !t.Done).ToList();
        int overdue = open.Count(t => t.DaysUntilDue(now) < 0);
        int dueToday = open.Count(t => t.DaysUntilDue(now) == 0);

        // 남은 개수는 탭에 이미 보이므로 여기엔 마감 관련만
        var parts = new List<string>();
        if (dueToday > 0) parts.Add($"오늘 마감 {dueToday}");
        if (overdue > 0) parts.Add($"마감 지남 {overdue}");
        _dateLabel.Text = parts.Count > 0 ? string.Join("  ·  ", parts) : "마감 없음";
        _dateLabel.ForeColor = overdue > 0 ? Theme.Danger : dueToday > 0 ? Theme.Warn : Theme.TextDim;
        MaybeBrief(now);
    }

    // ───────────────────────── 저장 ─────────────────────────

    private void ScheduleSave()
    {
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void SaveNow()
    {
        try
        {
            _store.Save(_data);
            if (_memoStatus.Text == "편집 중…") _memoStatus.Text = $"저장됨 {DateTime.Now:HH:mm:ss}";
            if (Text != Program.WindowTitle) Text = Program.WindowTitle;
        }
        catch (Exception ex)
        {
            Text = Program.WindowTitle + " - 저장 실패";
            _memoStatus.Text = "저장 실패: " + ex.Message;
        }
    }

    // ───────────────────────── 탭 / 단축키 ─────────────────────────

    private void SwitchTab(int index)
    {
        _activeTab = Math.Clamp(index, 0, _pages.Count - 1);
        _data.Window.ActiveTab = _activeTab;
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Visible = i == _activeTab;
            _tabButtons[i].ForeColor = i == _activeTab ? Theme.Text : Theme.TextDim;
            _tabButtons[i].Invalidate();
        }
        ApplyScheduleShare(); // 할 일 탭에서 목록을 접어 뒀으면 일정 표를 넓게
        FocusActiveInput();
    }

    private bool TodoFolded => _activeTab == 0 && _data.Window.TodoCollapsed && _tabBar != null && _todoFooter != null;

    /// <summary>할 일 목록 접기/펼치기 (접으면 진행 줄만 보이고 일정 표가 넓어짐).</summary>
    private void SetTodoCollapsed(bool collapsed)
    {
        _data.Window.TodoCollapsed = collapsed;
        _todoList.Visible = !collapsed;
        _todoFold.Text = collapsed ? "목록 ▾" : "접기 ▴";
        _tips.SetToolTip(_todoFold, collapsed ? "할 일 목록 펼치기 (완료 기록 · 순서)" : "할 일 목록 접기");
        ApplyScheduleShare();
        ScheduleSave();
    }

    private void FocusActiveInput()
    {
        Control target = _activeTab switch
        {
            0 => _schedulePanel, // 할 일 입력도 일정 입력칸에서
            1 => _memoBox,
            2 => _meetingsPanel,
            _ => _clipboardPanel,
        };
        if (target == _clipboardPanel) _clipboardPanel.FocusSearch();
        else if (target == _meetingsPanel) _meetingsPanel.FocusList();
        else if (target == _schedulePanel) _schedulePanel.FocusInput();
        else target.Focus();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.D1: SwitchTab(0); return true;
            case Keys.Control | Keys.D2: SwitchTab(1); return true;
            case Keys.Control | Keys.D3: SwitchTab(2); return true;
            case Keys.Control | Keys.D4: SwitchTab(3); return true;
            case Keys.Control | Keys.D5: _schedulePanel.FocusInput(); return true;
            case Keys.Control | Keys.R:
                SwitchTab(2);
                _ = _meetingsPanel.ToggleRecordingAsync();
                return true;
            case Keys.Control | Keys.N: FocusActiveInput(); return true;
            case Keys.Control | Keys.F: OpenSearch(null); return true;
            case Keys.Control | Keys.Oemplus:
            case Keys.Control | Keys.Shift | Keys.Oemplus:
            case Keys.Control | Keys.Add:
                Theme.StepTextScale(+1); return true;
            case Keys.Control | Keys.OemMinus:
            case Keys.Control | Keys.Subtract:
                Theme.StepTextScale(-1); return true;
            case Keys.Control | Keys.D0:
            case Keys.Control | Keys.NumPad0:
                Theme.SetTextScale(1.0); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    // ───────────────────────── 글씨 크기 ─────────────────────────

    private void BuildFontMenu()
    {
        _fontMenu.ForeColor = Theme.Text;
        ((ToolStripMenuItem)_fontMenu.Items.Add("크게", null, (_, _) => Theme.StepTextScale(+1))).ShortcutKeyDisplayString = "Ctrl + +";
        ((ToolStripMenuItem)_fontMenu.Items.Add("작게", null, (_, _) => Theme.StepTextScale(-1))).ShortcutKeyDisplayString = "Ctrl + -";
        ((ToolStripMenuItem)_fontMenu.Items.Add("기본 크기", null, (_, _) => Theme.SetTextScale(1.0))).ShortcutKeyDisplayString = "Ctrl + 0";
        foreach (ToolStripItem item in _fontMenu.Items) item.ForeColor = Theme.Text;
        _fontMenu.Opening += (_, _) => _fontMenu.Items[2].Text = $"기본 크기  (지금 {Theme.TextScale * 100:0}%)";
    }

    private void OnTextScaleChanged()
    {
        _todoList.ApplyTextScale();
        _memoBox.ApplyTextScale();
        _meetingsPanel.ApplyTextScale();
        _clipboardPanel.ApplyTextScale();
        _schedulePanel.ApplyTextScale();
        _data.Window.TextScale = Theme.TextScale;
        UpdateHeaderButtons();
        ScheduleSave();
    }

    /// <summary>창 안 어디서든 Ctrl+휠로 글씨 크기 조절 (RichTextBox 자체 확대 대신).</summary>
    public bool PreFilterMessage(ref Message m)
    {
        const int WM_MOUSEWHEEL = 0x020A;
        if (m.Msg != WM_MOUSEWHEEL || (ModifierKeys & Keys.Control) == 0) return false;
        var target = Control.FromHandle(m.HWnd);
        if (target == null || target.FindForm() != this) return false;
        int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
        Theme.StepTextScale(delta > 0 ? +1 : -1);
        return true;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == HotkeyId)
        {
            SummonFromHotkey();
            return;
        }
        if (m.Msg == NativeMethods.WM_HOTKEY && m.WParam.ToInt32() == JiraHotkeyId)
        {
            // 입력칸으로 포커스를 옮기지 않고 창만 앞으로 (일정 표에서 고른 줄을 그대로 쓴다)
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Show();
            Activate();
            BeginInvoke(_schedulePanel.JiraHotkey);
            return;
        }
        if (_appBar != null && m.Msg == _appBar.CallbackMessage)
        {
            OnAppBarNotify(m.WParam.ToInt32(), m.LParam);
            return;
        }
        if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGING && IsReserved && !_applyingBounds)
            KeepInReservedPlace(ref m);

        base.WndProc(ref m);

        if (m.Msg == NativeMethods.WM_ACTIVATE) _appBar?.NotifyActivated();
        else if (m.Msg == NativeMethods.WM_WINDOWPOSCHANGED) _appBar?.NotifyWindowPosChanged();
    }

    private void SummonFromHotkey()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Show();
        Activate();
        FocusActiveInput();
    }

    // ───────────────────────── 창 위치 / 고정 / 투명도 ─────────────────────────

    private void RestoreWindow()
    {
        var w = _data.Window;
        TopMost = w.TopMost;
        Opacity = w.Opacity;

        int width = w.Width > 0 ? w.Width : LogicalToDeviceUnits(DefaultWidth);
        int height = w.Height > 0 ? w.Height : LogicalToDeviceUnits(720);
        var saved = new Rectangle(w.X, w.Y, width, height);
        SetBoundsSafely(FitOneScreen(saved, w.X != int.MinValue));
        UpdateHeaderButtons(); // 자리 예약은 핸들이 생긴 뒤 OnShown 에서
    }

    /// <summary>
    /// 창이 모니터 한 대 안에만 있게 맞춘다. 가운데가 든 모니터(없으면 주 모니터)에 넣고,
    /// 그 모니터보다 크면 줄인다. 모니터 구성이 바뀌어 저장 위치가 없어졌으면 주 모니터 오른쪽 끝.
    /// </summary>
    private static Rectangle FitOneScreen(Rectangle r, bool hasSaved)
    {
        var center = new Point(r.Left + r.Width / 2, r.Top + r.Height / 2);
        var screen = hasSaved ? Screen.AllScreens.FirstOrDefault(s => s.WorkingArea.Contains(center)) : null;
        if (screen == null)
        {
            var main = Screen.PrimaryScreen.WorkingArea;
            int w0 = Math.Min(r.Width, main.Width);
            return new Rectangle(main.Right - w0, main.Top, w0, main.Height);
        }

        var a = screen.WorkingArea;
        int w = Math.Min(r.Width, a.Width), h = Math.Min(r.Height, a.Height);
        int x = Math.Clamp(r.Left, a.Left, a.Right - w), y = Math.Clamp(r.Top, a.Top, a.Bottom - h);
        return new Rectangle(x, y, w, h);
    }

    private bool IsReserved => _appBar?.IsRegistered == true;

    /// <summary>자리 버튼: 꺼짐 → 가장자리 고정 → 모니터 전체 → 꺼짐.</summary>
    private void ToggleReserve()
    {
        if (IsReserved) { ReleaseReservation(); EnterFill(); }
        else if (_data.Window.Fill) ExitFill();
        else ReserveRight();
    }

    private bool _fillReady; // 시작 직후 크기 복원 중에는 '전체' 해제로 보지 않는다

    /// <summary>모니터 전체 쓰기: 지금 창이 있는 모니터에서 최대화 (작업 표시줄은 남긴다).</summary>
    private void EnterFill()
    {
        _data.Window.Fill = true;
        MaximizeBox = true;
        WindowState = FormWindowState.Maximized;
        _fillReady = true;
        ScheduleSave();
        UpdateHeaderButtons();
    }

    private void ExitFill()
    {
        _data.Window.Fill = false;
        if (WindowState == FormWindowState.Maximized) WindowState = FormWindowState.Normal;
        ScheduleSave();
        UpdateHeaderButtons();
    }

    /// <summary>
    /// 지금 창이 있는 모니터의 오른쪽 끝을 작업 표시줄처럼 예약한다.
    /// 다른 창은 최대화해도 이 자리를 덮지 않고, Kkeujeok 창은 이 자리에서 움직이지 않는다 (폭만 조절 가능).
    /// </summary>
    private void ReserveRight()
    {
        if (!IsHandleCreated) return;
        _appBar ??= new AppBar(Handle);
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;

        _lastReserveTick = Environment.TickCount64;
        _applyingBounds = true;
        try
        {
            _dockedLeft = _appBar.Dock();
            UpdateBounds(); // 실제 픽셀 좌표로 옮겼으니 WinForms 쪽 Bounds 를 다시 읽는다
            _dockedBounds = Bounds;
        }
        finally { _applyingBounds = false; }

        MaximizeBox = false;
        _data.Window.Docked = true;
        RememberBounds();
        UpdateHeaderButtons();
    }

    private void ReleaseReservation()
    {
        _appBar?.Release();
        MaximizeBox = true;
        _data.Window.Docked = false;
        ScheduleSave();
        UpdateHeaderButtons();
    }

    /// <summary>예약 중에는 창을 끌어 옮길 수 없게 위치를 고정한다. 화면 안쪽 테두리로 폭 조절은 허용.</summary>
    private void KeepInReservedPlace(ref Message m)
    {
        var wp = Marshal.PtrToStructure<NativeMethods.WINDOWPOS>(m.LParam);
        const uint noMoveNoSize = NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE;
        if ((wp.flags & noMoveNoSize) == noMoveNoSize) return;
        if (wp.x <= -32000 || WindowState == FormWindowState.Minimized) return; // 최소화는 그대로 둔다

        int width = (wp.flags & NativeMethods.SWP_NOSIZE) != 0 ? Width : wp.cx;
        width = Math.Max(width, MinimumSize.Width);
        wp.x = _dockedLeft ? _dockedBounds.Left : _dockedBounds.Right - width;
        wp.y = _dockedBounds.Top;
        wp.cx = width;
        wp.cy = _dockedBounds.Height;
        wp.flags &= ~noMoveNoSize;
        Marshal.StructureToPtr(wp, m.LParam, false);
    }

    private void OnAppBarNotify(int code, IntPtr lParam)
    {
        switch (code)
        {
            case AppBar.ABN_POSCHANGED:
                // 작업 표시줄 등 다른 예약 영역이 바뀌었다 (방금 우리가 바꾼 거면 무시해서 되먹임을 막는다)
                if (Environment.TickCount64 - _lastReserveTick > 500) BeginInvoke(ReserveRight);
                break;
            case AppBar.ABN_FULLSCREENAPP:
                // 전체 화면 앱(영상, 게임, 발표) 위로는 올라오지 않게
                TopMost = lParam == IntPtr.Zero && _data.Window.TopMost;
                break;
        }
    }

    private void SetBoundsSafely(Rectangle bounds)
    {
        _applyingBounds = true;
        Bounds = bounds;
        _applyingBounds = false;
    }

    protected override void OnResizeBegin(EventArgs e)
    {
        base.OnResizeBegin(e);
        _userSizing = true;
    }

    /// <summary>끌기 말고 다른 이유(시작 직후 크기 복원, DPI 보정 등)로 폭이 바뀌어도 예약 폭을 맞춘다.</summary>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        // 전체 모드에서 제목줄로 '이전 크기로'를 누르면 전체 모드도 끈다
        if (_data.Window.Fill && _fillReady && WindowState == FormWindowState.Normal)
        {
            _data.Window.Fill = false;
            ScheduleSave();
            UpdateHeaderButtons();
        }
        if (IsReserved && !_applyingBounds && !_userSizing && WindowState == FormWindowState.Normal
            && Width != _dockedBounds.Width)
            BeginInvoke(ReserveRight);
    }

    protected override void OnResizeEnd(EventArgs e)
    {
        base.OnResizeEnd(e);
        _userSizing = false;
        if (_applyingBounds || WindowState != FormWindowState.Normal) return;

        if (IsReserved) ReserveRight(); // 폭을 바꿨으면 예약 폭도 맞춘다
        else RememberBounds();
    }

    private void RememberBounds()
    {
        if (WindowState != FormWindowState.Normal) return;
        var w = _data.Window;
        (w.X, w.Y, w.Width, w.Height) = (Left, Top, Width, Height);
        ScheduleSave();
    }

    private void ToggleTopMost()
    {
        TopMost = !TopMost;
        _data.Window.TopMost = TopMost;
        UpdateHeaderButtons();
        ScheduleSave();
    }

    private void CycleOpacity()
    {
        int current = Array.FindIndex(OpacitySteps, v => Math.Abs(v - Opacity) < 0.01);
        Opacity = OpacitySteps[(current + 1) % OpacitySteps.Length];
        _data.Window.Opacity = Opacity;
        UpdateHeaderButtons();
        ScheduleSave();
    }

    private void UpdateHeaderButtons()
    {
        _pinButton.Text = TopMost ? Glyph.Pinned : Glyph.Pin;
        _pinButton.ForeColor = TopMost ? Theme.Accent : Theme.TextDim;
        _tips.SetToolTip(_pinButton, TopMost ? "항상 위: 켜짐" : "항상 위: 꺼짐");

        bool fill = _data.Window.Fill && !IsReserved;
        _dockButton.Text = fill ? Glyph.Fill : Glyph.DockRight;
        _dockButton.ForeColor = IsReserved || fill ? Theme.Accent : Theme.TextDim;
        _tips.SetToolTip(_dockButton,
            IsReserved ? "자리: 가장자리 고정 (누르면 모니터 전체)"
            : fill ? "자리: 모니터 전체 (누르면 끄기)"
            : "자리: 꺼짐 (누르면 지금 모니터 가까운 쪽 끝에 고정)");

        _opacityButton.ForeColor = Opacity < 0.99 ? Theme.Accent : Theme.TextDim;
        _tips.SetToolTip(_opacityButton, $"투명도 {Opacity * 100:0}%  (누를 때마다 변경)");

        _fontButton.ForeColor = Math.Abs(Theme.TextScale - 1.0) > 0.01 ? Theme.Accent : Theme.TextDim;
        _tips.SetToolTip(_fontButton, $"글씨 크기 {Theme.TextScale * 100:0}%  (Ctrl + +/-, Ctrl+휠)");
    }

    private void OnDisplaySettingsChanged(object sender, EventArgs e)
    {
        // 해상도/모니터 구성이 바뀌면 다시 오른쪽에 맞춘다
        if (IsReserved) BeginInvoke(ReserveRight);
        else if (WindowState == FormWindowState.Normal)
            BeginInvoke(() => { SetBoundsSafely(FitOneScreen(Bounds, true)); RememberBounds(); });
    }

    // ───────────────────────── 생명주기 ─────────────────────────

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
        _hotkeyRegistered = NativeMethods.RegisterHotKey(Handle, HotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.D);
        _jiraHotkeyRegistered = NativeMethods.RegisterHotKey(Handle, JiraHotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.J);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_data.Window.Docked) ReserveRight(); // 핸들이 생긴 뒤라 테두리 보정이 정확해진다
        else if (_data.Window.Fill) EnterFill();
        ApplyScheduleShare();
        _layoutReady = true;
        if (!_hotkeyRegistered)
            _tips.SetToolTip(_dateLabel, "Ctrl+Alt+D 단축키를 다른 프로그램이 쓰고 있어 등록하지 못했습니다");
        FocusActiveInput();
    }

    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        // 녹음 중이면 파일을 제대로 닫은 뒤에 종료 (닫힘 이벤트가 UI 스레드로 오므로 여기서 기다릴 수 없다)
        if (_meetingsPanel.IsRecording && !_closingAfterRecording)
        {
            e.Cancel = true;
            var answer = MessageBox.Show(this, "녹음 중입니다. 녹음을 끝내고 닫을까요?\n(받아쓰기와 회의록 정리는 다음 실행 때 이어서 합니다)",
                                         Program.WindowTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            _closingAfterRecording = true;
            await _meetingsPanel.StopRecordingAsync();
            Close();
            return;
        }

        RememberBounds();
        _saveTimer.Stop();
        SaveNow();
        base.OnFormClosing(e);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        if (_hotkeyRegistered) NativeMethods.UnregisterHotKey(Handle, HotkeyId);
        if (_jiraHotkeyRegistered) NativeMethods.UnregisterHotKey(Handle, JiraHotkeyId);
        _appBar?.Release();
        base.OnHandleDestroyed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            Theme.TextScaleChanged -= OnTextScaleChanged;
            Application.RemoveMessageFilter(this);
            _fontMenu.Dispose();
            _saveTimer.Dispose();
            _clockTimer.Dispose();
            _notifyIcon?.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
