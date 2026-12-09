using Kkeujeok.Native;
using Kkeujeok.Storage;
using Kkeujeok.UI;

namespace Kkeujeok;

internal static class Program
{
    /// <summary>창 제목 겸 앱 표시 이름. (실행 파일/폴더 이름은 영문 Kkeujeok)</summary>
    public const string WindowTitle = "Kkeujeok · 통합 업무 관리";

    [STAThread]
    private static void Main()
    {
        // 한 번에 하나만 실행: 이미 떠 있으면 그 창을 앞으로 가져온다.
        using var mutex = new Mutex(true, "Kkeujeok.SingleInstance", out bool isFirstInstance);
        if (!isFirstInstance)
        {
            NativeMethods.BringWindowToFront(WindowTitle);
            return;
        }

        ApplicationConfiguration.Initialize();
        var store = new DataStore();
        // 일정 유형·월간보고 분류 등 사람마다 다른 설정 (%APPDATA%\Kkeujeok\profile.json)
        string warning = Kkeujeok.Model.Profile.Load(store.DataDir);
        if (warning != null) MessageBox.Show(warning, WindowTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        Application.Run(new MainForm(store));
    }
}
