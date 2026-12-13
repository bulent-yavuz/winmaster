using System.Diagnostics;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Win32;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Windows açılışında çalışan her şeyi tarar: Kayıt Defteri Run anahtarları, Başlangıç klasörleri,
/// Görev Zamanlayıcı görevleri ve otomatik başlayan servisler. Hedef dosyası diskte olmayan kayıtları
/// "bozuk/yetim" olarak işaretler; kayıtları devre dışı bırakabilir ve (yedek alarak) silebilir.
/// </summary>
public sealed class StartupScannerService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"Software\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string Run32Key = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedBase = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";
    private const string ServicesKey = @"SYSTEM\CurrentControlSet\Services";

    private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    private static readonly string TasksRoot = Path.Combine(WinDir, "System32", "Tasks");

    private static readonly Regex ExecutableRegex = new(
        @"^(.+?\.(exe|dll|bat|cmd|com|scr|vbs|js|ps1|msc|lnk|cpl))(\s|,|$)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly RegistryTweakService _registry;

    public StartupScannerService(RegistryTweakService registry)
    {
        _registry = registry;
    }

    // ================================================================== TARAMA

    public Task<List<StartupEntry>> ScanAsync(bool includeMicrosoft, IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var list = new List<StartupEntry>();

            progress?.Report("Kayıt defteri Run anahtarları taranıyor...");
            Safe(() => ScanRunKey(list, "HKCU", RunKey, "Run", "Kayıt Defteri (HKCU Run)"));
            Safe(() => ScanRunKey(list, "HKLM", RunKey, "Run", "Kayıt Defteri (HKLM Run)"));
            Safe(() => ScanRunKey(list, "HKLM", Run32Key, "Run32", "Kayıt Defteri (HKLM Run 32-bit)"));
            Safe(() => ScanRunKey(list, "HKCU", RunOnceKey, "", "Kayıt Defteri (HKCU RunOnce)"));
            Safe(() => ScanRunKey(list, "HKLM", RunOnceKey, "", "Kayıt Defteri (HKLM RunOnce)"));
            ct.ThrowIfCancellationRequested();

            progress?.Report("Başlangıç klasörleri taranıyor...");
            Safe(() => ScanStartupFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                "HKCU", "Başlangıç Klasörü (Kullanıcı)"));
            Safe(() => ScanStartupFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup),
                "HKLM", "Başlangıç Klasörü (Tüm Kullanıcılar)"));
            ct.ThrowIfCancellationRequested();

            progress?.Report("Görev Zamanlayıcı taranıyor...");
            Safe(() => ScanTasks(list, includeMicrosoft, ct));
            ct.ThrowIfCancellationRequested();

            progress?.Report("Servisler taranıyor...");
            Safe(() => ScanServices(list, includeMicrosoft, ct));

            progress?.Report($"Tarama tamamlandı: {list.Count} kayıt.");
            return list
                .OrderByDescending(e => e.IsBroken)
                .ThenByDescending(e => e.IsUnsigned)
                .ThenBy(e => e.Source)
                .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }, ct);
    }

    private static void Safe(Action action)
    {
        try
        {
            action();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // tek bir kaynağın okunamaması taramanın tamamını durdurmamalı
        }
    }

    private void ScanRunKey(List<StartupEntry> list, string hive, string path, string approvedSubKey, string sourceText)
    {
        using var root = RegistryTweakService.OpenBase(hive);
        using var key = root.OpenSubKey(path, false);
        if (key == null) return;

        foreach (var name in key.GetValueNames())
        {
            if (string.IsNullOrEmpty(name)) continue;
            var command = key.GetValue(name)?.ToString() ?? "";
            var entry = new StartupEntry
            {
                Name = name,
                Source = StartupSource.RegistryRun,
                SourceText = sourceText,
                Location = RegistryTweakService.FullPath(hive, path),
                Command = command,
                Hive = hive,
                RegPath = path,
                ValueName = name,
                ApprovedSubKey = approvedSubKey,
                IsEnabled = approvedSubKey.Length == 0 || ReadApproved(hive, approvedSubKey, name)
            };
            Analyze(entry, command);
            list.Add(entry);
        }
    }

    private void ScanStartupFolder(List<StartupEntry> list, string folder, string hive, string sourceText)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;

        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;

            string command = file;
            if (Path.GetExtension(file).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                var (target, args) = ShortcutService.Resolve(file);
                // Hedefi çözülemeyen kısayol (ör. Store uygulaması) bozuk sayılmaz.
                command = target.Length > 0 ? $"\"{target}\" {args}".Trim() : file;
            }

            var entry = new StartupEntry
            {
                Name = Path.GetFileNameWithoutExtension(file),
                Source = StartupSource.StartupFolder,
                SourceText = sourceText,
                Location = folder,
                Command = command,
                Hive = hive,
                ValueName = fileName,
                ApprovedSubKey = "StartupFolder",
                ItemFile = file,
                IsEnabled = ReadApproved(hive, "StartupFolder", fileName)
            };
            Analyze(entry, command);
            list.Add(entry);
        }
    }

    private void ScanTasks(List<StartupEntry> list, bool includeMicrosoft, CancellationToken ct)
    {
        if (!Directory.Exists(TasksRoot)) return;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };

        foreach (var file in Directory.EnumerateFiles(TasksRoot, "*", options))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var relative = Path.GetRelativePath(TasksRoot, file);
                bool microsoftTask = relative.StartsWith("Microsoft\\", StringComparison.OrdinalIgnoreCase);

                var doc = XDocument.Load(file);
                var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
                var exec = doc.Descendants(ns + "Exec").FirstOrDefault();
                if (exec == null) continue; // COM işleyicili görevlerin dosya yolu yoktur

                var cmd = exec.Element(ns + "Command")?.Value.Trim() ?? "";
                var args = exec.Element(ns + "Arguments")?.Value.Trim() ?? "";
                if (cmd.Length == 0) continue;

                var settingsEnabled = doc.Descendants(ns + "Settings").Elements(ns + "Enabled").FirstOrDefault()?.Value;
                bool enabled = !string.Equals(settingsEnabled, "false", StringComparison.OrdinalIgnoreCase);

                string trigger = "Zamanlanmış";
                if (doc.Descendants(ns + "BootTrigger").Any()) trigger = "Sistem açılışı";
                else if (doc.Descendants(ns + "LogonTrigger").Any()) trigger = "Oturum açılışı";

                var quoted = cmd.StartsWith('"') ? cmd : "\"" + cmd + "\"";
                var entry = new StartupEntry
                {
                    Name = Path.GetFileName(file),
                    Source = StartupSource.ScheduledTask,
                    SourceText = $"Görev Zamanlayıcı ({trigger})",
                    Location = "\\" + relative,
                    Command = (cmd + " " + args).Trim(),
                    ItemFile = file,
                    TechnicalName = "\\" + relative,
                    IsEnabled = enabled
                };
                Analyze(entry, quoted);
                entry.IsMicrosoft = entry.IsMicrosoft || microsoftTask;

                if (!includeMicrosoft && entry.IsMicrosoft && !entry.IsBroken) continue;
                list.Add(entry);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // okunamayan / XML olmayan görev dosyası atlanır
            }
        }
    }

    private void ScanServices(List<StartupEntry> list, bool includeMicrosoft, CancellationToken ct)
    {
        var displayNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var sc in ServiceController.GetServices())
            {
                displayNames[sc.ServiceName] = sc.DisplayName;
                sc.Dispose();
            }
        }
        catch
        {
            // görünen adlar alınamazsa servis adı kullanılır
        }

        using var root = RegistryTweakService.OpenBase("HKLM");
        using var services = root.OpenSubKey(ServicesKey, false);
        if (services == null) return;

        foreach (var name in services.GetSubKeyNames())
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var key = services.OpenSubKey(name, false);
                if (key == null) continue;

                var type = Convert.ToInt32(key.GetValue("Type", 0));
                if ((type & 0x30) == 0) continue; // sürücüler hariç, yalnızca Win32 servisleri

                var start = Convert.ToInt32(key.GetValue("Start", 3));
                var imagePath = key.GetValue("ImagePath", "", RegistryValueOptions.None)?.ToString() ?? "";
                if (imagePath.Length == 0) continue;

                string command = imagePath;
                string analyzeTarget = imagePath;

                // svchost içinde çalışan servisin asıl dosyası ServiceDll'dir.
                if (imagePath.Contains("svchost", StringComparison.OrdinalIgnoreCase))
                {
                    using var parameters = key.OpenSubKey("Parameters", false);
                    var dll = parameters?.GetValue("ServiceDll")?.ToString() ?? key.GetValue("ServiceDll")?.ToString();
                    if (!string.IsNullOrWhiteSpace(dll)) analyzeTarget = "\"" + dll + "\"";
                }

                var entry = new StartupEntry
                {
                    Name = displayNames.TryGetValue(name, out var dn) && dn.Length > 0 ? dn : name,
                    Source = StartupSource.Service,
                    SourceText = start switch
                    {
                        2 => "Servis (Otomatik)",
                        3 => "Servis (El ile)",
                        4 => "Servis (Devre dışı)",
                        _ => "Servis"
                    },
                    Location = RegistryTweakService.FullPath("HKLM", ServicesKey + "\\" + name),
                    Command = command,
                    Hive = "HKLM",
                    RegPath = ServicesKey + "\\" + name,
                    TechnicalName = name,
                    IsEnabled = start != 4
                };
                Analyze(entry, analyzeTarget);

                // Otomatik başlayanlar + devre dışı bırakılmış üçüncü taraf servisler + tüm bozuklar listelenir.
                bool relevant = start == 2 || entry.IsBroken || (start == 4 && !entry.IsMicrosoft);
                if (!relevant) continue;
                if (!includeMicrosoft && entry.IsMicrosoft && !entry.IsBroken) continue;

                if (entry.Source == StartupSource.Service && start == 2 && entry.Impact == "Düşük") entry.Impact = "Orta";
                list.Add(entry);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // tek servis okunamadıysa atla
            }
        }
    }

    // ================================================================== ANALİZ

    /// <summary>Komuttan dosya yolunu çıkarır; varlığını, imzasını, yayıncısını ve tahmini etkisini doldurur.</summary>
    private static void Analyze(StartupEntry entry, string command)
    {
        var path = ExtractPath(command);
        entry.FilePath = path;

        if (path.Length == 0 || !File.Exists(path))
        {
            entry.IsBroken = true;
            entry.Signature = SignatureState.Unknown;
            entry.Publisher = "(dosya bulunamadı)";
            entry.Impact = "-";
            return;
        }

        // rundll32 / wscript gibi bir aracı program ise asıl hedef dosyayı da doğrula.
        var hostName = Path.GetFileName(path);
        if (hostName.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase) ||
            hostName.Equals("wscript.exe", StringComparison.OrdinalIgnoreCase) ||
            hostName.Equals("cscript.exe", StringComparison.OrdinalIgnoreCase))
        {
            var rest = RemainderAfter(command, path);
            var inner = ExtractPath(rest);
            if (inner.Length > 0 && Path.IsPathRooted(inner) && !File.Exists(inner))
            {
                entry.IsBroken = true;
                entry.FilePath = inner;
                entry.Publisher = "(hedef dosya bulunamadı)";
                entry.Impact = "-";
                return;
            }
        }

        string company = "";
        try
        {
            company = FileVersionInfo.GetVersionInfo(path).CompanyName?.Trim() ?? "";
        }
        catch
        {
            // sürüm bilgisi yok
        }

        try
        {
#pragma warning disable SYSLIB0057 // .NET 9+ için eskimiş; net8 hedefinde geçerli API
            using var cert = X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            entry.Signature = SignatureState.Signed;
            var subject = cert.Subject;
            var cn = Regex.Match(subject, @"CN=(?:""([^""]+)""|([^,]+))");
            var signer = cn.Success ? (cn.Groups[1].Success ? cn.Groups[1].Value : cn.Groups[2].Value).Trim() : subject;
            entry.Publisher = signer.Length > 0 ? signer : company;
        }
        catch
        {
            // Gömülü imza yok. Windows'un kendi dosyaları çoğunlukla katalog imzalıdır.
            bool underWindows = path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            bool binary = ext is ".exe" or ".dll" or ".scr" or ".com" or ".cpl" or ".sys" or ".ocx";
            if (!binary)
                entry.Signature = SignatureState.Unknown; // betik / kısayol: gömülü imza beklenmez
            else if (underWindows && company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase))
                entry.Signature = SignatureState.WindowsCatalog;
            else
                entry.Signature = SignatureState.Unsigned;
            entry.Publisher = company.Length > 0 ? company : "(bilinmiyor)";
        }

        entry.IsMicrosoft = entry.Publisher.Contains("Microsoft", StringComparison.OrdinalIgnoreCase)
                            || company.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);

        // Görev Yöneticisi'nin ölçtüğü etki verisi dışarıya açık değildir; dosya boyutundan tahmin edilir.
        try
        {
            var size = new FileInfo(path).Length;
            entry.Impact = size switch
            {
                > 60L * 1024 * 1024 => "Yüksek",
                > 8L * 1024 * 1024 => "Orta",
                _ => "Düşük"
            };
        }
        catch
        {
            entry.Impact = "-";
        }
    }

    private static string RemainderAfter(string command, string path)
    {
        var expanded = Environment.ExpandEnvironmentVariables(command);
        var idx = expanded.IndexOf(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return "";
        var rest = expanded[(idx + Path.GetFileName(path).Length)..].TrimStart('"', ' ');
        return rest;
    }

    /// <summary>Komut satırından çalıştırılabilir dosyanın tam yolunu çıkarır.</summary>
    public static string ExtractPath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return "";
        var s = Environment.ExpandEnvironmentVariables(command.Trim());

        if (s.StartsWith(@"\??\", StringComparison.Ordinal)) s = s[4..];
        if (s.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(WinDir, s[12..]);
        else if (s.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase) ||
                 s.StartsWith(@"syswow64\", StringComparison.OrdinalIgnoreCase)) s = Path.Combine(WinDir, s);

        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            var quoted = end > 0 ? s[1..end] : s.Trim('"');
            return Locate(quoted) ?? quoted;
        }

        // Tırnaksız ve boşluklu yollar: var olan bir dosya bulunana dek parça parça genişlet.
        var parts = s.Split(' ');
        var candidate = "";
        for (int i = 0; i < parts.Length; i++)
        {
            candidate = i == 0 ? parts[0] : candidate + " " + parts[i];
            var found = Locate(candidate);
            if (found != null) return found;
        }

        var match = ExecutableRegex.Match(s);
        return match.Success ? match.Groups[1].Value.Trim() : parts[0];
    }

    private static string? Locate(string candidate)
    {
        candidate = candidate.Trim().Trim('"');
        if (candidate.Length == 0) return null;
        try
        {
            if (candidate.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;

            if (Path.IsPathRooted(candidate))
            {
                if (File.Exists(candidate)) return candidate;
                if (!Path.HasExtension(candidate) && File.Exists(candidate + ".exe")) return candidate + ".exe";
                return null;
            }

            if (candidate.Contains('\\') || candidate.Contains('/')) return null;

            var dirs = new List<string>
            {
                Environment.SystemDirectory,
                WinDir,
                Path.Combine(WinDir, "SysWOW64")
            };
            dirs.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            foreach (var dir in dirs)
            {
                var full = Path.Combine(dir, candidate);
                if (File.Exists(full)) return full;
                if (!Path.HasExtension(candidate) && File.Exists(full + ".exe")) return full + ".exe";
            }
        }
        catch
        {
            // geçersiz yol
        }
        return null;
    }

    // ================================================================== ETKİN / DEVRE DIŞI

    private static bool ReadApproved(string hive, string subKey, string name)
    {
        try
        {
            using var root = RegistryTweakService.OpenBase(hive);
            using var key = root.OpenSubKey(ApprovedBase + "\\" + subKey, false);
            if (key?.GetValue(name) is byte[] data && data.Length > 0)
                return (data[0] & 1) == 0; // 02/06 = etkin, 03/07 = devre dışı
        }
        catch
        {
            // okunamazsa etkin varsay
        }
        return true;
    }

    private static void WriteApproved(string hive, string subKey, string name, bool enabled)
    {
        var data = new byte[12];
        data[0] = (byte)(enabled ? 2 : 3);
        if (!enabled) BitConverter.GetBytes(DateTime.Now.ToFileTime()).CopyTo(data, 4);

        using var root = RegistryTweakService.OpenBase(hive);
        using var key = root.CreateSubKey(ApprovedBase + "\\" + subKey, true);
        key.SetValue(name, data, RegistryValueKind.Binary);
    }

    /// <summary>Kaydı silmeden etkinleştirir / devre dışı bırakır (Görev Yöneticisi ile aynı yöntem).</summary>
    public async Task SetEnabledAsync(StartupEntry entry, bool enabled)
    {
        switch (entry.Source)
        {
            case StartupSource.RegistryRun:
            case StartupSource.StartupFolder:
                if (entry.ApprovedSubKey.Length == 0)
                    throw new NotSupportedException("RunOnce kayıtları tek seferliktir; devre dışı bırakılamaz, yalnızca silinebilir.");
                WriteApproved(entry.Hive, entry.ApprovedSubKey, entry.ValueName, enabled);
                break;

            case StartupSource.ScheduledTask:
            {
                var (code, output) = await ProcessRunner.CaptureAsync("schtasks.exe",
                    $"/Change /TN \"{entry.TechnicalName}\" {(enabled ? "/ENABLE" : "/DISABLE")}");
                if (code != 0) throw new InvalidOperationException("schtasks başarısız oldu: " + output.Trim());
                break;
            }

            case StartupSource.Service:
            {
                var (code, output) = await ProcessRunner.CaptureAsync("sc.exe",
                    $"config \"{entry.TechnicalName}\" start= {(enabled ? "auto" : "disabled")}");
                if (code != 0) throw new InvalidOperationException("sc config başarısız oldu: " + output.Trim());
                break;
            }
        }

        entry.IsEnabled = enabled;
    }

    // ================================================================== SİLME

    /// <summary>Kaydı kalıcı olarak kaldırır. Önce yedeği alınır (REG/JSON, kısayol ya da görev XML'i).</summary>
    public async Task<string> RemoveAsync(StartupEntry entry)
    {
        switch (entry.Source)
        {
            case StartupSource.RegistryRun:
            {
                var backup = _registry.CreateBackup(new[] { (entry.Hive, entry.RegPath, entry.ValueName) },
                    "Başlangıç kaydı silindi: " + entry.Name, "BASLANGIC_SILME");
                using var root = RegistryTweakService.OpenBase(entry.Hive);
                using (var key = root.OpenSubKey(entry.RegPath, true))
                    key?.DeleteValue(entry.ValueName, false);
                if (entry.ApprovedSubKey.Length > 0)
                {
                    using var approved = root.OpenSubKey(ApprovedBase + "\\" + entry.ApprovedSubKey, true);
                    approved?.DeleteValue(entry.ValueName, false);
                }
                return backup;
            }

            case StartupSource.StartupFolder:
            {
                var target = Path.Combine(AppPaths.StartupBackupDir,
                    $"{DateTime.Now:yyyyMMdd_HHmmss}_{Path.GetFileName(entry.ItemFile)}");
                File.Move(entry.ItemFile, target);
                try
                {
                    using var root = RegistryTweakService.OpenBase(entry.Hive);
                    using var approved = root.OpenSubKey(ApprovedBase + "\\StartupFolder", true);
                    approved?.DeleteValue(entry.ValueName, false);
                }
                catch
                {
                    // onay kaydı yoksa sorun değil
                }
                return target;
            }

            case StartupSource.ScheduledTask:
            {
                var target = Path.Combine(AppPaths.StartupBackupDir,
                    $"{DateTime.Now:yyyyMMdd_HHmmss}_{Path.GetFileName(entry.ItemFile)}.xml");
                File.Copy(entry.ItemFile, target, true);
                var (code, output) = await ProcessRunner.CaptureAsync("schtasks.exe",
                    $"/Delete /TN \"{entry.TechnicalName}\" /F");
                if (code != 0) throw new InvalidOperationException("schtasks başarısız oldu: " + output.Trim());
                return target;
            }

            default:
                throw new NotSupportedException(
                    "Servis kayıtları güvenlik nedeniyle silinmez; 'Devre Dışı Bırak' seçeneğini kullanın.");
        }
    }
}
