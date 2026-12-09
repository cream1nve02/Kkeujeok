using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>
/// 통합 검색 창: 할 일 · 일정 · 메모 · 회의록을 한꺼번에 찾는다.
/// 업체 이름으로 열면 그 업체 모아보기가 된다. 줄을 두 번 누르거나 Enter 로 그 자리로 간다.
/// </summary>
internal sealed class SearchForm : Form
{
    private readonly DashData _data;
    private readonly Func<Meeting, MeetingNotes> _loadNotes;
    private readonly Action<SearchHit> _open;
    private readonly TextBox _input = new();
    private readonly DataGridView _grid;
    private readonly Label _status;
    private readonly System.Windows.Forms.Timer _delay = new() { Interval = 250 };

    public SearchForm(DashData data, Func<Meeting, MeetingNotes> loadNotes, Action<SearchHit> open)
    {
        _data = data;
        _loadNotes = loadNotes;
        _open = open;

        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "찾기";
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(680, 640);
        MinimumSize = new Size(380, 300);
        KeyPreview = true;
        ShowInTaskbar = true;

        _grid = BuildGrid();
        var footer = UiFactory.Footer(out _status);
        footer.BackColor = Theme.Background;

        UiFactory.AddDocked(this, UiFactory.InputRow(_input, "찾을 말 · 업체 이름을 넣으면 그 업체 일이 다 모입니다"), footer, _grid);

        _input.TextChanged += (_, _) => { _delay.Stop(); _delay.Start(); };
        _input.KeyDown += (_, e) =>
        {
            switch (e.KeyCode)
            {
                case Keys.Down when _grid.Rows.Count > 0:
                    _grid.Focus();
                    _grid.CurrentCell = _grid.Rows[0].Cells["Text"];
                    e.SuppressKeyPress = e.Handled = true;
                    break;
                case Keys.Enter:
                    e.SuppressKeyPress = e.Handled = true;
                    _delay.Stop();
                    if (_grid.Rows.Count > 0 && _grid.Tag as string == _input.Text) OpenRow(0);
                    else RunSearch();
                    break;
            }
        };
        _delay.Tick += (_, _) => { _delay.Stop(); RunSearch(); };
        _status.Text = "띄어쓰기로 나눈 낱말이 모두 든 것을 찾습니다";
    }

    /// <summary>찾을 말을 넣고 바로 찾는다 (업체 모아보기).</summary>
    public void Search(string query)
    {
        _input.Text = query;
        _input.SelectionStart = _input.TextLength;
        _delay.Stop();
        RunSearch();
        _input.Focus();
    }

    private DataGridView BuildGrid()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackgroundColor = Theme.Surface,
            GridColor = Theme.Separator,
            RowHeadersVisible = false,
            ColumnHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            ReadOnly = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            Font = Theme.Content,
            StandardTab = true,
        };
        grid.DefaultCellStyle.BackColor = Theme.Surface;
        grid.DefaultCellStyle.ForeColor = Theme.Text;
        grid.DefaultCellStyle.SelectionBackColor = Theme.Selected;
        grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        grid.DefaultCellStyle.Padding = new Padding(6, 4, 6, 4);
        Theme.UseDarkScrollBars(grid);

        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Date", Width = grid.LogicalToDeviceUnits(52),
            DefaultCellStyle = { ForeColor = Theme.TextDim, Font = Theme.ContentSmall, Alignment = DataGridViewContentAlignment.TopCenter },
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Kind", Width = grid.LogicalToDeviceUnits(56),
            DefaultCellStyle = { Font = Theme.ContentSmall, Alignment = DataGridViewContentAlignment.TopCenter },
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Text", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            DefaultCellStyle = { WrapMode = DataGridViewTriState.True },
        });

        grid.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenRow(e.RowIndex); };
        grid.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && grid.CurrentRow != null)
            {
                OpenRow(grid.CurrentRow.Index);
                e.SuppressKeyPress = e.Handled = true;
            }
            else if (e.KeyCode == Keys.Up && grid.CurrentRow?.Index == 0)
            {
                _input.Focus();
                e.SuppressKeyPress = e.Handled = true;
            }
        };
        return grid;
    }

    private void RunSearch()
    {
        string query = _input.Text.Trim();
        _grid.Rows.Clear();
        _grid.Tag = _input.Text;
        if (query.Length == 0)
        {
            _status.Text = "띄어쓰기로 나눈 낱말이 모두 든 것을 찾습니다";
            return;
        }

        var hits = WorkSearch.Find(_data, _loadNotes, query);
        foreach (var h in hits)
        {
            string text = h.Detail.Length > 0 ? $"{h.Title}\n{h.Detail}" : h.Title;
            int r = _grid.Rows.Add(h.Date is DateTime d ? d.ToString(d.Year == DateTime.Today.Year ? "M'/'d" : "yy'/'M'/'d") : "", h.Kind, text);
            _grid.Rows[r].Tag = h;
            _grid.Rows[r].Cells["Kind"].Style.ForeColor = h.Kind switch
            {
                "일정" => Theme.Accent,
                "할 일" => Theme.Warn,
                "회의록" => Theme.Danger,
                _ => Theme.TextDim,
            };
        }

        if (hits.Count == 0) { _status.Text = $"'{query}' 없음"; return; }
        var counts = hits.GroupBy(h => h.Kind).Select(g => $"{g.Key} {g.Count()}");
        _status.Text = string.Join(" · ", counts) + "  ·  두 번 누르거나 Enter 로 열기";
    }

    private void OpenRow(int index)
    {
        if (index < 0 || index >= _grid.Rows.Count || _grid.Rows[index].Tag is not SearchHit hit) return;
        _open(hit);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Control | Keys.F: _input.Focus(); _input.SelectAll(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _delay.Dispose();
        base.Dispose(disposing);
    }
}
