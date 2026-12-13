using System.IO;
using System.Security.Cryptography;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Dosya parçalayıcı: dosyanın içeriğinin üzerine rastgele veri yazar, adını ve tarihlerini bozar, sonra siler.
/// Böylece kurtarma programları eski içeriği geri getiremez. GERİ ALINAMAZ; Geri Dönüşüm Kutusu'na gitmez.
/// Sınır: SSD'lerde ve USB belleklerde aygıt, üzerine yazılan veriyi başka bir hücreye yazabilir; orada
/// kesin sonuç için sürücü şifrelemesi (BitLocker) ya da üreticinin "güvenli silme" aracı gerekir.
/// </summary>
public sealed class FileShredderService
{
    private const int BufferSize = 1024 * 1024;

    /// <summary>Bir yolun parçalanması neden engelli (engelli değilse null).</summary>
    public static string? WhyNotAllowed(string path)
    {
        var full = Path.GetFullPath(path).TrimEnd('\\');
        if (full.Length <= 2 || Path.GetPathRoot(full)?.TrimEnd('\\') == full) return "Bir sürücünün tamamı parçalanamaz.";
        if (JunkScannerService.IsProtectedRoot(full)) return "Windows ve program klasörleri parçalanamaz.";
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (full.Equals(profile, StringComparison.OrdinalIgnoreCase) ||
            full.Equals(Path.GetDirectoryName(profile), StringComparison.OrdinalIgnoreCase)) return "Kullanıcı klasörünün tamamı parçalanamaz.";
        string[] special =
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Path.Combine(profile, "Downloads")
        };
        if (special.Any(s => s.Length > 0 && full.Equals(s, StringComparison.OrdinalIgnoreCase)))
            return "Masaüstü, Belgeler gibi ana klasörlerin kendisi parçalanamaz; içinden dosya ya da klasör seçin.";
        return null;
    }

    /// <summary>Listeye eklenecek öğeyi hazırlar (boyut ve dosya sayısı).</summary>
    public static ShredItem Describe(string path)
    {
        if (Directory.Exists(path))
        {
            long size = 0;
            int count = 0;
            foreach (var file in SafeFiles(path))
            {
                try
                {
                    size += new FileInfo(file).Length;
                    count++;
                }
                catch
                {
                    // sayılamadı
                }
            }
            return new ShredItem { Path = path, IsFolder = true, Size = size, FileCount = count };
        }
        return new ShredItem { Path = path, Size = new FileInfo(path).Length };
    }

    /// <summary>Klasördeki dosyalar; bağlantı noktalarının (junction, sembolik bağ) İÇİNE girilmez.</summary>
    private static IEnumerable<string> SafeFiles(string dir)
    {
        string[] files = Array.Empty<string>(), dirs = Array.Empty<string>();
        try
        {
            files = Directory.GetFiles(dir);
            dirs = Directory.GetDirectories(dir);
        }
        catch
        {
            // okunamadı
        }
        foreach (var f in files) yield return f;
        foreach (var d in dirs)
        {
            bool link;
            try
            {
                link = (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                continue;
            }
            if (link) continue;
            foreach (var f in SafeFiles(d)) yield return f;
        }
    }

    public Task<(int Files, long Bytes, List<string> Errors)> ShredAsync(IReadOnlyList<ShredItem> items, int passes,
        Action<string> log, IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            int count = 0;
            long bytes = 0;
            var errors = new List<string>();
            long total = Math.Max(1, items.Sum(i => i.Size)), written = 0;

            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) break;
                if (WhyNotAllowed(item.Path) is { } blocked)
                {
                    item.State = "Engellendi";
                    errors.Add($"{item.Path}: {blocked}");
                    continue;
                }

                item.State = "Parçalanıyor...";
                int before = errors.Count;
                var files = item.IsFolder ? SafeFiles(item.Path).ToList() : new List<string> { item.Path };
                foreach (var file in files)
                {
                    if (ct.IsCancellationRequested) break;
                    try
                    {
                        long size = ShredFile(file, passes, n =>
                        {
                            written += n;
                            progress?.Report($"Parçalanıyor: %{Math.Min(100, written * 100 / (total * passes))}  •  {Path.GetFileName(file)}");
                        }, ct);
                        count++;
                        bytes += size;
                        log($"Yok edildi: {file}  ({Format.Bytes(size)})");
                    }
                    catch (OperationCanceledException)
                    {
                        log($"YARIDA KESİLDİ: {file} - dosya bozuldu ama silinmedi; yeniden parçalayın.");
                        break;
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{file}: {ex.Message}");
                        log($"YAPILAMADI: {file} - {ex.Message}");
                    }
                }

                if (item.IsFolder && !ct.IsCancellationRequested) RemoveEmptyFolders(item.Path, errors);
                item.State = ct.IsCancellationRequested ? "İptal edildi" : errors.Count == before ? "Yok edildi" : "Kısmen yapıldı";
            }
            return (count, bytes, errors);
        });
    }

    /// <summary>Tek dosyayı yok eder; dosyanın boyutunu döndürür.</summary>
    private static long ShredFile(string path, int passes, Action<long> onWritten, CancellationToken ct)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            File.Delete(path); // bağlantının kendisi silinir, hedefine dokunulmaz
            return 0;
        }
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);

        long length;
        var buffer = new byte[BufferSize];
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None, BufferSize, FileOptions.WriteThrough))
        {
            length = stream.Length;
            for (int pass = 0; pass < passes; pass++)
            {
                stream.Position = 0;
                long remaining = length;
                while (remaining > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    int chunk = (int)Math.Min(BufferSize, remaining);
                    // Son geçiş sıfır, öncekiler rastgele veri: içerik de "silinmiş dosya" izi de kalmaz.
                    if (pass == passes - 1 && passes > 1) Array.Clear(buffer, 0, chunk);
                    else RandomNumberGenerator.Fill(buffer.AsSpan(0, chunk));
                    stream.Write(buffer, 0, chunk);
                    remaining -= chunk;
                    onWritten(chunk);
                }
                stream.Flush(true);
            }
            stream.SetLength(0);
            stream.Flush(true);
        }

        // Ad ve tarih de iz bırakmasın: rastgele ada çevir, tarihleri sıfırla, sonra sil.
        var scrambled = Path.Combine(Path.GetDirectoryName(path)!, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Move(path, scrambled);
            var epoch = new DateTime(2000, 1, 1);
            File.SetCreationTime(scrambled, epoch);
            File.SetLastWriteTime(scrambled, epoch);
            File.SetLastAccessTime(scrambled, epoch);
        }
        catch
        {
            scrambled = path;
        }
        File.Delete(scrambled);
        return length;
    }

    private static void RemoveEmptyFolders(string root, List<string> errors)
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(root))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(dir); // yalnızca bağlantı kaldırılır
                    continue;
                }
                RemoveEmptyFolders(dir, errors);
            }
            if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root);
        }
        catch (Exception ex)
        {
            errors.Add($"{root}: klasör kaldırılamadı - {ex.Message}");
        }
    }

    /// <summary>
    /// Daha önce NORMAL yolla silinmiş dosyaların kurtarılmasını engeller: sürücünün boş alanının üzerine yazar
    /// (Windows'un kendi cipher /w aracı). Mevcut dosyalara dokunmaz; büyük disklerde saatler sürebilir.
    /// </summary>
    public static Task<int> WipeFreeSpaceAsync(string driveRoot, Action<string> log, CancellationToken ct) =>
        ProcessRunner.RunAsync("cipher.exe", $"/w:{driveRoot.TrimEnd('\\')}\\", log, ct);
}
