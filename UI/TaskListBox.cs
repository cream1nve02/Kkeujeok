using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Globalization;
using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>
/// 날짜별로 정리된 할 일 목록.
///
///   진행 중 (3)                  ← 미완료: 내가 정한 순서, 오른쪽에 추가한 날
///    ☐ 보고서 제출       12/5 · 3일 전
///   ▼ 오늘 · 12월 8일 (화)  완료 2   ← 완료: 완료한 날짜별, 최근 날짜가 위
///    ☑ 전원 확인              14:30
///   ▶ 어제 · 12월 7일 (월)  완료 4   ← 오늘 외의 날짜는 접혀 있음 (클릭해서 펼침)
///
///   클릭(체크박스)/Space : 완료 전환     더블클릭/F2 : 편집
///   Del : 삭제   Ctrl+Z : 삭제 취소     Alt+↑↓ : 진행 중 순서 이동   Ctrl+C : 복사
///   Ctrl+D : 마감일 달력     입력 끝에 "~금", "~12/15" : 마감일 (DueParser)
/// 바인딩된 List&lt;TaskItem&gt; 을 직접 수정하고, 바뀌면 ItemsChanged 를 올린다.
/// </summary>
internal sealed class TaskListBox : ListBox
{
    // 화면의 한 줄: 날짜/섹션 머리줄 또는 할 일 항목
    private abstract class Row { }

    private sealed class TaskRow : Row
    {
        public TaskRow(TaskItem item) => Item = item;
        public TaskItem Item { get; }
        public override string ToString() => Item.Text;
    }

    private sealed class HeaderRow : Row
    {
        public HeaderRow(DateTime? day, string title, string count)
        {
            Day = day;
            Title = title;
            Count = count;
        }
        /// <summary>null 이면 "진행 중" 섹션 (접을 수 없음).</summary>
        public DateTime? Day { get; }
        public string Title { get; }
        public string Count { get; }
        public override string ToString() => Title;
    }

    private const TextFormatFlags TextFlags =
        TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.TextBoxControl;
    private static readonly CultureInfo Korean = new("ko-KR");

    private List<TaskItem> _items = new();
    private List<Row> _rows = new();

    /// <summary>기본 상태(오늘만 펼침)에서 사용자가 뒤집은 날짜들.</summary>
    private readonly HashSet<DateTime> _toggledDays = new();

    private int _hoverIndex = -1;
    private int _lastWidth;
    private Font _strikeFont;

    private TextBox _editor;
    private TaskItem _editItem;

    private TaskItem _lastRemovedItem;
    private int _lastRemovedIndex;

    public event EventHandler ItemsChanged;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string EmptyText { get; set; } = "";

    public int OpenCount => _items.Count(t => !t.Done);
    public int DoneTodayCount => _items.Count(t => t.Done && t.DoneDay == DateTime.Today);

    private int PadX => LogicalToDeviceUnits(10);
    private int PadY => LogicalToDeviceUnits(8);
    private int CheckSize => LogicalToDeviceUnits(Theme.Scaled(16));
    private int TextLeft => LogicalToDeviceUnits(22 + Theme.Scaled(16));
    private int MetaGap => LogicalToDeviceUnits(8);

    public TaskListBox()
    {
        DrawMode = DrawMode.OwnerDrawVariable;
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Content;
        _strikeFont = new Font(Font, FontStyle.Strikeout);
        ContextMenuStrip = BuildContextMenu();
        Theme.UseDarkScrollBars(this);
    }

    // ───────────────────────── 데이터 조작 ─────────────────────────

    public void Bind(List<TaskItem> items)
    {
        CancelEdit();
        _items = items;
        _lastRemovedItem = null;
        Rebuild();
    }

    /// <summary>날짜가 바뀌었을 때(자정) "오늘/어제" 표시를 다시 계산.</summary>
    public void RefreshView()
    {
        if (_editor == null) Rebuild();
    }

    /// <summary>입력 끝의 "~금", "~12/15" 같은 표기는 마감일로 읽는다 (DueParser).</summary>
    public void AddItem(string input)
    {
        var (text, due) = DueParser.Parse(input, DateTime.Today);
        var item = new TaskItem { Text = text, DueDate = due };
        _items.Add(item); // 진행 중 목록의 맨 아래
        Rebuild();
        ScrollIntoView(RowIndexOf(item));
        RaiseChanged();
    }

