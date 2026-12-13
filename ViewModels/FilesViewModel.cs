using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>Bir tarama sonucunun (çift dosyalar ya da benzer resimler) kümeleri ve toplu seçim komutları.</summary>
public partial class DuplicateResultViewModel : ObservableObject
{
    private const int MaxShown = 300;
    private readonly DuplicateFinderService _service;
    private readonly Action<string> _status;
    private List<DuplicateSet> _all = new();

    public ObservableCollection<DuplicateSet> Sets { get; } = new();

    [ObservableProperty] private string _subtitle = "";
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isBusy;

    public DuplicateResultViewModel(DuplicateFinderService service, string subtitle, Action<string> status)
    {
        _service = service;
        Subtitle = subtitle;
        _status = status;
    }

    public void Load(List<DuplicateSet> sets, string emptyText)
    {
        _all = sets;
        Sets.Clear();
        foreach (var s in sets.Take(MaxShown)) Sets.Add(s);

        long wasted = sets.Sum(s => s.WastedBytes);
        Subtitle = sets.Count == 0
            ? emptyText
            : $"{sets.Count} küme, {sets.Sum(s => s.Files.Count)} dosya  •  kazanılabilecek alan {Format.Bytes(wasted)}" +
              (sets.Count > MaxShown ? $"  •  ilk {MaxShown} küme gösteriliyor" : "");
        IsExpanded = true;
    }

    private IEnumerable<FileEntry> AllFiles => _all.SelectMany(s => s.Files);

    private void SelectAllBut(Func<DuplicateSet, FileEntry> keep, string what)
    {
        foreach (var set in _all)
        {
            var keeper = keep(set);
            foreach (var file in set.Files) file.IsSelected = !ReferenceEquals(file, keeper);
        }
        _status($"Her kümede {what} korunacak şekilde {AllFiles.Count(f => f.IsSelected)} dosya seçildi. Silmeden önce gözden geçirin.");
    }

    [RelayCommand]
    private void KeepOldest() => SelectAllBut(s => s.Files.OrderBy(f => f.Modified).First(), "en eski dosya");

    [RelayCommand]
    private void KeepNewest() => SelectAllBut(s => s.Files.OrderByDescending(f => f.Modified).First(), "en yeni dosya");

