namespace WinMasterPro.Models;

/// <summary>Bir değişiklikten ÖNCE alınan kayıt defteri anlık görüntüsü (JSON olarak saklanır).</summary>
public sealed class RegistryBackup
{
    public DateTime CreatedAt { get; set; }
    public string Title { get; set; } = "";
    public List<RegistryBackupEntry> Entries { get; set; } = new();
}

public sealed class RegistryBackupEntry
{
    public string Hive { get; set; } = "";
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Yedek alınırken anahtar var mıydı?</summary>
    public bool KeyExisted { get; set; }

    /// <summary>Yedek alınırken değer var mıydı?</summary>
    public bool Existed { get; set; }

    /// <summary>RegistryValueKind adı (DWord, String ...).</summary>
    public string? Kind { get; set; }

    /// <summary>Metne çevrilmiş değer. Binary = hex, MultiString = satır satır.</summary>
    public string? Value { get; set; }
}

/// <summary>Yedek yöneticisi listesinde gösterilen satır.</summary>
public sealed class BackupInfo
{
    public string JsonPath { get; set; } = "";
    public string RegPath { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public string Title { get; set; } = "";
    public int EntryCount { get; set; }
    public string CreatedText => CreatedAt.ToString("dd.MM.yyyy HH:mm:ss");
    public string FileName => System.IO.Path.GetFileName(JsonPath);
}
