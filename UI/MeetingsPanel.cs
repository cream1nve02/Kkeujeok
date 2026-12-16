using System.ComponentModel;
using System.Diagnostics;
using Kkeujeok.Ai;
using Kkeujeok.Audio;
using Kkeujeok.Model;

namespace Kkeujeok.UI;

/// <summary>
/// 회의록 탭: [녹음 시작/끝내기] + 회의 목록 (최신이 위).
/// 녹음을 끝내면 자동으로 받아쓰기 → 회의록 정리가 이어지고, 다 되면 더블클릭으로 회의록을 연다.
/// </summary>
internal sealed class MeetingsPanel : Panel
{
    private readonly List<Meeting> _meetings;
    private readonly MeetingPipeline _pipeline;
    private readonly Action _save;
    private readonly Action<IEnumerable<TaskItem>> _sendToTodos;

    private readonly Button _recordButton;
    private readonly Panel _levelBar;
    private readonly Label _hint;
    private readonly ListBox _list;
    private readonly ContextMenuStrip _menu = new();
    private readonly System.Windows.Forms.Timer _recordTimer = new() { Interval = 100 };

    private MeetingRecorder _recorder;
    private Meeting _recording;
    private DateTime _recordStart;
    private float _level;
    private bool _stopping;
    private string _micProblem;
    private DateTime _micNotifiedAt;

    public MeetingsPanel(List<Meeting> meetings, MeetingPipeline pipeline, Action save,
                         Action<IEnumerable<TaskItem>> sendToTodos)
    {
        _meetings = meetings;
        _pipeline = pipeline;
        _save = save;
        _sendToTodos = sendToTodos;
        BackColor = Theme.Surface;

        _recordButton = new NoFocusCueButton
        {
            Dock = DockStyle.Fill,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Tab,
            Cursor = Cursors.Hand,
            TabStop = false,
        };
        _recordButton.FlatAppearance.BorderSize = 0;
        _recordButton.Click += async (_, _) => await ToggleRecordingAsync();

        _levelBar = new Panel { Dock = DockStyle.Bottom, Height = 3, BackColor = Theme.Input };
        _levelBar.Paint += (_, e) =>
        {
            if (_recording == null) return;
            int w = (int)(_levelBar.Width * Math.Min(1f, MathF.Sqrt(_level))); // 작은 소리도 보이게
            using var b = new SolidBrush(Theme.Danger);
            e.Graphics.FillRectangle(b, 0, 0, w, _levelBar.Height);
        };

        var buttonBox = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Input };
        UiFactory.AddDocked(buttonBox, _levelBar, _recordButton);

        var recordRow = new Panel
        {
            Dock = DockStyle.Top,
            Height = 58,
            BackColor = Theme.Surface,
            Padding = new Padding(10, 10, 10, 4),
        };
        recordRow.Controls.Add(buttonBox);