    [RelayCommand]
    private void KeepLargest() => SelectAllBut(s => s.Files.OrderByDescending(f => f.Size).First(), "en büyük (en kaliteli) dosya");

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var file in AllFiles) file.IsSelected = false;
        _status("Seçim temizlendi.");
    }

    [RelayCommand]
    private async Task RecycleSelectedAsync()
    {
        if (IsBusy) return;
        var selected = AllFiles.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
        {
            _status("Önce silinecek dosyaları işaretleyin (ya da 'koru' düğmelerinden birini kullanın).");
            return;
        }

        int emptied = _all.Count(s => s.Files.All(f => f.IsSelected));
        var warning = emptied > 0
            ? $"\n\nDİKKAT: {emptied} kümede TÜM kopyalar seçili; o dosyaların hiçbir kopyası kalmayacak!"
            : "";

        if (!Dialogs.ConfirmWarning(
                $"{selected.Count} dosya ({Format.Bytes(selected.Sum(f => f.Size))}) Geri Dönüşüm Kutusu'na taşınacak.{warning}\n\n" +
                "Yanlışlık olursa Geri Dönüşüm Kutusu'ndan geri alabilirsiniz. Devam edilsin mi?"))
            return;

        IsBusy = true;
        try
        {
            var (count, bytes, errors) = await _service.RecycleAsync(selected, CancellationToken.None);

            // Artık diskte olmayan dosyaları ve tek dosyası kalan kümeleri listeden çıkar.
            foreach (var set in _all) set.Files.RemoveAll(f => f.IsSelected && !File.Exists(f.Path));
            var remaining = _all.Where(s => s.Files.Count > 1).ToList();
            Load(remaining, "Çift dosya kalmadı.");

            _status($"{count} dosya Geri Dönüşüm Kutusu'na taşındı, {Format.Bytes(bytes)} kazanıldı." +
                    (errors.Count > 0 ? $"  {errors.Count} dosya taşınamadı (ilk hata: {errors[0]})" : ""));
        }
        catch (Exception ex)
        {
            _status("HATA: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>8) Dosya Analizi: çift dosyalar, benzer resimler ve en büyük dosyalar.</summary>
public partial class FilesViewModel : ObservableObject
{
    private readonly DuplicateFinderService _service;
    private readonly ImageHashService _images;
    private CancellationTokenSource? _cts;

    public ObservableCollection<string> Folders { get; } = new();
    public ObservableCollection<FileEntry> Largest { get; } = new();

    public DuplicateResultViewModel Duplicates { get; }
    public DuplicateResultViewModel Similar { get; }

    public IReadOnlyList<string> MinSizeOptions { get; } = new[] { "1 KB ve üzeri", "100 KB ve üzeri", "1 MB ve üzeri", "10 MB ve üzeri", "100 MB ve üzeri" };
    private static readonly long[] MinSizes = { 1024, 100 * 1024, 1024 * 1024, 10 * 1024 * 1024, 100 * 1024 * 1024 };

    public IReadOnlyList<string> FilterOptions { get; } = new[] { "Tüm dosyalar", "Yalnızca resimler", "Yalnızca videolar", "Yalnızca müzik/ses", "Yalnızca belgeler ve arşivler" };

    public IReadOnlyList<string> SimilarityOptions { get; } = new[] { "Sıkı (neredeyse aynı, ~%97)", "Normal (~%92)", "Gevşek (daha çok sonuç, ~%86)" };
    private static readonly int[] Distances = { 2, 5, 9 };

    [ObservableProperty] private int _minSizeIndex = 1;
    [ObservableProperty] private int _filterIndex;
    [ObservableProperty] private int _similarityIndex = 1;
    [ObservableProperty] private bool _includeSubfolders = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    [ObservableProperty] private string _status = "Taranacak klasörleri seçin, sonra bir tarama başlatın.";
    [ObservableProperty] private string _foldersSubtitle = "";
    [ObservableProperty] private string _largestSubtitle = "Seçili klasörlerde en çok yer kaplayan dosyalar";
    [ObservableProperty] private bool _isLargestExpanded;

    public bool IsIdle => !IsBusy;

    public FilesViewModel(DuplicateFinderService service, ImageHashService images)
    {
        _service = service;
        _images = images;
        Duplicates = new DuplicateResultViewModel(service, "İçeriği birebir aynı olan dosyalar (ad farklı olsa da bulunur)", m => Status = m);
        Similar = new DuplicateResultViewModel(service, "Yeniden boyutlandırılmış ya da yeniden kaydedilmiş aynı resimler", m => Status = m);

        AddIfExists(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        AddIfExists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        UpdateFolders();
    }

    private void AddIfExists(string path)
    {
        if (!string.IsNullOrEmpty(path) && Directory.Exists(path) &&
            !Folders.Contains(path, StringComparer.OrdinalIgnoreCase))
            Folders.Add(path);
    }

    private void UpdateFolders() =>
        FoldersSubtitle = Folders.Count == 0 ? "Henüz klasör seçilmedi" : $"{Folders.Count} klasör: " + string.Join("  •  ", Folders.Select(f => Path.GetFileName(f.TrimEnd('\\')) is { Length: > 0 } n ? n : f));

    // ------------------------------------------------------------------ klasörler

    [RelayCommand]
    private void AddFolder()
    {
        var path = Dialogs.PickFolder("Taranacak klasörü seçin");
        if (path == null) return;
        AddIfExists(path);
        UpdateFolders();
    }

    [RelayCommand]
    private void AddQuickFolder(string? key)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddIfExists(key switch
        {
            "pictures" => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            "documents" => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "desktop" => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            "videos" => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            "music" => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            "downloads" => Path.Combine(profile, "Downloads"),
            _ => ""
        });
        UpdateFolders();
    }

    [RelayCommand]
    private void RemoveFolder(string? path)
    {
        if (path == null) return;
        Folders.Remove(path);
        UpdateFolders();
    }

    // ------------------------------------------------------------------ taramalar

    private bool Begin(out CancellationTokenSource cts)
    {
        cts = new CancellationTokenSource();
        if (IsBusy) return false;
        if (Folders.Count == 0)
        {
            Status = "Önce en az bir klasör ekleyin.";
            return false;
        }
        _cts = cts;
        IsBusy = true;
        return true;
    }

    private void End(CancellationTokenSource cts)
    {
        // İptalden sonra arka plandaki iş kısa süre daha belirteci kullanabileceği için kaynak burada yok edilmez.
        IsBusy = false;
        if (ReferenceEquals(_cts, cts)) _cts = null;
    }

    /// <summary>İptal edildikten sonra gelen gecikmiş ilerleme mesajları durum satırını ezmesin.</summary>
    private Progress<string> Reporter(CancellationTokenSource cts) =>
        new(m =>
        {
            if (!cts.IsCancellationRequested) Status = m;
        });

    private string CloudNote() => _service.SkippedCloudFiles > 0
        ? $"  ({_service.SkippedCloudFiles} dosya yalnızca bulutta olduğu için taranmadı; taramak için OneDrive'da 'Bu cihazda her zaman tut' seçin.)"
        : "";

    [RelayCommand]
    private async Task ScanDuplicatesAsync()
    {
        if (!Begin(out var cts)) return;
        try
        {
            var options = new DuplicateOptions
            {
                MinSizeBytes = MinSizes[Math.Clamp(MinSizeIndex, 0, MinSizes.Length - 1)],
                Filter = (FileTypeFilter)Math.Clamp(FilterIndex, 0, 4),
                IncludeSubfolders = IncludeSubfolders
            };
            var progress = Reporter(cts);
            var sets = await _service.FindDuplicatesAsync(Folders.ToList(), options, progress, cts.Token).WaitAsync(cts.Token);
            Duplicates.Load(sets, "Çift dosya bulunamadı.");
            Status = (sets.Count == 0 ? "Tarama bitti: çift dosya yok." : $"Tarama bitti: {sets.Count} çift dosya kümesi bulundu.") + CloudNote();
        }
        catch (OperationCanceledException)
        {
            Status = "Tarama iptal edildi.";
        }
        catch (Exception ex)
        {
            Status = "Tarama hatası: " + ex.Message;
        }
        finally
        {
            End(cts);
        }
    }

    [RelayCommand]
    private async Task ScanSimilarAsync()
    {
        if (!Begin(out var cts)) return;
        try
        {
            var progress = Reporter(cts);
            var distance = Distances[Math.Clamp(SimilarityIndex, 0, Distances.Length - 1)];
            var sets = await _images.FindSimilarAsync(Folders.ToList(), distance, IncludeSubfolders, progress, cts.Token).WaitAsync(cts.Token);
            Similar.Load(sets, "Benzer resim bulunamadı.");
            Status = (sets.Count == 0 ? "Tarama bitti: benzer resim yok." : $"Tarama bitti: {sets.Count} benzer resim kümesi bulundu.") + CloudNote();
        }
        catch (OperationCanceledException)
        {
            Status = "Tarama iptal edildi.";
        }
        catch (Exception ex)
        {
            Status = "Tarama hatası: " + ex.Message;
        }
        finally
        {
            End(cts);
        }
    }

    [RelayCommand]
    private async Task ScanLargestAsync()
    {
        if (!Begin(out var cts)) return;
        try
        {
            var progress = Reporter(cts);
            var list = await _service.FindLargestAsync(Folders.ToList(), 100, progress, cts.Token).WaitAsync(cts.Token);
            Largest.Clear();
            foreach (var f in list) Largest.Add(f);
            LargestSubtitle = list.Count == 0
                ? "1 MB'tan büyük dosya bulunamadı."
                : $"En büyük {list.Count} dosya  •  toplam {Format.Bytes(list.Sum(f => f.Size))}";
            IsLargestExpanded = true;
            Status = "Tarama bitti.";
        }
        catch (OperationCanceledException)
        {
            Status = "Tarama iptal edildi.";
        }
        catch (Exception ex)
        {
            Status = "Tarama hatası: " + ex.Message;
        }
        finally
        {
            End(cts);
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        if (_cts == null) return;
        Status = "Tarama iptal ediliyor...";
        _cts.Cancel();
    }

    [RelayCommand]
    private async Task RecycleLargestAsync()
    {
        var selected = Largest.Where(f => f.IsSelected).ToList();
        if (selected.Count == 0)
        {
            Status = "Önce silinecek dosyaları işaretleyin.";
            return;
        }

        if (!Dialogs.ConfirmWarning(
                $"{selected.Count} dosya ({Format.Bytes(selected.Sum(f => f.Size))}) Geri Dönüşüm Kutusu'na taşınacak. Devam edilsin mi?"))
            return;

        var (count, bytes, errors) = await _service.RecycleAsync(selected, CancellationToken.None);
        foreach (var f in selected.Where(f => !File.Exists(f.Path))) Largest.Remove(f);
        Status = $"{count} dosya Geri Dönüşüm Kutusu'na taşındı, {Format.Bytes(bytes)} kazanıldı." +
                 (errors.Count > 0 ? $"  {errors.Count} dosya taşınamadı." : "");
    }

    // ------------------------------------------------------------------ tek dosya

    [RelayCommand]
    private void OpenLocation(FileEntry? file)
    {
        if (file == null) return;
        try
        {
            ProcessRunner.RevealInExplorer(file.Path);
        }
        catch (Exception ex)
        {
            Status = "Konum açılamadı: " + ex.Message;
        }
    }
}
