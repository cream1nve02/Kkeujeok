using Kkeujeok.Ai;
using Kkeujeok.Model;

namespace Kkeujeok.UI;

/// <summary>
/// 보고서 창 (월간보고): [◀ 기간 ▶] + 고칠 수 있는 초안 + [AI로 다시 쓰기][복사].
/// 초안은 기간마다 reports 폴더에 저장돼서, 다시 열면 고친 그대로 보인다.
/// 월간보고는 지난달 보고서의 '금월 계획'을 이번 '전월 업무'의 기준으로 넘긴다.
/// </summary>
internal sealed class ReportForm : Form
{
    private readonly DashData _data;
    private readonly Func<Meeting, MeetingNotes> _loadNotes;
    private readonly string _reportsDir;

    private readonly Label _periodLabel;
    private readonly RichTextBox _editor;
    private readonly SplitContainer _split;
    private readonly DataGridView _picker;
    private readonly Label _status;
    private readonly Button _rewriteButton;
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000 };
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 800 };

    private PeriodReport _report;
    private PeriodReport _pending;
    private CancellationTokenSource _writing;
    private bool _loading;

    public ReportForm(DashData data, Func<Meeting, MeetingNotes> loadNotes, string dataDir, PeriodReport first)
    {
        _data = data;
        _loadNotes = loadNotes;
        _reportsDir = Path.Combine(dataDir, "reports");
        _pending = first;

        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = first.WindowTitle;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(720, 820);
        MinimumSize = new Size(420, 360);
        KeyPreview = true;
        ShowInTaskbar = true;

        // 위: [◀] 기간 [▶]
        _periodLabel = new Label
        {
            Dock = DockStyle.Fill,
            Font = Theme.Tab,
            ForeColor = Theme.Text,
            TextAlign = ContentAlignment.MiddleCenter,
            AutoEllipsis = true,
        };
        var prev = UiFactory.IconButton("", Theme.Background, _tips, "이전", (_, _) => _ = MoveAsync(-1));
        var next = UiFactory.IconButton("", Theme.Background, _tips, "다음", (_, _) => _ = MoveAsync(+1));
        prev.Dock = DockStyle.Left;
        next.Dock = DockStyle.Right;
        var topRow = new Panel { Dock = DockStyle.Top, Height = 44, BackColor = Theme.Background, Padding = new Padding(8, 6, 8, 6) };
        UiFactory.AddDocked(topRow, prev, next, _periodLabel);

        _editor = new RichTextBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            Font = Theme.Content,
            DetectUrls = false,
            AcceptsTab = true,
            ScrollBars = RichTextBoxScrollBars.Vertical,
        };
        Theme.UseDarkScrollBars(_editor);
        _editor.TextChanged += (_, _) =>
        {
            if (_loading) return;
            _saveTimer.Stop();
            _saveTimer.Start();
        };
        var editorArea = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 16, 6, 8), BackColor = Theme.Surface };
        editorArea.Controls.Add(_editor);

        // 월간: 위쪽에 보고에 넣을 할 일 고르기, 아래쪽에 초안
        _picker = BuildPicker();
        var pickerTitle = new Label
        {
            Dock = DockStyle.Top,
            Height = 26,
            Font = Theme.Small,
            ForeColor = Theme.TextDim,
            Padding = new Padding(14, 0, 8, 0),
            TextAlign = ContentAlignment.MiddleLeft,
            Text = "보고에 넣을 할 일 · '넣을 곳'·'분류' 칸을 눌러 고르고 [초안 다시 쓰기]",
        };
        _split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            BackColor = Theme.Separator,
            SplitterWidth = 4,
            FixedPanel = FixedPanel.None,
        };
        _split.Panel1.BackColor = Theme.Surface;
        _split.Panel2.BackColor = Theme.Surface;
        UiFactory.AddDocked(_split.Panel1, pickerTitle, _picker);
        _split.Panel2.Controls.Add(editorArea);

        _rewriteButton = UiFactory.TextButton("초안 다시 쓰기", async (_, _) => await GenerateAsync());
        var copyButton = UiFactory.TextButton("복사", (_, _) => Copy());
        var footer = UiFactory.Footer(out _status, _rewriteButton, copyButton);
        footer.BackColor = Theme.Background;
        foreach (Control c in footer.Controls) c.BackColor = Theme.Background;
        _tips.SetToolTip(_status,
            "AI로 쓰려면 터미널에서 ant auth login (또는 ANTHROPIC_API_KEY 설정) 후 [초안 다시 쓰기]" + Environment.NewLine +
            "Alt+←/→ : 이전/다음   Ctrl+Shift+C : 복사");

        UiFactory.AddDocked(this, topRow, footer, _split);

        _saveTimer.Tick += (_, _) => { _saveTimer.Stop(); SaveDraft(); };
        Shown += async (_, _) =>
        {
            _split.SplitterDistance = _split.Height * 2 / 5;
            await ShowReportAsync(_pending);
        };
    }

    /// <summary>바깥(본창 버튼)에서 다른 보고서를 열 때.</summary>
    public void Open(PeriodReport report)
    {
        if (IsHandleCreated && Visible) _ = ShowReportAsync(report);
        else _pending = report;
    }

    // ───────────────────────── 할 일 고르기 (월간) ─────────────────────────

    private DataGridView BuildPicker()
    {
        var grid = new DataGridView
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackgroundColor = Theme.Surface,
            GridColor = Theme.Separator,
            RowHeadersVisible = false,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            SelectionMode = DataGridViewSelectionMode.CellSelect,
            EditMode = DataGridViewEditMode.EditOnEnter,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.AllCells,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
            Font = Theme.Content,
        };
        grid.DefaultCellStyle.BackColor = Theme.Surface;
        grid.DefaultCellStyle.ForeColor = Theme.Text;
        grid.DefaultCellStyle.SelectionBackColor = Theme.Selected;
        grid.DefaultCellStyle.SelectionForeColor = Theme.Text;
        grid.DefaultCellStyle.Padding = new Padding(6, 3, 6, 3);
        grid.ColumnHeadersDefaultCellStyle.BackColor = Theme.Background;
        grid.ColumnHeadersDefaultCellStyle.ForeColor = Theme.TextDim;
        grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Theme.Background;
        grid.ColumnHeadersDefaultCellStyle.Font = Theme.Small;
        grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
        Theme.UseDarkScrollBars(grid);

        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "Text", HeaderText = "할 일", ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            DefaultCellStyle = { WrapMode = DataGridViewTriState.True },
        });
        grid.Columns.Add(new DataGridViewTextBoxColumn
        {
            Name = "State", HeaderText = "상태", ReadOnly = true,
            AutoSizeMode = DataGridViewAutoSizeColumnMode.AllCells,
            DefaultCellStyle = { ForeColor = Theme.TextDim, Font = Theme.ContentSmall },
        });
        grid.Columns.Add(Combo(grid, "Target", "넣을 곳", MonthlyReport.TargetNames));
        grid.Columns.Add(Combo(grid, "Category", "분류", MonthlyReport.CategoryNames));

        // 콤보를 고르자마자 반영 (셀을 벗어날 때까지 기다리지 않게)
        grid.CurrentCellDirtyStateChanged += (_, _) =>
        {
            if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CellValueChanged += OnPickChanged;
        grid.DataError += (_, e) => e.ThrowException = false;
        return grid;

        static DataGridViewComboBoxColumn Combo(DataGridView grid, string name, string header, string[] items)
        {
            var col = new DataGridViewComboBoxColumn
            {
                Name = name, HeaderText = header,
                FlatStyle = FlatStyle.Flat,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing, // 평소엔 글자만, 누르면 목록
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = grid.LogicalToDeviceUnits(105),
                DefaultCellStyle = { BackColor = Theme.Input, ForeColor = Theme.Text },
            };
            col.Items.AddRange(items);
            return col;
        }
    }

    private void FillPicker(MonthlyReport report)
    {
        _loading = true;
        _picker.Rows.Clear();
        foreach (var t in report.Candidates(_data))
        {
            var pick = report.PickFor(t);
            string state = t.Done ? $"{t.DoneDay:M'/'d} 완료"
                         : t.DueDate is DateTime d ? $"진행 중 · ~{d:M'/'d}" : "진행 중";
            int i = _picker.Rows.Add(t.Text, state, MonthlyReport.TargetNames[(int)pick.Target], pick.Category);
            _picker.Rows[i].Tag = t;
            ColorRow(_picker.Rows[i], pick.Target);
        }
        _loading = false;
    }

    private static void ColorRow(DataGridViewRow row, MonthlyReport.Target target) =>
        row.Cells["Text"].Style.ForeColor = target == MonthlyReport.Target.Skip ? Theme.TextDim : Theme.Text;

    private void OnPickChanged(object sender, DataGridViewCellEventArgs e)
    {
        if (_loading || e.RowIndex < 0 || _report is not MonthlyReport report) return;
        var row = _picker.Rows[e.RowIndex];
        if (row.Tag is not TaskItem task) return;

        var pick = new MonthlyReport.Pick
        {
            Target = (MonthlyReport.Target)Math.Max(0, Array.IndexOf(MonthlyReport.TargetNames, row.Cells["Target"].Value as string)),
            Category = row.Cells["Category"].Value as string ?? "자동",
        };
        report.SetPick(task, pick);
        ColorRow(row, pick.Target);
        try { report.SavePicks(_reportsDir); } catch { /* 다음 변경 때 다시 저장 */ }
        _status.Text = "고른 내용이 바뀌었어요 · [초안 다시 쓰기]로 반영";
    }

    private string DraftPath => Path.Combine(_reportsDir, _report.DraftFileName);

    private async Task ShowReportAsync(PeriodReport report)
    {
        SaveDraft();
        _writing?.Cancel();
        _report = report;
        Text = report.WindowTitle;
        _periodLabel.Text = report.Label;
        bool monthly = report is MonthlyReport;
        _split.Panel1Collapsed = !monthly;
        if (report is MonthlyReport m)
        {
            m.LoadPicks(_reportsDir);
            FillPicker(m);
        }

        if (File.Exists(DraftPath))
        {
            SetText(await File.ReadAllTextAsync(DraftPath));
            _status.Text = "저장해 둔 초안 · 고치면 자동 저장";
            return;
        }
        await GenerateAsync();
    }

    private async Task MoveAsync(int steps)
    {
        if (_report != null) await ShowReportAsync(_report.Move(steps));
    }

    private async Task GenerateAsync()
    {
        var report = _report;
        var source = report.Collect(_data, _loadNotes, _reportsDir);
        if (source.IsEmpty)
        {
            SetText("");
            _status.Text = "이 기간에는 기록이 없습니다";
            return;
        }

        string plain = report.WritePlain(source);
        if (!PeriodReport.HasCredentials())
        {
            SetText(plain);
            SaveDraft();
            _status.Text = "AI 로그인이 없어 기록만 정리했어요";
            return;
        }

        _writing?.Cancel();
        var cts = _writing = new CancellationTokenSource();
        _rewriteButton.Enabled = false;
        _status.Text = "AI가 초안을 쓰는 중…";
        if (_editor.TextLength == 0) SetText(plain); // 기다리는 동안 기록이라도 보이게

        try
        {
            string text = await Task.Run(() => report.WriteWithAiAsync(source, cts.Token), cts.Token);
            if (cts.IsCancellationRequested || report != _report || IsDisposed) return;
            SetText(text.Replace("\r\n", "\n"));
            SaveDraft();
            _status.Text = "AI 초안 · 고치면 자동 저장";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (report != _report || IsDisposed) return;
            SetText(plain);
            SaveDraft();
            _status.Text = "AI 없이 기록만 정리했어요";
            MessageBox.Show(this, MeetingSummarizer.Explain(ex), report.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally
        {
            if (!IsDisposed) _rewriteButton.Enabled = true;
        }
    }

    private void SetText(string text)
    {
        _loading = true;
        _editor.Text = text;
        _editor.SelectionStart = 0;
        _editor.ScrollToCaret();
        _loading = false;
    }

    private void SaveDraft()
    {
        _saveTimer.Stop();
        if (_report == null || _editor.TextLength == 0) return;
        try
        {
            Directory.CreateDirectory(_reportsDir);
            File.WriteAllText(DraftPath, _editor.Text.Replace("\n", "\r\n"));
        }
        catch (Exception ex)
        {
            _status.Text = "저장 실패: " + ex.Message;
        }
    }

    private void Copy()
    {
        if (_report == null || _editor.TextLength == 0) return;
        try
        {
            Clipboard.SetText(_report.ToClipboard(_editor.Text));
            _status.Text = _report.CopiedMessage;
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            _status.Text = "클립보드를 다른 프로그램이 쓰는 중이에요. 다시 눌러 주세요";
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Control | Keys.Shift | Keys.C: Copy(); return true;
            case Keys.Alt | Keys.Left: _ = MoveAsync(-1); return true;
            case Keys.Alt | Keys.Right: _ = MoveAsync(+1); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveDraft();
        _writing?.Cancel();
        base.OnFormClosing(e);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _saveTimer.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
