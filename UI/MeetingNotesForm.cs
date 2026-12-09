using System.Diagnostics;
using Kkeujeok.Ai;
using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>회의록 보기 창: 요약 · 결정 · 할 일 · 주제별 정리 · 남은 질문 + [복사][할 일로 보내기][원문][폴더].</summary>
internal sealed class MeetingNotesForm : Form
{
    private readonly Meeting _meeting;
    private readonly MeetingNotes _notes;
    private readonly MeetingPipeline _pipeline;
    private readonly Func<Meeting, MeetingNotes, IWin32Window, int> _sendToTodos;
    private readonly RichTextBox _view;
    private readonly Button _sendButton;
    private readonly Label _status;

    public MeetingNotesForm(Meeting meeting, MeetingNotes notes, MeetingPipeline pipeline,
                            Func<Meeting, MeetingNotes, IWin32Window, int> sendToTodos)
    {
        _meeting = meeting;
        _notes = notes;
        _pipeline = pipeline;
        _sendToTodos = sendToTodos;

        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"{meeting.DisplayTitle} - 회의록";
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(620, 760);
        MinimumSize = new Size(380, 360);
        KeyPreview = true;
        ShowInTaskbar = true;

        _view = new RichTextBox
        {
            Dock = DockStyle.Fill,
            ReadOnly = true,
            BorderStyle = BorderStyle.None,
            BackColor = Theme.Surface,
            ForeColor = Theme.Text,
            Font = Theme.Content,
            DetectUrls = false,
            ScrollBars = RichTextBoxScrollBars.Vertical,
        };
        Theme.UseDarkScrollBars(_view);
        var viewArea = new Panel { Dock = DockStyle.Fill, Padding = new Padding(22, 16, 6, 8), BackColor = Theme.Surface };
        viewArea.Controls.Add(_view);

        _sendButton = UiFactory.TextButton("", (_, _) => SendToTodos());
        var copyButton = UiFactory.TextButton("복사", (_, _) => CopyMarkdown());
        var transcriptButton = UiFactory.TextButton("원문", (_, _) => OpenPath(_pipeline.PathOf(_meeting, MeetingPipeline.TranscriptFile)));
        var folderButton = UiFactory.TextButton("폴더", (_, _) => OpenPath(_pipeline.FolderOf(_meeting)));
        var footer = UiFactory.Footer(out _status, folderButton, transcriptButton, copyButton, _sendButton);
        footer.BackColor = Theme.Background;
        foreach (Control c in footer.Controls) c.BackColor = Theme.Background;

        UiFactory.AddDocked(this, footer, viewArea);

        UpdateSendButton();
        _status.Text = "복사하면 마크다운 (노션에 그대로 붙여넣기)";
        Render();
    }

    private void Render()
    {
        var v = _view;
        v.Clear();
        var titleFont = new Font(Theme.Content.FontFamily, 15f * (float)Theme.TextScale, FontStyle.Bold);
        var headFont = new Font(Theme.Content.FontFamily, 11f * (float)Theme.TextScale, FontStyle.Bold);

        Append(_notes.Title.Length > 0 ? _notes.Title : _meeting.DisplayTitle, titleFont, Theme.Text);
        Append($"{_meeting.StartedAt:yyyy-MM-dd HH:mm} · {_meeting.DurationText}", Theme.ContentSmall, Theme.TextDim);
        Blank();

        Heading("요약");
        Append(_notes.Summary, Theme.Content, Theme.Text);

        if (_notes.Decisions.Count > 0)
        {
            Heading("결정 사항");
            foreach (var d in _notes.Decisions) Bullet("✓", d, Theme.Accent);
        }

        if (_notes.ActionItems.Count > 0)
        {
            Heading("할 일");
            foreach (var a in _notes.ActionItems)
            {
                string meta = string.Join(" · ", new[] { a.Owner, a.DueDate?.ToString("M'/'d") ?? "" }
                    .Where(s => !string.IsNullOrWhiteSpace(s)));
                Bullet("☐", a.Task + (meta.Length > 0 ? "   " : ""), Theme.Warn, meta);
            }
        }

        foreach (var t in _notes.Topics)
        {
            Heading(t.Heading);
            foreach (var p in t.Points) Bullet("•", p, Theme.TextDim);
        }

        if (_notes.OpenQuestions.Count > 0)
        {
            Heading("남은 질문");
            foreach (var q in _notes.OpenQuestions) Bullet("?", q, Theme.Danger);
        }

        v.SelectionStart = 0;
        v.ScrollToCaret();

        void Heading(string text) { Blank(); Append(text, headFont, Theme.Accent); }
        void Blank() => Append("", Theme.ContentSmall, Theme.Text);

        void Bullet(string mark, string text, Color markColor, string meta = "")
        {
            v.SelectionIndent = 0;
            v.SelectionHangingIndent = v.LogicalToDeviceUnits(18);
            Write($"{mark}  ", Theme.Content, markColor);
            Write(text, Theme.Content, Theme.Text);
            if (meta.Length > 0) Write(meta, Theme.ContentSmall, Theme.TextDim);
            Write("\n", Theme.Content, Theme.Text);
            v.SelectionHangingIndent = 0;
        }

        void Append(string text, Font font, Color color) => Write(text + "\n", font, color);

        void Write(string text, Font font, Color color)
        {
            v.SelectionStart = v.TextLength;
            v.SelectionLength = 0;
            v.SelectionFont = font;
            v.SelectionColor = color;
            v.AppendText(text);
        }
    }

    private void UpdateSendButton()
    {
        int n = _notes.ActionItems.Count;
        _sendButton.Text = n == 0 ? "할 일 없음" : _meeting.ActionItemsSent > 0 ? $"할 일 보냄 ✓ ({n})" : $"할 일로 보내기 ({n})";
        _sendButton.Enabled = n > 0;
        _sendButton.ForeColor = n == 0 ? Theme.TextDim : _meeting.ActionItemsSent > 0 ? Theme.TextDim : Theme.Accent;
    }

    private void SendToTodos()
    {
        int sent = _sendToTodos(_meeting, _notes, this);
        if (sent > 0) _status.Text = $"할 일 {sent}개를 할 일 탭에 추가했습니다";
        UpdateSendButton();
    }

    private void CopyMarkdown()
    {
        Clipboard.SetText(_notes.ToMarkdown(_meeting));
        _status.Text = $"복사됨 {DateTime.Now:HH:mm:ss}";
    }

    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message, Program.WindowTitle); }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Escape: Close(); return true;
            case Keys.Control | Keys.Shift | Keys.C: CopyMarkdown(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }
}
