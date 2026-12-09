using System.Text.RegularExpressions;
using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>
/// 클립보드 탭: 복사했던 글을 최신순으로 쌓아두고, 누르면 다시 복사한다.
/// 고정한 항목은 맨 위에 두고 지우기·개수 제한에서 뺀다.
/// </summary>
internal sealed class ClipboardPanel : Panel
{
    private const int MaxUnpinned = 200;
    private const int MaxLength = 100_000; // 이보다 긴 글은 기록하지 않는다

    private readonly List<ClipItem> _clips;
    private readonly Action _save;
    private readonly Action<string> _sendToMemo;
    private readonly Action<string> _sendToTodo;

    private readonly ClipboardWatcher _watcher = new();
    private readonly TextBox _search = new();
    private readonly ListBox _list;
    private readonly Label _emptyLabel;
    private readonly Label _status;
    private readonly ContextMenuStrip _menu = new();
    private readonly ToolTip _tips = new() { InitialDelay = 600, AutoPopDelay = 20000 };
    private readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 2000 };
    private int _tipIndex = -1;

    public ClipboardPanel(List<ClipItem> clips, Action save, Action<string> sendToMemo, Action<string> sendToTodo)
    {
        _clips = clips;
        _save = save;
        _sendToMemo = sendToMemo;
        _sendToTodo = sendToTodo;
        BackColor = Theme.Surface;

        _search.TextChanged += (_, _) => ReloadList();
        _search.KeyDown += OnSearchKeyDown;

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
        _list.DrawItem += DrawClip;
        _list.MouseClick += (_, e) =>
        {
            int i = _list.IndexFromPoint(e.Location);
            if (i >= 0 && i < _list.Items.Count) CopyBack((ClipItem)_list.Items[i]);
        };
        _list.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Right) return;
            int i = _list.IndexFromPoint(e.Location);
            if (i >= 0 && i < _list.Items.Count) _list.SelectedIndex = i;
        };
        _list.MouseMove += OnListMouseMove;
        _list.KeyDown += OnListKeyDown;
        _list.Resize += (_, _) => _list.Invalidate();

        _menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        _menu.ForeColor = Theme.Text;
        _menu.Opening += BuildMenu;
        _list.ContextMenuStrip = _menu;

        _emptyLabel = new Label
        {
            Dock = DockStyle.Fill,
            ForeColor = Theme.TextDim,
            TextAlign = ContentAlignment.MiddleCenter,
            Text = "복사한 글이 여기 쌓입니다.\n누르면 다시 복사",
        };
        var listHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface };
        listHost.Controls.Add(_list);
        listHost.Controls.Add(_emptyLabel);

        var footer = UiFactory.Footer(out _status, UiFactory.TextButton("지우기", (_, _) => ClearUnpinned()));
        _tips.SetToolTip(_status, "누르면 복사 · 우클릭: 고정, 메모·할 일로 보내기, 삭제");

        UiFactory.AddDocked(this, UiFactory.InputRow(_search, "검색"), footer, listHost);

        _statusTimer.Tick += (_, _) => { _statusTimer.Stop(); UpdateStatus(); };
        _watcher.TextCopied += OnTextCopied;
        ReloadList();
    }

    // ───────────────────────── 기록 ─────────────────────────

    private void OnTextCopied(string text)
    {
        if (text.Length > MaxLength) return;

        // 같은 글을 다시 복사하면 새로 쌓지 않고 맨 위로 올린다 (고정 여부는 유지)
        var existing = _clips.FirstOrDefault(c => c.Text == text);
        if (existing != null) _clips.Remove(existing);
        var item = existing ?? new ClipItem { Text = text };
        item.CopiedAt = DateTime.Now;
        _clips.Insert(0, item);

        var overflow = _clips.Where(c => !c.Pinned).Skip(MaxUnpinned).ToList();
        foreach (var old in overflow) _clips.Remove(old);

        ReloadList();
        _save();
    }

    private void CopyBack(ClipItem item)
    {
        try
        {
            Clipboard.SetText(item.Text, TextDataFormat.UnicodeText);
            ShowStatus("복사했어요");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            ShowStatus("클립보드를 다른 프로그램이 쓰는 중이에요. 다시 눌러 주세요");
        }
    }

    private void TogglePin(ClipItem item)
    {
        item.Pinned = !item.Pinned;
        ReloadList();
        _save();
    }

    private void Delete(ClipItem item)
    {
        int index = _list.SelectedIndex;
        _clips.Remove(item);
        ReloadList();
        if (_list.Items.Count > 0) _list.SelectedIndex = Math.Min(Math.Max(index, 0), _list.Items.Count - 1);
        _save();
    }

    private void ClearUnpinned()
    {
        int count = _clips.Count(c => !c.Pinned);
        if (count == 0) return;
        var answer = MessageBox.Show(FindForm(), $"고정하지 않은 {count}개를 지울까요?", Program.WindowTitle,
                                     MessageBoxButtons.YesNo, MessageBoxIcon.Question);
        if (answer != DialogResult.Yes) return;
        _clips.RemoveAll(c => !c.Pinned);
        ReloadList();
        _save();
    }

    // ───────────────────────── 목록 ─────────────────────────

    private void ReloadList()
    {
        string query = _search.Text.Trim();
        var shown = _clips
            .Where(c => query.Length == 0 || c.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .OrderByDescending(c => c.Pinned)
            .ThenByDescending(c => c.CopiedAt);

        var selected = _list.SelectedItem;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var c in shown) _list.Items.Add(c);
        if (selected != null && _list.Items.Contains(selected)) _list.SelectedItem = selected;
        _list.EndUpdate();

        bool empty = _list.Items.Count == 0;
        _emptyLabel.Text = query.Length > 0 ? "찾는 글이 없습니다." : "복사한 글이 여기 쌓입니다.\n누르면 다시 복사";
        _emptyLabel.Visible = empty;
        _list.Visible = !empty;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        if (_statusTimer.Enabled) return;
        int pinned = _clips.Count(c => c.Pinned);
        _status.Text = _clips.Count == 0 ? "" : pinned > 0 ? $"{_clips.Count}개 · 고정 {pinned}" : $"{_clips.Count}개";
    }

    private void ShowStatus(string text)
    {
        _status.Text = text;
        _statusTimer.Stop();
        _statusTimer.Start();
    }

    private static readonly Regex Spaces = new(@"\s+");

    /// <summary>목록에 보일 한 줄: 줄바꿈·연속 공백을 하나로.</summary>
    private static string Preview(string text)
    {
        string head = text.Length > 300 ? text[..300] : text;
        return Spaces.Replace(head, " ").Trim();
    }

    private void DrawClip(object sender, DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= _list.Items.Count) return;
        var c = (ClipItem)_list.Items[e.Index];
        var g = e.Graphics;
        var r = e.Bounds;
        bool selected = (e.State & DrawItemState.Selected) != 0;

        using (var bg = new SolidBrush(selected ? Theme.Selected : Theme.Surface))
            g.FillRectangle(bg, r);

        int pad = _list.LogicalToDeviceUnits(14);
        int lineH = r.Height / 2;
        var textRect = new Rectangle(r.Left + pad, r.Top + _list.LogicalToDeviceUnits(5), r.Width - pad * 2, lineH);
        var metaRect = new Rectangle(r.Left + pad, r.Top + lineH, r.Width - pad * 2, lineH - _list.LogicalToDeviceUnits(4));

        const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                      TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, Preview(c.Text), Theme.Content, textRect, Theme.Text, flags);

        string when = c.CopiedAt.Date == DateTime.Today ? c.CopiedAt.ToString("HH:mm")
                    : c.CopiedAt.Date == DateTime.Today.AddDays(-1) ? c.CopiedAt.ToString("어제 HH:mm")
                    : c.CopiedAt.ToString("M'/'d HH:mm");
        int lines = c.Text.Count(ch => ch == '\n') + 1;
        string meta = lines > 1 ? $"{when} · {lines}줄" : $"{when} · {c.Text.Length}자";
        if (c.Pinned) meta = "고정 · " + meta;
        TextRenderer.DrawText(g, meta, Theme.ContentSmall, metaRect, c.Pinned ? Theme.Accent : Theme.TextDim, flags);

        using var pen = new Pen(Theme.Separator);
        g.DrawLine(pen, r.Left + pad, r.Bottom - 1, r.Right - pad, r.Bottom - 1);
    }

    /// <summary>마우스를 올리면 전체 내용을 (길면 앞부분만) 보여준다.</summary>
    private void OnListMouseMove(object sender, MouseEventArgs e)
    {
        int i = _list.IndexFromPoint(e.Location);
        if (i == _tipIndex) return;
        _tipIndex = i;
        if (i < 0 || i >= _list.Items.Count) { _tips.SetToolTip(_list, null); return; }
        string text = ((ClipItem)_list.Items[i]).Text;
        _tips.SetToolTip(_list, text.Length > 600 ? text[..600] + " …" : text);
    }

    private ClipItem Selected => _list.SelectedItem as ClipItem;

    private void BuildMenu(object sender, System.ComponentModel.CancelEventArgs e)
    {
        _menu.Items.Clear();
        var item = Selected;
        if (item == null) { e.Cancel = true; return; }

        _menu.Items.Add("복사", null, (_, _) => CopyBack(item));
        _menu.Items.Add(item.Pinned ? "고정 해제" : "고정", null, (_, _) => TogglePin(item));
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("메모에 붙이기", null, (_, _) => { _sendToMemo(item.Text); ShowStatus("메모에 붙였어요"); });
        _menu.Items.Add("할 일로 추가", null, (_, _) => { _sendToTodo(Preview(item.Text)); ShowStatus("할 일에 추가했어요"); });
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add("삭제", null, (_, _) => Delete(item));
        foreach (ToolStripItem i in _menu.Items) i.ForeColor = Theme.Text;
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        var item = Selected;
        if (item == null) return;
        switch (e.KeyCode)
        {
            case Keys.Enter: CopyBack(item); e.SuppressKeyPress = true; break;
            case Keys.Delete: Delete(item); e.SuppressKeyPress = true; break;
            case Keys.P when e.Control: TogglePin(item); e.SuppressKeyPress = true; break;
        }
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.KeyCode)
        {
            case Keys.Down when _list.Visible:
                _list.Focus();
                if (_list.SelectedIndex < 0) _list.SelectedIndex = 0;
                e.SuppressKeyPress = true;
                break;
            case Keys.Enter when _list.Items.Count > 0:
                CopyBack((ClipItem)_list.Items[Math.Max(0, _list.SelectedIndex)]);
                e.SuppressKeyPress = true;
                break;
            case Keys.Escape:
                _search.Clear();
                e.SuppressKeyPress = true;
                break;
        }
    }

    public void ApplyTextScale()
    {
        _list.ItemHeight = Math.Min(255, _list.LogicalToDeviceUnits(Theme.Scaled(52)));
        _list.Invalidate();
    }

    public void FocusSearch() => _search.Focus();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _watcher.Dispose();
            _menu.Dispose();
            _tips.Dispose();
            _statusTimer.Dispose();
        }
        base.Dispose(disposing);
    }
}
