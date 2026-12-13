using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// Resimlerin algısal parmak izini (dHash, 64 bit) çıkarır. Aynı resmin yeniden boyutlandırılmış,
/// yeniden sıkıştırılmış ya da farklı biçimde kaydedilmiş kopyaları birbirine çok yakın parmak izi üretir.
/// (Resim çözmek için Windows'un görüntü bileşenleri kullanıldığından bu sınıf yalnızca resim okur.)
/// </summary>
public sealed class ImageHashService
{
    private readonly DuplicateFinderService _files;

    public ImageHashService(DuplicateFinderService files)
    {
        _files = files;
    }

    /// <summary>Klasörlerdeki resimleri tarar ve benzer olanları kümeler.</summary>
    public Task<List<DuplicateSet>> FindSimilarAsync(IEnumerable<string> roots, int maxDistance, bool includeSubfolders,
        IProgress<string>? progress, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            var options = new DuplicateOptions { MinSizeBytes = 4096, Filter = FileTypeFilter.Images, IncludeSubfolders = includeSubfolders };
            var candidates = _files.Enumerate(roots, options, progress, ct)
                .Where(f => DuplicateFinderService.HashableImageExt.Contains(Path.GetExtension(f.Path)))
                .ToList();

            var hashed = new List<FileEntry>();
            int done = 0;
            Parallel.ForEach(candidates,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6), CancellationToken = ct },
                file =>
                {
                    ct.ThrowIfCancellationRequested();
                    var hash = ComputeHash(file.Path);
                    if (hash.HasValue)
                    {
                        file.ImageHash = hash.Value;
                        lock (hashed) hashed.Add(file);
                    }

                    int current = Interlocked.Increment(ref done);
                    if (current % 10 == 0 || current == candidates.Count) progress?.Report($"Resimler inceleniyor: {current} / {candidates.Count}  •  {file.FileName}");
                });

            progress?.Report($"{hashed.Count} resim karşılaştırılıyor...");
            return DuplicateFinderService.ClusterSimilar(hashed, maxDistance, ct);
        }, ct);
    }

    /// <summary>Resmi 9x8 gri tonlamaya indirip yan yana piksellerin parlaklık farkından 64 bit üretir.</summary>
    public static ulong? ComputeHash(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.DecodePixelWidth = 72;  // JPEG'de küçültme çözme sırasında yapılır: çok hızlı
            bitmap.DecodePixelHeight = 64;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();

            BitmapSource source = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
            source = new TransformedBitmap(source, new ScaleTransform(9.0 / source.PixelWidth, 8.0 / source.PixelHeight));
            if (source.PixelWidth < 9 || source.PixelHeight < 8) return null;

            int stride = (source.PixelWidth + 3) / 4 * 4;
            var pixels = new byte[stride * source.PixelHeight];
            source.CopyPixels(new Int32Rect(0, 0, source.PixelWidth, source.PixelHeight), pixels, stride, 0);

            ulong hash = 0;
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    hash <<= 1;
                    if (pixels[y * stride + x] > pixels[y * stride + x + 1]) hash |= 1;
                }
            }

            // Tek renkli (boş) görseller hep 0 üretir ve yanlışlıkla birbirine "benzer" çıkar.
            return hash == 0 ? null : hash;
        }
        catch
        {
            return null; // bozuk ya da desteklenmeyen resim
        }
    }
}