    /// <summary>이미 만들어진 항목들을 진행 중 목록 끝에 추가 (회의록의 할 일 보내기).</summary>
    public void AddItems(IEnumerable<TaskItem> items)
    {
        var added = items.ToList();
        if (added.Count == 0) return;
        _items.AddRange(added);
        Rebuild();
        ScrollIntoView(RowIndexOf(added[^1]));
        RaiseChanged();
    }

    private void Toggle(TaskItem item, bool keepSelection)
    {
        int selected = SelectedIndex;
        item.Done = !item.Done;
        item.DoneAt = item.Done ? DateTime.Now : null;

        if (!item.Done)
        {
            // 다시 열린 항목은 진행 중 목록 맨 아래로
            _items.Remove(item);
            _items.Add(item);
        }
        Rebuild();
        // 키보드(Space)로 체크할 땐 같은 줄에 선택을 남겨서 연달아 처리할 수 있게 한다
        if (keepSelection && Items.Count > 0) SelectedIndex = Math.Min(selected, Items.Count - 1);
        RaiseChanged();
    }

    private void Remove(TaskItem item)
    {
        int selected = SelectedIndex;
        _lastRemovedItem = item;
        _lastRemovedIndex = _items.IndexOf(item);
        _items.Remove(item);
        Rebuild();
        if (Items.Count > 0) SelectedIndex = Math.Min(selected, Items.Count - 1);
        RaiseChanged();
    }

    private void UndoRemove()
    {
        if (_lastRemovedItem == null) return;
        var item = _lastRemovedItem;
        _lastRemovedItem = null;
        _items.Insert(Math.Clamp(_lastRemovedIndex, 0, _items.Count), item);
        if (item.Done) _toggledDays.Add(item.DoneDay); // 접힌 날짜였어도 보이게
        Rebuild();
        SelectItem(item);
        RaiseChanged();
    }

    /// <summary>진행 중 항목끼리만 순서를 바꾼다.</summary>
    private void MoveItem(TaskItem item, int delta)
    {
        if (item.Done) return;
        int from = _items.IndexOf(item);
        int to = from + delta;
        while (to >= 0 && to < _items.Count && _items[to].Done) to += delta;
        if (to < 0 || to >= _items.Count) return;

        (_items[from], _items[to]) = (_items[to], _items[from]);
        Rebuild();
        SelectItem(item);
        RaiseChanged();
    }

    private void ToggleDay(DateTime day)
    {
        if (!_toggledDays.Remove(day)) _toggledDays.Add(day);
        int selected = SelectedIndex;
        Rebuild();
        if (selected >= 0 && selected < Items.Count) SelectedIndex = selected;
    }

    private bool IsExpanded(DateTime day) => (day == DateTime.Today) ^ _toggledDays.Contains(day);

    private void CopyText(TaskItem item) => Clipboard.SetText(item.Text);

    private void RaiseChanged() => ItemsChanged?.Invoke(this, EventArgs.Empty);

    // ───────────────────────── 화면 줄 구성 ─────────────────────────

    private List<Row> BuildRows()
    {
        var rows = new List<Row>();
        if (_items.Count == 0) return rows;

        var open = _items.Where(t => !t.Done).ToList();
        rows.Add(new HeaderRow(null, "진행 중", open.Count.ToString()));
        rows.AddRange(open.Select(t => new TaskRow(t)));

        var days = _items.Where(t => t.Done)
                         .GroupBy(t => t.DoneDay)
                         .OrderByDescending(g => g.Key);
        foreach (var day in days)
        {
            rows.Add(new HeaderRow(day.Key, DayTitle(day.Key), $"완료 {day.Count()}"));
            if (IsExpanded(day.Key))
                rows.AddRange(day.OrderByDescending(t => t.DoneAt ?? t.CreatedAt).Select(t => new TaskRow(t)));
        }
        return rows;
    }

    private static string DayTitle(DateTime day)
    {
        string format = day.Year == DateTime.Today.Year ? "M월 d일 (ddd)" : "yyyy년 M월 d일 (ddd)";
        string date = day.ToString(format, Korean);
        int daysAgo = (DateTime.Today - day).Days;
        return daysAgo switch
        {
            0 => "오늘 · " + date,
            1 => "어제 · " + date,
            _ => date,
        };
    }

