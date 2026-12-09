using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Kkeujeok.Model;

namespace Kkeujeok.Storage;

/// <summary>
/// %APPDATA%\Kkeujeok\data.json 에 상태를 저장/로드한다.
/// 저장은 임시 파일에 쓴 뒤 교체하고, 직전 파일은 data.json.bak 으로 남긴다.
/// 예전 이름(SideDash) 폴더에 데이터가 있으면 처음 한 번 복사해 온다 (원본은 그대로 둠).
/// </summary>
public sealed class DataStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // 한글을 그대로 저장
    };

    public string FilePath { get; }

    /// <summary>%APPDATA%\Kkeujeok (회의 녹음, 음성인식 모델도 이 아래).</summary>
    public string DataDir => Path.GetDirectoryName(FilePath);
    private string BackupPath => FilePath + ".bak";

    /// <summary>로드 중 문제가 있었으면 사용자에게 보여줄 메시지.</summary>
    public string LoadWarning { get; private set; }

    public DataStore()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string dir = Path.Combine(appData, "Kkeujeok");
        Directory.CreateDirectory(dir);
        FilePath = Path.Combine(dir, "data.json");

        MigrateFromOldName(Path.Combine(appData, "SideDash"));
    }

    private void MigrateFromOldName(string oldDir)
    {
        string oldFile = Path.Combine(oldDir, "data.json");
        if (File.Exists(FilePath) || !File.Exists(oldFile)) return;

        File.Copy(oldFile, FilePath);
        string oldBackup = oldFile + ".bak";
        if (File.Exists(oldBackup)) File.Copy(oldBackup, BackupPath, overwrite: true);
    }

    public DashData Load()
    {
        DashData data = null;

        if (File.Exists(FilePath))
        {
            data = TryRead(FilePath);
            if (data == null)
            {
                // 깨진 파일은 지우지 않고 따로 보관한 뒤 백업에서 복구 시도
                string broken = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                File.Copy(FilePath, broken, overwrite: true);
                data = File.Exists(BackupPath) ? TryRead(BackupPath) : null;
                LoadWarning = data != null
                    ? $"data.json 을 읽지 못해 백업에서 복구했습니다.\n원본 보관: {broken}"
                    : $"data.json 을 읽지 못해 빈 상태로 시작합니다.\n원본 보관: {broken}";
            }
        }

        data ??= new DashData();
        data.Normalize();
        return data;
    }

    public void Save(DashData data)
    {
        string json = JsonSerializer.Serialize(data, JsonOptions);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (File.Exists(FilePath))
            File.Replace(tmp, FilePath, BackupPath);
        else
            File.Move(tmp, FilePath);
    }

    private static DashData TryRead(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<DashData>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
