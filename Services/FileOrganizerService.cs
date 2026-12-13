using System.IO;
using System.Text.Json;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

public enum OrganizeMode
{
    ByType,
    ByDate,
    ByTypeThenYear
}

/// <summary>
/// Dağınık bir klasörü (Masaüstü, İndirilenler...) düzenler: dosyaları türüne ya da tarihine göre alt klasörlere taşır.
/// Önce plan çıkarılır ve kullanıcıya gösterilir; uygulanan her düzenleme kaydedilir ve geri alınabilir.
/// Yalnızca seçilen klasörün İÇİNDEKİ dosyalar taşınır; alt klasörlere ve klasör dışına dokunulmaz.
/// </summary>
public sealed class FileOrganizerService
{
    private static readonly (string Folder, string Image, string[] Ext)[] Types =
    {
        ("Belgeler", "rapor", new[] { ".doc", ".docx", ".odt", ".rtf", ".txt", ".md", ".pages", ".wps" }),
        ("PDF Dosyaları", "rapor", new[] { ".pdf", ".xps", ".epub", ".mobi" }),
        ("Tablolar", "rapor", new[] { ".xls", ".xlsx", ".xlsm", ".xlsb", ".ods", ".csv" }),
        ("Sunumlar", "ekran", new[] { ".ppt", ".pptx", ".pps", ".ppsx", ".odp", ".key" }),
        ("Resimler", "resim", new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".webp", ".heic", ".svg", ".ico", ".raw", ".cr2", ".nef", ".psd", ".ai" }),
        ("Videolar", "ekran_karti", new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp", ".ts" }),
        ("Müzik ve Ses", "ses", new[] { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".wma", ".m4a", ".opus", ".amr" }),
        ("Arşivler", "yedek", new[] { ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".cab" }),
        ("Kurulum Dosyaları", "uygulama", new[] { ".exe", ".msi", ".msix", ".msixbundle", ".appx", ".iso", ".img", ".apk", ".bat", ".cmd" }),
        ("Kod ve Veri", "terminal", new[] { ".json", ".xml", ".sql", ".cs", ".js", ".py", ".html", ".htm", ".css", ".php", ".java", ".cpp", ".h", ".ps1", ".yml", ".yaml", ".bak", ".db", ".sqlite", ".mdb", ".accdb" })
    };

    private const string Other = "Diğer";
    private static readonly string[] Months = { "01 Ocak", "02 Şubat", "03 Mart", "04 Nisan", "05 Mayıs", "06 Haziran", "07 Temmuz", "08 Ağustos", "09 Eylül", "10 Ekim", "11 Kasım", "12 Aralık" };