    /// <summary>
    /// 항목 오른쪽의 작은 글씨.
    ///   진행 중 + 마감 있음 : "D-3 · 금" / "내일 마감" / "오늘 마감" / "2일 지남"
    ///   진행 중 + 마감 없음 : 추가한 날 "오늘" / "어제" / "12/5 · 3일 전"
    ///   완료               : 완료 시각 "14:30", 마감보다 늦었으면 "14:30 · 2일 늦음"
    /// </summary>
    private static string MetaText(TaskItem item)
    {
        if (item.Done)
        {
            string time = item.DoneAt?.ToString("HH:mm") ?? "";
            return item.DaysLate > 0 ? $"{time} · {item.DaysLate}일 늦음" : time;
        }

        if (item.DaysUntilDue(DateTime.Today) is int left)
        {
            var due = item.DueDate.Value;
            return left switch
            {
                < 0 => $"{-left}일 지남",
                0 => "오늘 마감",
                1 => "내일 마감",
                < 7 => $"D-{left} · {due.ToString("ddd", Korean)}",
                _ => $"D-{left} · {due:M'/'d}",
            };
        }

        int daysAgo = (DateTime.Today - item.CreatedAt.Date).Days;
        return daysAgo switch
        {
            <= 0 => "오늘",
            1 => "어제",
            _ => $"{item.CreatedAt:M'/'d} · {daysAgo}일 전", // '/' 를 따옴표로: 한국어 날짜 구분자 '-' 로 바뀌지 않게
        };
    }

    private static Color MetaColor(TaskItem item)
    {
        if (item.Done) return item.DaysLate > 0 ? Theme.Warn : Theme.TextDim;

        if (item.DaysUntilDue(DateTime.Today) is int left)
        {
            return left switch
            {
                < 0 => Theme.Danger,   // 마감 지남
                <= 1 => Theme.Warn,    // 오늘/내일 마감
                _ => Theme.Accent,     // 마감 있음
            };
        }
        // 마감 없이 3일 이상 묵은 항목
        return (DateTime.Today - item.CreatedAt.Date).Days >= 3 ? Theme.Warn : Theme.TextDim;
    }

    // ── 마감일 지정/해제 (우클릭 메뉴) ──

    private void PickDueDate(TaskItem item)
    {
        // 해당 항목 바로 아래에 띄운다 (키보드로 열어도 마우스 위치와 무관하게)
        int row = RowIndexOf(item);
        Point anchor = row >= 0 ? PointToScreen(new Point(TextLeft, GetItemRectangle(row).Bottom)) : Cursor.Position;
        var picked = DueDatePicker.Show(this, item.DueDate ?? DateTime.Today, anchor);
        if (picked == null) return;
        item.DueDate = picked.Value.Date;
        Rebuild();
        SelectItem(item);
        RaiseChanged();
    }

    // ── 완료 날짜 고치기 (체크를 늦게 누른 경우) ──

    /// <summary>완료 날짜만 바꾼다 (시각은 그대로). 오늘보다 뒤로는 못 간다.</summary>
    private void SetDoneDay(TaskItem item, DateTime day)
    {
        if (!item.Done) return;
        day = day.Date > DateTime.Today ? DateTime.Today : day.Date;
        var time = (item.DoneAt ?? DateTime.Now).TimeOfDay;
        item.DoneAt = day + time;
        Rebuild();
        SelectItem(item);
        RaiseChanged();
    }

    private void PickDoneDay(TaskItem item)
    {
        int row = RowIndexOf(item);
        Point anchor = row >= 0 ? PointToScreen(new Point(TextLeft, GetItemRectangle(row).Bottom)) : Cursor.Position;
        var picked = DueDatePicker.Show(this, item.DoneDay, anchor);
        if (picked != null) SetDoneDay(item, picked.Value);
    }

    private void ClearDueDate(TaskItem item)
    {
        if (item.DueDate == null) return;
        item.DueDate = null;
        Rebuild();
        SelectItem(item);
        RaiseChanged();
    }

