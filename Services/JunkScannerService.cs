using System.IO;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Seçilen klasörlerdeki gereksiz KULLANICI dosyalarını bulur: geçici/artık dosyalar, yarım kalmış indirmeler,
/// boş dosyalar, boş klasörler, İndirilenler'de unutulmuş eski kurulum dosyaları. Hiçbir şeyi kendiliğinden silmez;
/// silinenler Geri Dönüşüm Kutusu'na gider. (Windows'un kendi geçici dosyaları Debloat sekmesindedir.)
/// </summary>
public sealed class JunkScannerService
{
    public const string Leftovers = "Geçici ve Artık Dosyalar";
    public const string Partial = "Yarım Kalmış İndirmeler";
    public const string EmptyFiles = "Boş (0 Bayt) Dosyalar";
    public const string EmptyFolders = "Boş Klasörler";
    public const string OldInstallers = "Eski Kurulum Dosyaları";
    public const string OldLogs = "Eski Günlük ve Döküm Dosyaları";

    public static readonly (string Name, string Image, string Description)[] Categories =
    {
        (Leftovers, "temizlik", "Programların geride bıraktığı .tmp, .bak, .old dosyaları ve Office'in kilit dosyaları (~$...)"),
        (Partial, "ag", "Tarayıcının tamamlayamadığı indirmeler (.crdownload, .part, .partial)"),
        (OldLogs, "rapor", "30 günden eski .log ve .dmp dosyaları"),
        (OldInstallers, "uygulama", "İndirilenler klasöründe 90 günden uzun süredir duran kurulum dosyaları (.exe, .msi, .iso)"),
        (EmptyFiles, "kopya", "İçinde hiçbir veri olmayan dosyalar"),
        (EmptyFolders, "gezgin", "İçinde hiç dosya kalmamış klasörler")
    };