    private static string RecordDir
    {
        get
        {
            var dir = Path.Combine(AppPaths.RootDir, "Duzenleme");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Düzenlenmesi güvenli olmayan klasörler: sürücü kökü, kullanıcı profilinin kendisi, sistem ve program klasörleri.</summary>
    public static string? WhyNotAllowed(string root)
    {
        var full = Path.GetFullPath(root).TrimEnd('\\');
        if (full.Length <= 2 || Path.GetPathRoot(full)?.TrimEnd('\\') == full) return "Bir sürücünün kökü düzenlenemez; içinden bir klasör seçin.";
        if (full.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
            return "Kullanıcı klasörünün kendisi düzenlenemez (Masaüstü, Belgeler gibi klasörler bozulur); içinden bir klasör seçin.";
        if (JunkScannerService.IsProtectedRoot(full)) return "Windows ve program klasörleri düzenlenemez; programlar çalışmaz hâle gelir.";
        if (full.Contains("\\AppData", StringComparison.OrdinalIgnoreCase)) return "AppData klasörü programların ayarlarını tutar; düzenlenemez.";
        return null;
    }

    private static (string Folder, string Image) TypeOf(string extension)
    {
        foreach (var type in Types)
            if (type.Ext.Contains(extension, StringComparer.OrdinalIgnoreCase)) return (type.Folder, type.Image);
        return (Other, "gezgin");
    }

    /// <summary>Taşıma planını çıkarır; hiçbir dosyaya dokunmaz.</summary>
    public List<OrganizeGroup> Plan(string root, OrganizeMode mode)
    {
        root = Path.GetFullPath(root).TrimEnd('\\');
        var groups = new Dictionary<string, OrganizeGroup>(StringComparer.OrdinalIgnoreCase);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in Directory.GetFiles(root))
        {
            FileInfo info;
            try
            {
                info = new FileInfo(file);
            }
            catch
            {
                continue;
            }

            if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            var ext = info.Extension;
            // Kısayollar ve yarım indirmeler yerinde kalır: kısayolları taşımak masaüstünü, yarım indirmeyi taşımak indirmeyi bozar.
            if (ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ext.Equals(".url", StringComparison.OrdinalIgnoreCase) ||
                ext.Equals(".crdownload", StringComparison.OrdinalIgnoreCase) || ext.Equals(".part", StringComparison.OrdinalIgnoreCase) ||
                info.Name.StartsWith("~$", StringComparison.Ordinal)) continue;

            var (typeFolder, image) = TypeOf(ext);
            var date = info.LastWriteTime;
            string relative = mode switch
            {
                OrganizeMode.ByDate => Path.Combine(date.Year.ToString(), Months[date.Month - 1]),
                OrganizeMode.ByTypeThenYear => Path.Combine(typeFolder, date.Year.ToString()),
                _ => typeFolder
            };
            if (mode == OrganizeMode.ByDate) image = "gorev";

            // Aynı adda dosya varsa üzerine yazılmaz; " (2)" eklenir.
            var targetDir = Path.Combine(root, relative);
            var target = Path.Combine(targetDir, info.Name);
            for (int n = 2; File.Exists(target) || !taken.Add(target); n++)
                target = Path.Combine(targetDir, $"{Path.GetFileNameWithoutExtension(info.Name)} ({n}){ext}");

            if (!groups.TryGetValue(relative, out var group))
                groups[relative] = group = new OrganizeGroup { Name = relative, Image = image };
            group.Moves.Add(new OrganizeMove { Source = file, Target = target, Category = relative, Size = info.Length });
        }

        return groups.Values.OrderBy(g => g.Name, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Planı uygular ve geri alma kaydını yazar.</summary>
    public Task<(OrganizeRecord Record, List<string> Errors)> ApplyAsync(string root, IEnumerable<OrganizeGroup> plan,
        IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var record = new OrganizeRecord { Date = DateTime.Now, Root = Path.GetFullPath(root).TrimEnd('\\') };
            var errors = new List<string>();
            var moves = plan.SelectMany(g => g.Moves).ToList();
            int done = 0;

            try
            {
                foreach (var move in moves)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        var dir = Path.GetDirectoryName(move.Target)!;
                        // Oluşturulan her klasör (iç içe olanlar dahil) kaydedilir ki geri alırken boşsa silinebilsin.
                        var missing = new Stack<string>();
                        for (var d = dir; !Directory.Exists(d) && d.Length > record.Root.Length; d = Path.GetDirectoryName(d)!) missing.Push(d);
                        while (missing.Count > 0)
                        {
                            var d = missing.Pop();
                            Directory.CreateDirectory(d);
                            record.CreatedFolders.Add(d);
                        }

                        File.Move(move.Source, move.Target, overwrite: false);
                        record.Moves.Add(new[] { move.Source, move.Target });
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{move.FileName}: {ex.Message}");
                    }
                    if (++done % 25 == 0) progress?.Report($"Taşınıyor: {done} / {moves.Count}");
                }
            }
            finally
            {
                // Yarıda kesilse bile yapılanlar geri alınabilsin.
                if (record.Moves.Count > 0)
                    File.WriteAllText(Path.Combine(RecordDir, $"{record.Date:yyyyMMdd_HHmmss}.json"),
                        JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
            }
            return (record, errors);
        });
    }

    /// <summary>Geri alınabilecek son düzenleme (yoksa null).</summary>
    public (OrganizeRecord Record, string File)? LastRecord()
    {
        try
        {
            var file = Directory.GetFiles(RecordDir, "*.json").OrderByDescending(f => f).FirstOrDefault();
            if (file == null) return null;
            var record = JsonSerializer.Deserialize<OrganizeRecord>(File.ReadAllText(file));
            return record == null ? null : (record, file);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Son düzenlemeyi geri alır: dosyalar eski yerine döner, oluşturulan klasörler boşsa silinir.</summary>
    public Task<(int Restored, List<string> Errors)> UndoAsync(OrganizeRecord record, string recordFile)
    {
        return Task.Run(() =>
        {
            int restored = 0;
            var errors = new List<string>();
            foreach (var pair in Enumerable.Reverse(record.Moves))
            {
                string original = pair[0], current = pair[1];
                try
                {
                    if (!File.Exists(current))
                    {
                        errors.Add($"{Path.GetFileName(current)}: yerinde değil (sonradan taşınmış ya da silinmiş)");
                        continue;
                    }
                    if (File.Exists(original))
                    {
                        errors.Add($"{Path.GetFileName(original)}: eski yerinde aynı adda başka bir dosya var, taşınmadı");
                        continue;
                    }
                    File.Move(current, original, overwrite: false);
                    restored++;
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(current)}: {ex.Message}");
                }
            }

            foreach (var dir in record.CreatedFolders.OrderByDescending(d => d.Length))
            {
                try
                {
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
                }
                catch
                {
                    // klasör kalabilir
                }
            }

            try
            {
                File.Delete(recordFile);
            }
            catch
            {
                // kayıt kalırsa bir sonraki geri alma "yerinde değil" der
            }
            return (restored, errors);
        });
    }
}
