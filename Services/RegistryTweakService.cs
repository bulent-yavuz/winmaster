using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// tweaks.json içindeki ayarları okur/uygular. HER değişiklikten önce etkilenen değerlerin
/// hem JSON (geri yükleme için) hem .REG (elle içe aktarma için) yedeğini alır.
/// </summary>
public sealed class RegistryTweakService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // ------------------------------------------------------------------ yardımcılar

    public static RegistryKey OpenBase(string hive) => hive.ToUpperInvariant() switch
    {
        "HKCU" => RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default),
        "HKLM" => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64),
        "HKCR" => RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, RegistryView.Default),
        "HKU" => RegistryKey.OpenBaseKey(RegistryHive.Users, RegistryView.Default),
        _ => throw new ArgumentException("Bilinmeyen kök anahtar: " + hive)
    };

    public static string FullHiveName(string hive) => hive.ToUpperInvariant() switch
    {
        "HKCU" => "HKEY_CURRENT_USER",
        "HKLM" => "HKEY_LOCAL_MACHINE",
        "HKCR" => "HKEY_CLASSES_ROOT",
        "HKU" => "HKEY_USERS",
        _ => hive
    };

    public static string FullPath(string hive, string path) => FullHiveName(hive) + "\\" + path;

    /// <summary>JSON'daki değeri karşılaştırılabilir metne çevirir. null = değer yok.</summary>
    public static string? Canonical(JsonElement? value, string type)
    {
        if (value is null) return null;
        var v = value.Value;
        switch (v.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return null;
            case JsonValueKind.Number:
                if (type.Equals("DWord", StringComparison.OrdinalIgnoreCase))
                    return unchecked((uint)v.GetInt64()).ToString(CultureInfo.InvariantCulture);
                return v.GetInt64().ToString(CultureInfo.InvariantCulture);
            case JsonValueKind.String:
                return v.GetString() ?? "";
            case JsonValueKind.True:
                return "1";
            case JsonValueKind.False:
                return "0";
            default:
                return v.GetRawText();
        }
    }

    private static string CanonicalFromRegistry(object raw) => raw switch
    {
        int i => unchecked((uint)i).ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        string s => s,
        string[] arr => string.Join("\n", arr),
        byte[] bytes => Convert.ToHexString(bytes),
        _ => raw.ToString() ?? ""
    };

    /// <summary>Değerin şu anki halini okur. Değer yoksa null döner.</summary>
    public string? ReadCurrent(RegistryActionDef action)
    {
        try
        {
            using var root = OpenBase(action.Hive);
            using var key = root.OpenSubKey(action.Path, false);
            var raw = key?.GetValue(action.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return raw == null ? null : CanonicalFromRegistry(raw);
        }
        catch
        {
            return null;
        }
    }

    public static string DisplayValue(string? canonical, string type)
    {
        if (canonical == null) return "(değer yok)";
        if (canonical.Length == 0) return "(boş metin)";
        if (type.Equals("DWord", StringComparison.OrdinalIgnoreCase) && uint.TryParse(canonical, out var u) && u > 9)
            return $"{u} (0x{u:X})";
        return canonical;
    }

    /// <summary>Ayarın tüm değerleri "açık" halindeyse true.</summary>
    public bool IsApplied(TweakDefinition tweak)
    {
        if (tweak.Actions.Count == 0) return false;
        foreach (var action in tweak.Actions)
        {
            var current = ReadCurrent(action);
            var wanted = Canonical(action.EnabledValue, action.Type);
            if (!string.Equals(current, wanted, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    // ------------------------------------------------------------------ uygulama

    /// <summary>Ayarı açar (enable=true) ya da Windows varsayılanına döndürür. Yedek dosyasının yolunu döndürür.</summary>
    public string Apply(TweakDefinition tweak, bool enable)
    {
        var backup = CreateBackup(tweak.Actions.Select(a => (a.Hive, a.Path, a.Name)),
            $"{(enable ? "AÇ" : "VARSAYILAN")}: {tweak.Name}", tweak.Id);

        foreach (var action in tweak.Actions)
        {
            var target = Canonical(enable ? action.EnabledValue : action.DefaultValue, action.Type);
            using var root = OpenBase(action.Hive);

            if (target == null)
            {
                using (var key = root.OpenSubKey(action.Path, true))
                {
                    if (key != null && key.GetValue(action.Name) != null)
                        key.DeleteValue(action.Name, false);
                }

                if (!enable && !string.IsNullOrWhiteSpace(action.DeleteKeyOnDefault))
                    root.DeleteSubKeyTree(action.DeleteKeyOnDefault, false);
                continue;
            }

            using var writable = root.CreateSubKey(action.Path, true)
                                 ?? throw new InvalidOperationException("Anahtar oluşturulamadı: " + action.Path);
            WriteValue(writable, action.Name, action.Type, target);
        }

        return backup;
    }

    private static void WriteValue(RegistryKey key, string name, string type, string canonical)
    {
        switch (type.ToLowerInvariant())
        {
            case "dword":
                key.SetValue(name, unchecked((int)uint.Parse(canonical, CultureInfo.InvariantCulture)), RegistryValueKind.DWord);
                break;
            case "qword":
                key.SetValue(name, long.Parse(canonical, CultureInfo.InvariantCulture), RegistryValueKind.QWord);
                break;
            case "expandstring":
                key.SetValue(name, canonical, RegistryValueKind.ExpandString);
                break;
            case "multistring":
                key.SetValue(name, canonical.Split('\n'), RegistryValueKind.MultiString);
                break;
            case "binary":
                key.SetValue(name, Convert.FromHexString(canonical), RegistryValueKind.Binary);
                break;
            default:
                key.SetValue(name, canonical, RegistryValueKind.String);
                break;
        }
    }

    // ------------------------------------------------------------------ yedekleme

    /// <summary>Verilen değerlerin şu anki halini JSON + REG olarak kaydeder.</summary>
    public string CreateBackup(IEnumerable<(string Hive, string Path, string Name)> values, string title, string tag)
    {
        var backup = new RegistryBackup { CreatedAt = DateTime.Now, Title = title };

        foreach (var (hive, path, name) in values)
        {
            var entry = new RegistryBackupEntry { Hive = hive, Path = path, Name = name };
            try
            {
                using var root = OpenBase(hive);
                using var key = root.OpenSubKey(path, false);
                entry.KeyExisted = key != null;
                var raw = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw != null && key != null)
                {
                    entry.Existed = true;
                    entry.Kind = key.GetValueKind(name).ToString();
                    entry.Value = CanonicalFromRegistry(raw);
                }
            }
            catch
            {
                // okunamayan değer "yoktu" olarak kaydedilir
            }
            backup.Entries.Add(entry);
        }

        var safeTag = string.Concat(tag.Split(Path.GetInvalidFileNameChars()));
        var baseName = $"{backup.CreatedAt:yyyyMMdd_HHmmss_fff}_{safeTag}";
        var jsonPath = Path.Combine(AppPaths.BackupDir, baseName + ".json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(backup, JsonOptions), Encoding.UTF8);
        File.WriteAllText(Path.ChangeExtension(jsonPath, ".reg"), BuildRegFile(backup), Encoding.Unicode);
        return jsonPath;
    }

    /// <summary>Katalogdaki tüm ayarların tek seferde anlık görüntüsünü alır.</summary>
    public string CreateFullSnapshot(IEnumerable<TweakDefinition> tweaks)
    {
        var values = tweaks.SelectMany(t => t.Actions).Select(a => (a.Hive, a.Path, a.Name)).Distinct().ToList();
        return CreateBackup(values, $"Tam anlık görüntü ({values.Count} değer)", "TAM_YEDEK");
    }

    private static string BuildRegFile(RegistryBackup backup)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Windows Registry Editor Version 5.00");
        sb.AppendLine();
        sb.AppendLine($"; WinMaster Pro yedeği - {backup.CreatedAt:dd.MM.yyyy HH:mm:ss}");
        sb.AppendLine($"; {backup.Title}");
        sb.AppendLine("; Bu dosyaya çift tıklayarak değerleri değişiklikten önceki haline döndürebilirsiniz.");
        sb.AppendLine();

        foreach (var group in backup.Entries.GroupBy(e => FullPath(e.Hive, e.Path)))
        {
            sb.AppendLine($"[{group.Key}]");
            foreach (var e in group)
            {
                var name = e.Name.Length == 0 ? "@" : "\"" + Escape(e.Name) + "\"";
                sb.AppendLine(name + "=" + (e.Existed ? RegData(e) : "-"));
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string Hex(byte[] bytes) => string.Join(",", bytes.Select(b => b.ToString("x2")));

    private static string RegData(RegistryBackupEntry e)
    {
        var value = e.Value ?? "";
        switch (e.Kind)
        {
            case nameof(RegistryValueKind.DWord):
                return "dword:" + uint.Parse(value, CultureInfo.InvariantCulture).ToString("x8");
            case nameof(RegistryValueKind.QWord):
                return "hex(b):" + Hex(BitConverter.GetBytes(long.Parse(value, CultureInfo.InvariantCulture)));
            case nameof(RegistryValueKind.ExpandString):
                return "hex(2):" + Hex(Encoding.Unicode.GetBytes(value + "\0"));
            case nameof(RegistryValueKind.MultiString):
                return "hex(7):" + Hex(Encoding.Unicode.GetBytes(string.Join("\0", value.Split('\n')) + "\0\0"));
            case nameof(RegistryValueKind.Binary):
                return "hex:" + Hex(Convert.FromHexString(value));
            default:
                return "\"" + Escape(value) + "\"";
        }
    }

    public List<BackupInfo> ListBackups()
    {
        var list = new List<BackupInfo>();
        foreach (var file in Directory.EnumerateFiles(AppPaths.BackupDir, "*.json"))
        {
            try
            {
                var backup = JsonSerializer.Deserialize<RegistryBackup>(File.ReadAllText(file, Encoding.UTF8));
                if (backup == null) continue;
                list.Add(new BackupInfo
                {
                    JsonPath = file,
                    RegPath = Path.ChangeExtension(file, ".reg"),
                    CreatedAt = backup.CreatedAt,
                    Title = backup.Title,
                    EntryCount = backup.Entries.Count
                });
            }
            catch
            {
                // bozuk yedek dosyası listelenmez
            }
        }
        return list.OrderByDescending(b => b.CreatedAt).ToList();
    }

    /// <summary>Yedekteki değerleri kayıt defterine geri yazar. Geri yüklemeden önce de yedek alınır.</summary>
    public int Restore(BackupInfo info)
    {
        var backup = JsonSerializer.Deserialize<RegistryBackup>(File.ReadAllText(info.JsonPath, Encoding.UTF8))
                     ?? throw new InvalidDataException("Yedek dosyası okunamadı.");

        CreateBackup(backup.Entries.Select(e => (e.Hive, e.Path, e.Name)),
            "Geri yükleme öncesi: " + backup.Title, "GERI_YUKLEME_ONCESI");

        int restored = 0;
        foreach (var e in backup.Entries)
        {
            using var root = OpenBase(e.Hive);
            if (e.Existed && e.Value != null)
            {
                using var key = root.CreateSubKey(e.Path, true);
                WriteValue(key, e.Name, e.Kind ?? "String", e.Value);
            }
            else
            {
                using (var key = root.OpenSubKey(e.Path, true))
                {
                    if (key != null && key.GetValue(e.Name) != null) key.DeleteValue(e.Name, false);
                }

                if (!e.KeyExisted)
                {
                    // Anahtar yedek anında yoktu: boş kaldıysa onu da kaldır.
                    bool empty;
                    using (var key = root.OpenSubKey(e.Path, false))
                        empty = key != null && key.SubKeyCount == 0 && key.ValueCount == 0;
                    if (empty) root.DeleteSubKey(e.Path, false);
                }
            }
            restored++;
        }
        return restored;
    }

    public void DeleteBackup(BackupInfo info)
    {
        if (File.Exists(info.JsonPath)) File.Delete(info.JsonPath);
        if (File.Exists(info.RegPath)) File.Delete(info.RegPath);
    }

    // ------------------------------------------------------------------ Regedit'te aç

    /// <summary>
    /// Regedit'i doğrudan verilen anahtarda açar. Anahtar yoksa var olan en yakın üst anahtara gider.
    /// (Regedit son konumu LastKey değerinden okur; /m ile yeni pencere açılır.)
    /// </summary>
    public void OpenInRegedit(string hive, string path)
    {
        var existing = path;
        using (var root = OpenBase(hive))
        {
            while (existing.Length > 0)
            {
                using var key = root.OpenSubKey(existing, false);
                if (key != null) break;
                var cut = existing.LastIndexOf('\\');
                existing = cut < 0 ? "" : existing[..cut];
            }
        }

        var target = existing.Length == 0 ? FullHiveName(hive) : FullPath(hive, existing);
        using (var applet = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit", true))
        {
            applet.SetValue("LastKey", target, RegistryValueKind.String);
        }

        Process.Start(new ProcessStartInfo("regedit.exe", "/m") { UseShellExecute = true });
    }
}