    private void Rebuild()
    {
        int top = TopIndex;
        _rows = BuildRows();
        BeginUpdate();
        Items.Clear();
        Items.AddRange(_rows.ToArray());
        if (Items.Count > 0) TopIndex = Math.Min(top, Items.Count - 1);
        EndUpdate();
        _hoverIndex = -1;
        Invalidate();
    }

    private Row RowAt(int index) => index >= 0 && index < _rows.Count ? _rows[index] : null;

    private TaskItem SelectedTask => (RowAt(SelectedIndex) as TaskRow)?.Item;

    private int RowIndexOf(TaskItem item) => _rows.FindIndex(r => r is TaskRow t && t.Item == item);

    private void SelectItem(TaskItem item)
    {
        int index = RowIndexOf(item);
        if (index >= 0) SelectedIndex = index;
    }

    /// <summary>찾기 창에서 고른 할 일: 접힌 날짜면 펼치고 그 줄을 고른다.</summary>
    public void Reveal(TaskItem item)
    {
        if (item.Done && !IsExpanded(item.DoneDay)) ToggleDay(item.DoneDay);
        int index = RowIndexOf(item);
        if (index < 0) return;
        SelectedIndex = index;
        ScrollIntoView(index);
        Focus();
    }

    private void ScrollIntoView(int index)
    {
        if (index < 0 || index >= Items.Count) return;
        var rect = GetItemRectangle(index);
        if (rect.Top < 0 || rect.Bottom > ClientSize.Height) TopIndex = index;
    }

    // ───────────────────────── 인라인 편집 ─────────────────────────

    private void BeginEdit(TaskItem item)
    {
        CommitEdit();
        int index = RowIndexOf(item);
        if (index < 0) return;

        var rect = GetItemRectangle(index);
        _editItem = item;
        _editor = new TextBox
        {
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Theme.Input,
            ForeColor = Theme.Text,
            Font = Font,
            Text = item.Text,
        };
        int left = rect.Left + TextLeft - LogicalToDeviceUnits(4);
        _editor.SetBounds(left, rect.Top + LogicalToDeviceUnits(3), rect.Right - PadX - left, 0,
                          BoundsSpecified.Location | BoundsSpecified.Width);
        _editor.KeyDown += Editor_KeyDown;
        _editor.LostFocus += (_, _) => CommitEdit();

        Controls.Add(_editor);
        _editor.Focus();
        _editor.SelectAll();
    }