    private static readonly HashSet<string> LeftoverExt = new(StringComparer.OrdinalIgnoreCase) { ".tmp", ".temp", ".bak", ".old", ".chk", ".gid", ".~tmp" };
    private static readonly HashSet<string> PartialExt = new(StringComparer.OrdinalIgnoreCase) { ".crdownload", ".part", ".partial", ".download", ".opdownload" };
    private static readonly HashSet<string> LogExt = new(StringComparer.OrdinalIgnoreCase) { ".log", ".dmp", ".mdmp" };
    private static readonly HashSet<string> InstallerExt = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".iso" };

    /// <summary>İçine girilmeyen klasör adları: sistem alanları ve yazılım projelerinin çalışma klasörleri.</summary>
    private static readonly HashSet<string> SkipFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "$Recycle.Bin", "System Volume Information",
        "Recovery", ".git", ".svn", ".vs", "node_modules", "bin", "obj", "packages", ".nuget"
    };

    public static bool IsProtectedRoot(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        string[] blocked =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
        };
        return blocked.Any(b => b.Length > 0 && (full.Equals(b, StringComparison.OrdinalIgnoreCase) ||
                                                 full.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase)));
    }

    public Task<List<JunkItem>> ScanAsync(IEnumerable<string> roots, IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var found = new List<JunkItem>();
            var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            int visited = 0;

            // Dönüş: klasörde (alt klasörleriyle) en az bir dosya var mı?
            bool Walk(string dir, bool isRoot)
            {
                ct.ThrowIfCancellationRequested();
                if (++visited % 200 == 0) progress?.Report($"Taranıyor: {visited} klasör, {found.Count} gereksiz öğe  •  {dir}");

                bool hasContent = false;
                string[] files, dirs;
                try
                {
                    files = Directory.GetFiles(dir);
                    dirs = Directory.GetDirectories(dir);
                }
                catch
                {
                    return true; // okunamayan klasör boş sayılmaz
                }

                bool inDownloads = dir.StartsWith(downloads, StringComparison.OrdinalIgnoreCase);
                foreach (var file in files)
                {
                    hasContent = true;
                    try
                    {
                        var info = new FileInfo(file);
                        var attr = info.Attributes;
                        if ((attr & FileAttributes.System) != 0) continue;
                        if ((attr & (FileAttributes.Offline | (FileAttributes)0x400000 | (FileAttributes)0x40000)) != 0) continue; // buluttaki dosya

                        var ext = info.Extension;
                        var name = info.Name;
                        var age = DateTime.Now - info.LastWriteTime;
                        string? category = null, reason = null;

                        if (PartialExt.Contains(ext) && age.TotalDays >= 1) (category, reason) = (Partial, "Tamamlanmamış indirme");
                        else if (LeftoverExt.Contains(ext) && age.TotalDays >= 1) (category, reason) = (Leftovers, "Geçici / yedek artığı");
                        else if (name.StartsWith("~$", StringComparison.Ordinal) && age.TotalDays >= 1) (category, reason) = (Leftovers, "Office kilit dosyası (belge kapalıyken gereksizdir)");
                        else if (LogExt.Contains(ext) && age.TotalDays >= 30) (category, reason) = (OldLogs, "30 günden eski günlük / döküm");
                        else if (inDownloads && InstallerExt.Contains(ext) && age.TotalDays >= 90) (category, reason) = (OldInstallers, $"{(int)age.TotalDays} gündür İndirilenler'de duruyor");
                        else if (info.Length == 0 && age.TotalDays >= 1 && !name.StartsWith('.') && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                            (category, reason) = (EmptyFiles, "İçi boş dosya");

                        if (category != null)
                            found.Add(new JunkItem { Path = file, Size = info.Length, Modified = info.LastWriteTime, Category = category, Reason = reason! });
                    }
                    catch
                    {
                        // tek dosya okunamadı; tarama sürer
                    }
                }

                foreach (var sub in dirs)
                {
                    try
                    {
                        var info = new DirectoryInfo(sub);
                        if ((info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) != 0 || SkipFolders.Contains(info.Name))
                        {
                            hasContent = true;
                            continue;
                        }

                        if (Walk(sub, false))
                        {
                            hasContent = true;
                        }
                        else
                        {
                            // Alt klasörlerinin tümü de boş: yalnızca en üstteki boş klasör listelenir.
                            found.RemoveAll(i => i.IsFolder && i.Path.StartsWith(sub + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
                            found.Add(new JunkItem { Path = sub, IsFolder = true, Modified = info.LastWriteTime, Category = EmptyFolders, Reason = "İçinde dosya yok" });
                        }
                    }
                    catch
                    {
                        hasContent = true;
                    }
                }
                return hasContent;
            }

            foreach (var root in roots.Where(Directory.Exists))
            {
                if (IsProtectedRoot(root)) continue;
                Walk(Path.GetFullPath(root).TrimEnd('\\'), true);
            }
            return found;
        }, ct);
    }

    /// <summary>Seçilenleri Geri Dönüşüm Kutusu'na taşır. Boş klasör, o arada içine dosya konmuşsa atlanır.</summary>
    public Task<(int Count, long Bytes, List<string> Errors)> RecycleAsync(IEnumerable<JunkItem> items, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            int count = 0;
            long bytes = 0;
            var errors = new List<string>();
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    if (item.IsFolder)
                    {
                        if (!Directory.Exists(item.Path)) continue;
                        if (Directory.EnumerateFiles(item.Path, "*", SearchOption.AllDirectories).Any())
                        {
                            errors.Add($"{item.Path}: artık boş değil, atlandı");
                            continue;
                        }
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(item.Path,
                            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    }
                    else
                    {
                        if (!File.Exists(item.Path)) continue;
                        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(item.Path,
                            Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                            Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                        bytes += item.Size;
                    }
                    count++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{item.Path}: {ex.Message}");
                }
            }
            return (count, bytes, errors);
        }, ct);
    }
}
