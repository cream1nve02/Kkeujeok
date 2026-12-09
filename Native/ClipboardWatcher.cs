using System.Runtime.InteropServices;

namespace Kkeujeok.Native;

/// <summary>
/// 클립보드에 새 글이 복사될 때마다 알려준다 (AddClipboardFormatListener).
/// 비밀번호 관리자처럼 "기록하지 말라"고 표시한 내용은 건너뛴다.
/// </summary>
internal sealed class ClipboardWatcher : NativeWindow, IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);

    private static readonly uint ExcludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint ViewerIgnoreFormat = RegisterClipboardFormat("Clipboard Viewer Ignore");
    private const string HistoryFormat = "CanIncludeInClipboardHistory";

    // 복사한 프로그램이 클립보드를 다 채울 틈을 주고, 연속 알림은 한 번으로 묶는다
    private readonly System.Windows.Forms.Timer _settle = new() { Interval = 150 };
    private int _retries;

    public event Action<string> TextCopied;

    public ClipboardWatcher()
    {
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE: 보이지 않는 메시지 전용 창
        AddClipboardFormatListener(Handle);
        _settle.Tick += (_, _) => ReadClipboard();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_CLIPBOARDUPDATE)
        {
            _retries = 0;
            _settle.Stop();
            _settle.Start();
            return;
        }
        base.WndProc(ref m);
    }

    private void ReadClipboard()
    {
        _settle.Stop();
        try
        {
            if (IsPrivate() || !Clipboard.ContainsText()) return;
            string text = Clipboard.GetText(TextDataFormat.UnicodeText);
            if (!string.IsNullOrWhiteSpace(text)) TextCopied?.Invoke(text);
        }
        catch (ExternalException)
        {
            // 다른 프로그램이 아직 클립보드를 잡고 있다: 잠깐 뒤 다시
            if (++_retries <= 3) _settle.Start();
        }
    }

    private static bool IsPrivate()
    {
        if (IsClipboardFormatAvailable(ExcludeFormat) || IsClipboardFormatAvailable(ViewerIgnoreFormat)) return true;
#pragma warning disable WFDEV005 // 셸이 정한 원시 형식(DWORD)이라 TryGetData<T> 로는 읽을 수 없다
        object raw = Clipboard.GetData(HistoryFormat);
#pragma warning restore WFDEV005
        if (raw is MemoryStream stream && stream.Length >= 4)
        {
            var bytes = new byte[4];
            stream.Read(bytes, 0, 4);
            return BitConverter.ToInt32(bytes, 0) == 0;
        }
        return false;
    }

    public void Dispose()
    {
        _settle.Dispose();
        if (Handle != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(Handle);
            DestroyHandle();
        }
    }
}
