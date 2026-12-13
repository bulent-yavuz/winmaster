using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Çift (birebir aynı) dosyaları, birbirine benzeyen resimleri ve en büyük dosyaları bulur.
/// Çift dosyalar ada göre değil İÇERİĞE göre eşleştirilir: önce boyut, sonra baş/son parça özeti,
/// en son tam SHA-256 özeti karşılaştırılır.
/// </summary>
public sealed class DuplicateFinderService
{
    private const int PartialBytes = 64 * 1024;

    /// <summary>FILE_ATTRIBUTE_OFFLINE | RECALL_ON_OPEN | RECALL_ON_DATA_ACCESS: içeriği bu bilgisayarda olmayan dosyalar.</summary>
    private const int CloudAttributes = 0x1000 | 0x40000 | 0x400000;

    /// <summary>Son listelemede atlanan "yalnızca çevrimiçi" (buluttaki) dosya sayısı.</summary>
    public int SkippedCloudFiles { get; private set; }

    private static readonly HashSet<string> ImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".webp", ".heic", ".jfif" };

    /// <summary>Benzerlik karşılaştırması için çözülebilen resim türleri.</summary>
    public static readonly HashSet<string> HashableImageExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".jfif" };

    private static readonly HashSet<string> VideoExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".m4v", ".mpg", ".mpeg", ".3gp", ".ts" };

    private static readonly HashSet<string> AudioExt = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".wma", ".m4a", ".opus" };

    private static readonly HashSet<string> DocExt = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".rtf", ".odt", ".ods", ".csv", ".zip", ".rar", ".7z" };

    public static bool IsImage(string path) => ImageExt.Contains(Path.GetExtension(path));

    private static bool Matches(string path, FileTypeFilter filter)
    {
        var ext = Path.GetExtension(path);
        return filter switch
        {
            FileTypeFilter.Images => ImageExt.Contains(ext),
            FileTypeFilter.Videos => VideoExt.Contains(ext),
            FileTypeFilter.Audio => AudioExt.Contains(ext),
            FileTypeFilter.Documents => DocExt.Contains(ext),
            _ => true
        };
    }

    public static string ImageKeyFor(string path)
    {
        var ext = Path.GetExtension(path);
        if (ImageExt.Contains(ext)) return "resim";
        if (VideoExt.Contains(ext)) return "ekran";
        if (AudioExt.Contains(ext)) return "ses";
        return "kopya";
    }

    // ================================================================== DOSYA LİSTELEME

    /// <summary>Klasörlerdeki dosyaları listeler. Sistem, gizli ve bağlantı (junction) öğeleri atlanır.</summary>
    public List<FileEntry> Enumerate(IEnumerable<string> roots, DuplicateOptions options, IProgress<string>? progress,
        CancellationToken ct)
    {
        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = options.IncludeSubfolders,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Hidden
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<FileEntry>();
        SkippedCloudFiles = 0;

        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root)) continue;
            IEnumerable<FileInfo> files;
            try
            {
                files = new DirectoryInfo(root).EnumerateFiles("*", enumeration);
            }
            catch
            {
                continue;
            }

            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // OneDrive / iCloud gibi "yalnızca çevrimiçi" dosyaları okumak onları indirmeye başlatır
                    // (dakikalarca sürebilir, kota harcar). Bu dosyalar taranmaz, yalnızca sayılır.
                    if (((int)file.Attributes & CloudAttributes) != 0)
                    {
                        SkippedCloudFiles++;
                        continue;
                    }

                    if (file.Length < options.MinSizeBytes) continue;
                    if (!Matches(file.FullName, options.Filter)) continue;
                    if (!seen.Add(file.FullName)) continue; // iç içe seçilmiş klasörlerde aynı dosya iki kez sayılmasın

                    list.Add(new FileEntry { Path = file.FullName, Size = file.Length, Modified = file.LastWriteTime });
                    if (list.Count % 500 == 0) progress?.Report($"Dosyalar listeleniyor... {list.Count}");
                }
                catch
                {
                    // erişilemeyen dosya
                }
            }
        }

        return list;
    }

    // ================================================================== ÇİFT DOSYALAR

    public Task<List<DuplicateSet>> FindDuplicatesAsync(IEnumerable<string> roots, DuplicateOptions options,
        IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(async () =>
        {
            var files = Enumerate(roots, options, progress, ct);
            progress?.Report($"{files.Count} dosya bulundu; boyutlar karşılaştırılıyor...");

            // 1) Aynı boyuttaki dosyalar
            var bySize = files.GroupBy(f => f.Size).Where(g => g.Count() > 1).Select(g => g.ToList()).ToList();
            int candidateCount = bySize.Sum(g => g.Count);

            // 2) Baş + son parça özeti (büyük dosyaların tamamını okumamak için ön eleme)
            var byPartial = new List<List<FileEntry>>();
            int done = 0;
            foreach (var group in bySize)
            {
                var keyed = new List<(FileEntry File, string? Hash)>();
                foreach (var file in group)
                {
                    ct.ThrowIfCancellationRequested();
                    keyed.Add((file, await HashAsync(file, partial: true, null, ct)));
                    done++;
                    if (done % 20 == 0 || done == candidateCount)
                        progress?.Report($"Ön karşılaştırma: {done} / {candidateCount}  •  {file.FileName}");
                }

                foreach (var sub in keyed.Where(k => k.Hash != null).GroupBy(k => k.Hash).Where(g => g.Count() > 1))
                    byPartial.Add(sub.Select(k => k.File).ToList());
            }

            // 3) Tam içerik özeti
            long totalBytes = byPartial.Sum(g => g.Sum(f => f.Size));
            long hashedBytes = 0;
            var lastReport = Environment.TickCount64;
            void OnBytes(long bytes, FileEntry file)
            {
                hashedBytes += bytes;
                if (Environment.TickCount64 - lastReport < 200) return;
                lastReport = Environment.TickCount64;
                progress?.Report($"İçerik karşılaştırılıyor: {Format.Bytes(hashedBytes)} / {Format.Bytes(totalBytes)}  •  {file.FileName}");
            }

            var sets = new List<DuplicateSet>();
            foreach (var group in byPartial)
            {
                var hashed = new List<(FileEntry File, string? Hash)>();
                foreach (var file in group)
                {
                    ct.ThrowIfCancellationRequested();
                    // Dosya parça boyutunun iki katından küçükse ön özet zaten tüm içeriği kapsar.
                    string? hash;
                    if (file.Size <= PartialBytes * 2)
                    {
                        hash = "kucuk";
                        OnBytes(file.Size, file);
                    }
                    else
                    {
                        hash = await HashAsync(file, partial: false, b => OnBytes(b, file), ct);
                    }
                    hashed.Add((file, hash));
                }

                foreach (var same in hashed.Where(h => h.Hash != null).GroupBy(h => h.Hash).Where(g => g.Count() > 1))
                {
                    var list = same.Select(h => h.File).OrderBy(f => f.Modified).ToList();
                    long size = list[0].Size;
                    long wasted = size * (list.Count - 1);
                    sets.Add(new DuplicateSet
                    {
                        Files = list,
                        Title = $"{list[0].FileName}  ({list.Count} kopya)",
                        Subtitle = $"Her biri {Format.Bytes(size)}  •  boşa giden alan {Format.Bytes(wasted)}",
                        Image = ImageKeyFor(list[0].Path),
                        WastedBytes = wasted
                    });
                }
            }

            return sets.OrderByDescending(s => s.WastedBytes).ToList();
        }, ct);
    }

    /// <summary>
    /// Dosyanın SHA-256 özetini hesaplar. Okuma zaman uyumsuzdur ve iptal belirteci okumanın
    /// kendisine verilir; böylece büyük ya da yavaş (ağ, USB) dosyalarda iptal anında etkili olur.
    /// </summary>
    private static async Task<string?> HashAsync(FileEntry file, bool partial, Action<long>? onBytes, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            await using var stream = new FileStream(file.Path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            if (partial)
            {
                var head = new byte[PartialBytes];
                int read = await stream.ReadAtLeastAsync(head, head.Length, false, ct);
                sha.AppendData(head, 0, read);

                if (stream.Length > PartialBytes * 2) stream.Seek(-PartialBytes, SeekOrigin.End);
                if (stream.Length > PartialBytes)
                {
                    read = await stream.ReadAtLeastAsync(head, head.Length, false, ct);
                    sha.AppendData(head, 0, read);
                }
            }
            else
            {
                var buffer = new byte[1024 * 1024];
                int read;
                while ((read = await stream.ReadAsync(buffer, ct)) > 0)
                {
                    sha.AppendData(buffer, 0, read);
                    onBytes?.Invoke(read);
                }
            }

            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null; // okunamayan dosya karşılaştırmaya girmez
        }
    }

    // ================================================================== BENZER RESİMLER

    /// <summary>
    /// Parmak izleri hesaplanmış resimleri benzerliğe göre kümeler. maxDistance = 64 bitten en fazla
    /// kaç tanesi farklı olabilir (0 = görsel olarak aynı, 6 ≈ %90 benzer).
    /// </summary>
    public static List<DuplicateSet> ClusterSimilar(IReadOnlyList<FileEntry> images, int maxDistance, CancellationToken ct)
    {
        int n = images.Count;
        var parent = Enumerable.Range(0, n).ToArray();
        var worst = new int[n];

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        for (int i = 0; i < n; i++)
        {
            if ((i & 0xFF) == 0) ct.ThrowIfCancellationRequested();
            for (int j = i + 1; j < n; j++)
            {
                int distance = BitOperations.PopCount(images[i].ImageHash ^ images[j].ImageHash);
                if (distance > maxDistance) continue;
                int a = Find(i), b = Find(j);
                int w = Math.Max(Math.Max(worst[a], worst[b]), distance);
                if (a != b) parent[b] = a;
                worst[a] = w;
            }
        }

        var sets = new List<DuplicateSet>();
        foreach (var group in Enumerable.Range(0, n).GroupBy(Find).Where(g => g.Count() > 1))
        {
            var list = group.Select(i => images[i]).OrderByDescending(f => f.Size).ToList();
            int similarity = (int)Math.Round(100.0 * (64 - worst[group.Key]) / 64);
            long wasted = list.Skip(1).Sum(f => f.Size);
            sets.Add(new DuplicateSet
            {
                Files = list,
                Title = $"{list[0].FileName}  ve {list.Count - 1} benzeri",
                Subtitle = $"{list.Count} resim  •  en az %{similarity} benzer  •  en büyüğü dışındakiler {Format.Bytes(wasted)}",
                Image = "resim",
                WastedBytes = wasted
            });
        }

        return sets.OrderByDescending(s => s.Files.Count).ThenByDescending(s => s.WastedBytes).ToList();
    }

    // ================================================================== EN BÜYÜK DOSYALAR

    public Task<List<FileEntry>> FindLargestAsync(IEnumerable<string> roots, int top, IProgress<string>? progress,
        CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var files = Enumerate(roots, new DuplicateOptions { MinSizeBytes = 1024 * 1024 }, progress, ct);
            return files.OrderByDescending(f => f.Size).Take(top).ToList();
        }, ct);
    }

    // ================================================================== SİLME

    /// <summary>Dosyaları Geri Dönüşüm Kutusu'na taşır (geri alınabilir). Taşınan dosya sayısını ve boyutunu döndürür.</summary>
    public Task<(int Count, long Bytes, List<string> Errors)> RecycleAsync(IEnumerable<FileEntry> files, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            int count = 0;
            long bytes = 0;
            var errors = new List<string>();
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(file.Path,
                        Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                        Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                    count++;
                    bytes += file.Size;
                }
                catch (Exception ex)
                {
                    errors.Add($"{file.Path}: {ex.Message}");
                }
            }
            return (count, bytes, errors);
        }, ct);
    }
}