        _hint = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Font = Theme.Small,
            ForeColor = Theme.TextDim,
            Padding = new Padding(12, 0, 8, 0),
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            Text = "Ctrl+R 녹음 시작 · 끝",
        };

        _list = new ListBox
        {
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false,
            ItemHeight = 52,
        };
        Theme.UseDarkScrollBars(_list);
        _list.HandleCreated += (_, _) => ApplyTextScale();
        _list.DrawItem += DrawMeeting;
        _list.DoubleClick += (_, _) => OpenSelected();
        _list.KeyDown += OnListKeyDown;
        _list.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            int i = _list.IndexFromPoint(e.Location);
            if (i >= 0 && i < _list.Items.Count) _list.SelectedIndex = i;
        };
        _list.Resize += (_, _) => _list.Invalidate();

        _menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        _menu.ForeColor = Theme.Text;
        _menu.Opening += BuildMenu;
        _list.ContextMenuStrip = _menu;

        var empty = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Theme.TextDim,
            TextAlign = ContentAlignment.MiddleCenter,
            Text = "녹음을 끝내면 받아쓰기와\n회의록 정리가 자동으로 진행됩니다.\n\nCtrl+R : 녹음 시작/끝내기",
        };
        _emptyLabel = empty;
        var listHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        listHost.Controls.Add(_list);
        listHost.Controls.Add(empty);

        UiFactory.AddDocked(this, recordRow, _hint, listHost);

        _recordTimer.Tick += (_, _) => UpdateRecordingUi();
        _pipeline.Changed += OnPipelineChanged;

        UpdateRecordButton();
        ReloadList();
        ResumeUnfinished();
    }

    private readonly Label _emptyLabel;

    /// <summary>녹음 중인데 마이크 소리가 안 들어옴 (문구). 다른 탭이나 다른 창을 보고 있어도 알리기 위한 것.</summary>
    public event Action<string> MicProblemFound;

    [Browsable(false), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsRecording => _recording != null;

    // ───────────────────────── 녹음 ─────────────────────────

    public async Task ToggleRecordingAsync()
    {
        if (_stopping) return;
        if (_recording == null) StartRecording();
        else await StopRecordingAsync();
    }

    private void StartRecording()
    {
        var now = DateTime.Now;
        var meeting = new Meeting { Id = now.ToString("yyyyMMdd-HHmmss"), StartedAt = now, Status = MeetingStatus.Recording };
        var recorder = new MeetingRecorder(_pipeline.FolderOf(meeting));
        try
        {
            recorder.Start();
        }
        catch (Exception ex)
        {
            recorder.Dispose();
            MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _recorder = recorder;
        _recording = meeting;
        _recordStart = now;
        _meetings.Add(meeting);
        _micProblem = null;
        _micNotifiedAt = default;
        ShowRecordingHint();
        _recordTimer.Start();
        UpdateRecordButton();
        ReloadList();
        _save();
    }

    /// <summary>녹음을 끝내고 처리 대기열에 넣는다.</summary>
    public async Task StopRecordingAsync()
    {
        if (_recording == null || _stopping) return;
        _stopping = true;
        _recordTimer.Stop();
        _recordButton.Text = "저장 중…";
        try
        {
            await _recorder.StopAsync();
        }
        finally
        {
            _recorder.Dispose();
            _recorder = null;
        }

        var meeting = _recording;
        _recording = null;
        _stopping = false;
        meeting.DurationSec = (int)(DateTime.Now - _recordStart).TotalSeconds;
        meeting.Status = MeetingStatus.Transcribing; // 모델 다운로드 확인 창이 떠 있는 동안 "녹음 중"으로 보이지 않게
        _list.Invalidate();
        _hint.Text = "Ctrl+R 녹음 시작 · 끝";
        _hint.ForeColor = Theme.TextDim;
        UpdateRecordButton();
        _levelBar.Invalidate();

        StartProcessing(meeting);
        _save();
    }

    /// <summary>처리 시작. 음성인식 모델이 없으면 내려받아도 되는지 먼저 묻는다.</summary>
    private void StartProcessing(Meeting meeting, bool resummarize = false)
    {
        bool needsTranscript = !File.Exists(_pipeline.PathOf(meeting, MeetingPipeline.TranscriptFile));
        if (needsTranscript && !_pipeline.Transcriber.ModelExists)
        {
            var answer = MessageBox.Show(FindForm(),
                $"받아쓰기용 음성인식 모델(Whisper large-v3-turbo, {WhisperSize})을 처음 한 번 내려받습니다.\n" +
                "받은 뒤에는 인터넷 없이 이 PC에서 인식합니다. 지금 받을까요?",
                Program.WindowTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes)
            {
                meeting.Status = MeetingStatus.Failed;
                meeting.FailedAt = MeetingStatus.Transcribing;
                meeting.Error = "음성인식 모델을 받지 않아 멈췄습니다. 우클릭 → 다시 시도로 이어서 할 수 있습니다.";
                ReloadList();
                return;
            }
        }
        _pipeline.Enqueue(meeting, resummarize);
    }

    private static string WhisperSize => Transcription.WhisperTranscriber.ApproxModelSize;

    /// <summary>지난번에 끝나지 않은 처리를 이어서 한다.</summary>
    private void ResumeUnfinished()
    {
        foreach (var m in _meetings)
        {
            if (m.Status == MeetingStatus.Recording)
            {
                // 녹음 도중 프로그램이 꺼졌다: WAV 헤더가 닫히지 않아 살릴 수 없다
                m.Status = MeetingStatus.Failed;
                m.FailedAt = MeetingStatus.Transcribing;
                m.Error = "녹음 도중 프로그램이 종료되어 소리가 저장되지 않았습니다.";
            }
            else if (m.Status is MeetingStatus.Transcribing or MeetingStatus.Summarizing)
            {
                // 모델이 없는데 동의 없이 다운로드하지 않도록 StartProcessing 을 거친다
                BeginInvokeWhenReady(() => StartProcessing(m));
            }
        }
    }

    private void BeginInvokeWhenReady(Action action)
    {
        if (IsHandleCreated) BeginInvoke(action);
        else HandleCreated += (_, _) => BeginInvoke(action);
    }

    private void UpdateRecordingUi()
    {
        if (_recording == null) return;
        var elapsed = DateTime.Now - _recordStart;
        _recordButton.Text = $"■   녹음 끝내기   {(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";
        // 레벨은 천천히 떨어지게 (눈이 따라갈 수 있도록)
        _level = Math.Max(_recorder.TakePeak(), _level * 0.8f);
        _levelBar.Invalidate();
        CheckMic();
    }

    /// <summary>마이크가 조용하면 안내 줄을 바꾸고 알림을 띄운다. 계속 그러면 5분마다 다시.</summary>
    private void CheckMic()
    {
        string problem = _recorder.MicProblem();
        if (problem != _micProblem)
        {
            _micProblem = problem;
            ShowRecordingHint();
        }
        if (problem == null || DateTime.Now - _micNotifiedAt < TimeSpan.FromMinutes(5)) return;
        _micNotifiedAt = DateTime.Now;
        MicProblemFound?.Invoke(problem);
    }

    private void ShowRecordingHint()
    {
        _hint.Text = _micProblem == null ? $"녹음 중: {_recorder.SourceDescription}" : "⚠ " + _micProblem;
        _hint.ForeColor = _micProblem == null ? Theme.Danger : Theme.Warn;
    }

    private void UpdateRecordButton()
    {
        bool rec = _recording != null;
        _recordButton.Text = rec ? "■   녹음 끝내기   00:00" : "●   녹음 시작";
        _recordButton.BackColor = rec ? Color.FromArgb(0x4A, 0x2A, 0x2E) : Theme.Input;
        _recordButton.ForeColor = rec ? Theme.Text : Theme.Danger;
        _recordButton.FlatAppearance.MouseOverBackColor = rec ? Color.FromArgb(0x5A, 0x30, 0x35) : Theme.Hover;
        _recordButton.FlatAppearance.MouseDownBackColor = Theme.Selected;
    }

    // ───────────────────────── 목록 ─────────────────────────

    private void ReloadList()
    {
        var selected = _list.SelectedItem;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var m in _meetings.OrderByDescending(m => m.StartedAt)) _list.Items.Add(m);
        if (selected != null && _list.Items.Contains(selected)) _list.SelectedItem = selected;
        _list.EndUpdate();
        bool empty = _list.Items.Count == 0;
        _emptyLabel.Visible = empty;
        _list.Visible = !empty;
    }

    private void OnPipelineChanged(Meeting m)
    {
        int i = _list.Items.IndexOf(m);
        if (i >= 0) _list.Invalidate(_list.GetItemRectangle(i));
        if (m.Status is MeetingStatus.Done or MeetingStatus.Failed) _save();
    }

    private void DrawMeeting(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var m = (Meeting)_list.Items[e.Index];
        var g = e.Graphics;
        var r = e.Bounds;
        bool selected = (e.State & DrawItemState.Selected) != 0;

        using (var bg = new SolidBrush(selected ? Theme.Selected : Theme.Surface))
            g.FillRectangle(bg, r);

        int pad = _list.LogicalToDeviceUnits(14);
        int lineH = r.Height / 2;
        var titleRect = new Rectangle(r.Left + pad, r.Top + _list.LogicalToDeviceUnits(5), r.Width - pad * 2, lineH);
        var metaRect = new Rectangle(r.Left + pad, r.Top + lineH, r.Width - pad * 2, lineH - _list.LogicalToDeviceUnits(4));

        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                      TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
        Color titleColor = m.Status == MeetingStatus.Done ? Theme.Text : Theme.TextDim;
        TextRenderer.DrawText(g, m.DisplayTitle, Theme.Content, titleRect, titleColor, flags);

        var (status, color) = StatusText(m);
        string when = m.StartedAt.Date == DateTime.Today ? m.StartedAt.ToString("오늘 HH:mm") : m.StartedAt.ToString("M'/'d HH:mm");
        string meta = m.Status == MeetingStatus.Recording ? when : $"{when} · {m.DurationText}";
        if (status.Length > 0) meta += " · " + status;
        TextRenderer.DrawText(g, meta, Theme.ContentSmall, metaRect, color, flags);

        using var pen = new Pen(Theme.Separator);
        g.DrawLine(pen, r.Left + pad, r.Bottom - 1, r.Right - pad, r.Bottom - 1);
    }

    private (string Text, Color Color) StatusText(Meeting m)
    {
        string progress = _pipeline.ProgressOf(m);
        return m.Status switch
        {
            MeetingStatus.Recording => ("녹음 중", Theme.Danger),
            MeetingStatus.Transcribing => (progress ?? "받아쓰기 대기", Theme.Warn),
            MeetingStatus.Summarizing => (progress ?? "회의록 정리 대기", Theme.Warn),
            MeetingStatus.Failed => ("실패 · 더블클릭해서 보기", Theme.Danger),
            _ => (m.ActionItemsSent > 0 ? "할 일 보냄" : "", Theme.TextDim),
        };
    }

    private Meeting Selected => _list.SelectedItem as Meeting;

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Enter: OpenSelected(); e.SuppressKeyPress = true; break;
            case Keys.Delete: DeleteSelected(); e.SuppressKeyPress = true; break;
            case Keys.Apps:
            case Keys.F10 when e.Shift:
                if (Selected != null)
                {
                    var r = _list.GetItemRectangle(_list.SelectedIndex);
                    _menu.Show(_list, new Point(r.Left + 20, r.Bottom));
                }
                e.SuppressKeyPress = true;
                break;
        }
    }

    private void OpenSelected()
    {
        var m = Selected;
        if (m == null) return;
        switch (m.Status)
        {
            case MeetingStatus.Done:
                OpenNotes(m);
                break;
            case MeetingStatus.Failed:
                var answer = MessageBox.Show(FindForm(), m.Error + "\n\n다시 시도할까요?", Program.WindowTitle,
                                             MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (answer == DialogResult.Yes) StartProcessing(m);
                break;
        }
    }

    public void OpenNotes(Meeting m)
    {
        MeetingNotes notes;
        try { notes = _pipeline.LoadNotes(m); }
        catch (Exception ex) { notes = null; Debug.WriteLine(ex); }
        if (notes == null)
        {
            MessageBox.Show(FindForm(), "회의록 파일을 찾을 수 없습니다.", Program.WindowTitle);
            return;
        }
        var form = new MeetingNotesForm(m, notes, _pipeline, SendActionItems) { TopMost = FindForm()?.TopMost ?? false };
        form.Show(FindForm());
    }

    /// <summary>회의록의 할 일을 할 일 탭으로. 보낸 개수를 돌려준다 (취소하면 0).</summary>
    private int SendActionItems(Meeting m, MeetingNotes notes, IWin32Window owner)
    {
        if (notes.ActionItems.Count == 0) return 0;
        if (m.ActionItemsSent > 0)
        {
            var again = MessageBox.Show(owner, "이미 할 일로 보냈습니다. 한 번 더 보낼까요?", Program.WindowTitle,
                                        MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (again != DialogResult.Yes) return 0;
        }

        var items = notes.ActionItems
            .Where(a => !string.IsNullOrWhiteSpace(a.Task))
            .Select(a => new TaskItem
            {
                Text = string.IsNullOrWhiteSpace(a.Owner) ? a.Task.Trim() : $"{a.Task.Trim()} (@{a.Owner.Trim()})",
                DueDate = a.DueDate,
            })
            .ToList();
        _sendToTodos(items);
        m.ActionItemsSent = items.Count;
        int i = _list.Items.IndexOf(m);
        if (i >= 0) _list.Invalidate(_list.GetItemRectangle(i));
        _save();
        return items.Count;
    }

    private void BuildMenu(object sender, CancelEventArgs e)
    {
        _menu.Items.Clear();
        var m = Selected;
        if (m == null) { e.Cancel = true; return; }

        bool busy = _pipeline.IsQueued(m) || m.Status == MeetingStatus.Recording;
        bool hasTranscript = File.Exists(_pipeline.PathOf(m, MeetingPipeline.TranscriptFile));
        bool hasAudio = File.Exists(_pipeline.PathOf(m, MeetingPipeline.AudioFile));

        AddItem("회의록 열기", "Enter", m.Status == MeetingStatus.Done, () => OpenNotes(m));
        AddItem("받아쓰기 원문 보기", null, hasTranscript, () => OpenFile(_pipeline.PathOf(m, MeetingPipeline.TranscriptFile)));
        AddItem("녹음 듣기", null, hasAudio, () => OpenFile(_pipeline.PathOf(m, MeetingPipeline.AudioFile)));
        _menu.Items.Add(new ToolStripSeparator());
        AddItem("다시 시도", null, m.Status == MeetingStatus.Failed && !busy, () => StartProcessing(m));
        AddItem("회의록 다시 정리 (Claude)", null, hasTranscript && !busy, () => StartProcessing(m, resummarize: true));
        AddItem("폴더 열기", null, Directory.Exists(_pipeline.FolderOf(m)), () => OpenFile(_pipeline.FolderOf(m)));
        _menu.Items.Add(new ToolStripSeparator());
        AddItem("삭제", "Del", !busy, DeleteSelected);
    }

    private void AddItem(string text, string keys, bool enabled, Action onClick)
    {
        var item = new ToolStripMenuItem(text) { Enabled = enabled, ForeColor = enabled ? Theme.Text : Theme.TextDim };
        if (keys != null) item.ShortcutKeyDisplayString = keys;
        item.Click += (_, _) => onClick();
        _menu.Items.Add(item);
    }

    private static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Program.WindowTitle); }
    }

    private void DeleteSelected()
    {
        var m = Selected;
        if (m == null || _pipeline.IsQueued(m) || m.Status == MeetingStatus.Recording) return;
        var answer = MessageBox.Show(FindForm(),
            $"'{m.DisplayTitle}' 회의록과 녹음을 삭제할까요?\n(파일은 휴지통으로 갑니다)",
            Program.WindowTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        try { _pipeline.DeleteFiles(m); }
        catch (Exception ex) { MessageBox.Show(FindForm(), ex.Message, Program.WindowTitle); return; }
        _meetings.Remove(m);
        ReloadList();
        _save();
    }

    /// <summary>본문 글씨 배율이 바뀐 뒤: 줄 높이를 다시 정하고 다시 그린다.</summary>
    public void ApplyTextScale()
    {
        _list.ItemHeight = Math.Min(255, _list.LogicalToDeviceUnits(Theme.Scaled(52)));
        _list.Invalidate();
    }

    public void FocusList()
    {
        if (_list.Visible) _list.Focus();
        else _recordButton.Focus();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _pipeline.Changed -= OnPipelineChanged;
            _recordTimer.Dispose();
            _recorder?.Dispose();
            _menu.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>포커스를 받아도 흰 테두리를 그리지 않는 버튼.</summary>
internal sealed class NoFocusCueButton : Button
{
    protected override bool ShowFocusCues => false;
}