    private void Editor_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Enter)
        {
            e.SuppressKeyPress = true;
            CommitEdit();
            Focus();
        }
        else if (e.KeyCode == Keys.Escape)
        {
            e.SuppressKeyPress = true;
            CancelEdit();
            Focus();
        }
    }

    private void CommitEdit() => EndEdit(apply: true);
    private void CancelEdit() => EndEdit(apply: false);

    private void EndEdit(bool apply)
    {
        if (_editor == null) return;

        // 먼저 필드를 비워서, 제거 중 발생하는 LostFocus 재진입을 막는다
        var editor = _editor;
        var item = _editItem;
        _editor = null;
        _editItem = null;

        var (text, due) = DueParser.Parse(editor.Text, DateTime.Today);
        Controls.Remove(editor);
        if (IsHandleCreated) BeginInvoke(editor.Dispose); else editor.Dispose();

        bool changed = text != item.Text || (due != null && due != item.DueDate);
        if (apply && _items.Contains(item) && text.Length > 0 && changed)
        {
            item.Text = text;
            if (due != null) item.DueDate = due; // 편집 중 "~날짜" 를 붙이면 마감일도 바뀜
            Rebuild();
            SelectItem(item);
            RaiseChanged();
        }
    }

    // ───────────────────────── 그리기 ─────────────────────────

    private int TextWidth(TaskItem item)
    {
        int meta = TextRenderer.MeasureText(MetaText(item), Theme.ContentSmall).Width;
        return Math.Max(LogicalToDeviceUnits(40), ClientSize.Width - TextLeft - PadX - meta - MetaGap);
    }

    protected override void OnMeasureItem(MeasureItemEventArgs e)
    {
        switch (RowAt(e.Index))
        {
            case HeaderRow header:
                e.ItemHeight = LogicalToDeviceUnits(Theme.Scaled(header.Day == null ? 30 : 38));
                break;
            case TaskRow row:
                string text = row.Item.Text.Length == 0 ? " " : row.Item.Text;
                var size = TextRenderer.MeasureText(text, Font, new Size(TextWidth(row.Item), int.MaxValue), TextFlags);
                e.ItemHeight = Math.Clamp(size.Height + PadY * 2, LogicalToDeviceUnits(Theme.Scaled(34)), 255);
                break;
        }
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        var row = RowAt(e.Index);
        if (row == null) return;

        bool selected = (e.State & DrawItemState.Selected) != 0;
        Color background = selected ? Theme.Selected
                         : e.Index == _hoverIndex ? Theme.Hover
                         : BackColor;
        using (var brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, e.Bounds);

        if (row is HeaderRow header) DrawHeader(e.Graphics, e.Bounds, header);
        else DrawTask(e.Graphics, e.Bounds, ((TaskRow)row).Item);
    }

    private void DrawHeader(Graphics g, Rectangle b, HeaderRow header)
    {
        // 머리줄 글자는 줄의 아래쪽에 붙인다 (위쪽 여백 = 날짜 묶음 사이 간격)
        int lineHeight = LogicalToDeviceUnits(Theme.Scaled(24));
        var line = new Rectangle(b.Left + PadX, b.Bottom - lineHeight - LogicalToDeviceUnits(2), b.Width - PadX * 2, lineHeight);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;

        int titleLeft = line.Left;
        if (header.Day is DateTime day)
        {
            string chevron = IsExpanded(day) ? "" : ""; // ChevronDown / ChevronRight
            var chevronRect = new Rectangle(line.Left, line.Top, LogicalToDeviceUnits(Theme.Scaled(16)), line.Height);
            TextRenderer.DrawText(g, chevron, Theme.ContentIcon, chevronRect, Theme.TextDim, flags | TextFormatFlags.HorizontalCenter);
            titleLeft += LogicalToDeviceUnits(Theme.Scaled(20));
        }

        var countRect = new Rectangle(line.Left, line.Top, line.Width, line.Height);
        TextRenderer.DrawText(g, header.Count, Theme.ContentSmall, countRect, Theme.TextDim, flags | TextFormatFlags.Right);

        int countWidth = TextRenderer.MeasureText(header.Count, Theme.ContentSmall).Width;
        var titleRect = new Rectangle(titleLeft, line.Top, line.Right - titleLeft - countWidth - MetaGap, line.Height);
        Color titleColor = header.Day == DateTime.Today || header.Day == null ? Theme.Text : Theme.TextDim;
        TextRenderer.DrawText(g, header.Title, Theme.ContentHeading, titleRect, titleColor, flags);

        using var pen = new Pen(Theme.Separator);
        g.DrawLine(pen, b.Left + PadX, b.Bottom - 1, b.Right - PadX, b.Bottom - 1);
    }

    private void DrawTask(Graphics g, Rectangle b, TaskItem item)
    {
        using (var pen = new Pen(Theme.Separator))
            g.DrawLine(pen, b.Left + TextLeft, b.Bottom - 1, b.Right - PadX, b.Bottom - 1);

        var box = new Rectangle(b.Left + PadX + LogicalToDeviceUnits(2), b.Top + PadY + LogicalToDeviceUnits(2), CheckSize, CheckSize);
        DrawCheckBox(g, box, item.Done);

        int textWidth = TextWidth(item);
        var textRect = new Rectangle(b.Left + TextLeft, b.Top + PadY, textWidth, b.Height - PadY);
        TextRenderer.DrawText(g, item.Text, item.Done ? _strikeFont : Font, textRect,
                              item.Done ? Theme.TextDim : ForeColor, TextFlags);

        // 오른쪽 위: 추가한 날 / 완료 시각 (첫 줄 글자와 높이를 맞춤)
        int firstLine = TextRenderer.MeasureText("가", Font).Height;
        var metaRect = new Rectangle(b.Left + TextLeft + textWidth + MetaGap, b.Top + PadY,
                                     b.Right - PadX - (b.Left + TextLeft + textWidth + MetaGap), firstLine);
        TextRenderer.DrawText(g, MetaText(item), Theme.ContentSmall, metaRect, MetaColor(item),
                              TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private void DrawCheckBox(Graphics g, Rectangle r, bool done)
    {
        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.RoundedRect(r, LogicalToDeviceUnits(4));

        if (done)
        {
            using var fill = new SolidBrush(Theme.AccentDim);
            g.FillPath(fill, path);
            using var pen = new Pen(Color.White, LogicalToDeviceUnits(2))
            {
                StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round,
            };
            g.DrawLines(pen, new[]
            {
                new PointF(r.Left + r.Width * 0.26f, r.Top + r.Height * 0.52f),
                new PointF(r.Left + r.Width * 0.44f, r.Top + r.Height * 0.70f),
                new PointF(r.Left + r.Width * 0.76f, r.Top + r.Height * 0.32f),
            });
        }
        else
        {
            using var pen = new Pen(Theme.CheckBorder, LogicalToDeviceUnits(1) * 1.5f);
            g.DrawPath(pen, path);
        }
        g.SmoothingMode = oldMode;
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);

        // 항목이 없으면 ListBox 는 DrawItem 을 부르지 않으므로 안내 문구를 직접 그린다
        if (m.Msg == NativeMethods.WM_PAINT && Items.Count == 0 && EmptyText.Length > 0)
        {
            using var g = CreateGraphics();
            var rect = new Rectangle(PadX, LogicalToDeviceUnits(28), ClientSize.Width - PadX * 2, LogicalToDeviceUnits(60));
            TextRenderer.DrawText(g, EmptyText, Theme.Small, rect, Theme.TextDim,
                                  TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak);
        }
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        if (Width == _lastWidth) return;
        _lastWidth = Width;
        CommitEdit();
        Rebuild(); // 폭이 바뀌면 줄바꿈 높이를 다시 잰다
    }

    /// <summary>본문 글씨 배율이 바뀐 뒤: 글꼴을 다시 받고 줄 높이를 다시 잰다.</summary>
    public void ApplyTextScale()
    {
        CommitEdit();
        Font = Theme.Content;
        Rebuild();
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        _strikeFont?.Dispose();
        _strikeFont = new Font(Font, FontStyle.Strikeout);
    }

    // ───────────────────────── 입력 ─────────────────────────

    private int HitRow(Point p)
    {
        // 빈 목록에서는 IndexFromPoint 가 -1 이 아니라 65535(네이티브 LB_ITEMFROMPOINT 하위 워드)를
        // 돌려주므로 범위를 직접 확인해야 한다.
        int index = IndexFromPoint(p);
        if (index < 0 || index >= Items.Count) return -1;
        return GetItemRectangle(index).Contains(p) ? index : -1;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        CommitEdit();
        int index = HitRow(e.Location);
        var row = RowAt(index);

        if (row != null && e.Button == MouseButtons.Right)
        {
            SelectedIndex = index;
        }
        else if (row is HeaderRow { Day: DateTime day } && e.Button == MouseButtons.Left)
        {
            if (e.Clicks == 1) ToggleDay(day);
            return;
        }
        else if (row is TaskRow task && e.Button == MouseButtons.Left && e.X < TextLeft)
        {
            // 더블클릭의 두 번째 클릭은 무시 → 체크박스 빠르게 두 번 눌러도 한 번만 전환
            if (e.Clicks == 1) Toggle(task.Item, keepSelection: false);
            return;
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (RowAt(HitRow(e.Location)) is TaskRow task && e.X >= TextLeft) BeginEdit(task.Item);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = HitRow(e.Location);
        var row = RowAt(index);
        bool clickable = row is HeaderRow { Day: not null } || (row is TaskRow && e.X < TextLeft);
        Cursor = clickable ? Cursors.Hand : Cursors.Default;
        if (index == _hoverIndex) return;

        InvalidateRow(_hoverIndex);
        _hoverIndex = index;
        InvalidateRow(_hoverIndex);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        InvalidateRow(_hoverIndex);
        _hoverIndex = -1;
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        CommitEdit();
        base.OnMouseWheel(e);
    }

    private void InvalidateRow(int index)
    {
        if (index >= 0 && index < Items.Count) Invalidate(GetItemRectangle(index));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_editor != null || e.Handled) return;

        if (e.Control && e.KeyCode == Keys.Z)
        {
            UndoRemove();
            e.SuppressKeyPress = true;
            return;
        }

        // 키보드로 우클릭 메뉴 열기 (메뉴 키 / Shift+F10) — 선택된 줄 옆에 띄운다
        if (e.KeyCode == Keys.Apps || (e.Shift && e.KeyCode == Keys.F10))
        {
            var rect = SelectedIndex >= 0 ? GetItemRectangle(SelectedIndex) : new Rectangle(0, 0, 0, 0);
            ContextMenuStrip.Show(this, new Point(TextLeft, rect.Bottom));
            e.SuppressKeyPress = true;
            return;
        }

        bool handled = false;
        if (RowAt(SelectedIndex) is HeaderRow { Day: DateTime day } && e.KeyCode is Keys.Space or Keys.Enter)
        {
            ToggleDay(day);
            handled = true;
        }
        else if (SelectedTask is TaskItem item)
        {
            handled = true;
            switch (e.KeyCode)
            {
                case Keys.Space: Toggle(item, keepSelection: true); break;
                case Keys.Delete: Remove(item); break;
                case Keys.F2: BeginEdit(item); break;
                case Keys.C when e.Control: CopyText(item); break;
                case Keys.D when e.Control && !item.Done: PickDueDate(item); break;
                case Keys.Up when e.Alt: MoveItem(item, -1); break;
                case Keys.Down when e.Alt: MoveItem(item, +1); break;
                default: handled = false; break;
            }
        }
        if (handled) e.SuppressKeyPress = true;
    }

    private ContextMenuStrip BuildContextMenu()
    {
        var menu = new ContextMenuStrip
        {
            Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors()),
            BackColor = Theme.Input,
            ForeColor = Theme.Text,
            Font = Theme.Small,
            ShowImageMargin = false,
        };

        ToolStripMenuItem Add(string text, string keys, Action<TaskItem> action)
        {
            var item = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keys, ForeColor = Theme.Text };
            item.Click += (_, _) => { if (SelectedTask is TaskItem t) action(t); };
            menu.Items.Add(item);
            return item;
        }

        var edit = Add("편집", "F2", BeginEdit);
        var toggle = Add("완료 전환", "Space", t => Toggle(t, keepSelection: false));
        var up = Add("위로", "Alt+↑", t => MoveItem(t, -1));
        var down = Add("아래로", "Alt+↓", t => MoveItem(t, +1));
        var copy = Add("텍스트 복사", "Ctrl+C", CopyText);
        menu.Items.Add(new ToolStripSeparator());
        var setDue = Add("마감일 정하기…", "Ctrl+D", PickDueDate);
        var clearDue = Add("마감일 지우기", "", ClearDueDate);
        var onTime = Add("마감일에 끝낸 걸로", "", t => { if (t.DueDate is DateTime due) SetDoneDay(t, due); });
        var doneDay = Add("완료 날짜 바꾸기…", "", PickDoneDay);
        menu.Items.Add(new ToolStripSeparator());
        var delete = Add("삭제", "Del", Remove);
        var undo = new ToolStripMenuItem("삭제 취소") { ShortcutKeyDisplayString = "Ctrl+Z", ForeColor = Theme.Text };
        undo.Click += (_, _) => UndoRemove();
        menu.Items.Add(undo);

        menu.Opening += (_, e) =>
        {
            var task = SelectedTask;
            foreach (var item in new[] { edit, toggle, copy, delete })
                item.Enabled = task != null;
            up.Enabled = down.Enabled = setDue.Enabled = task is { Done: false };
            clearDue.Enabled = task is { Done: false, DueDate: not null };
            // 완료한 항목에서만: 체크를 늦게 눌러 '늦음'이 붙었을 때 고치기
            setDue.Visible = clearDue.Visible = task is not { Done: true };
            onTime.Visible = task is { Done: true, DaysLate: > 0 };
            doneDay.Visible = task is { Done: true };
            undo.Enabled = _lastRemovedItem != null;
            if (task == null && _lastRemovedItem == null) e.Cancel = true; // 머리줄/빈 곳에선 메뉴 없음
        };
        return menu;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _strikeFont?.Dispose();
        base.Dispose(disposing);
    }
}
