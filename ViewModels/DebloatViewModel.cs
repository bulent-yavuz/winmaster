using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>6) Gereksiz Uygulama (Debloat) &amp; Derin Temizlik: her iki bölüm de kategorilere ayrılmıştır.</summary>
public partial class DebloatViewModel : ObservableObject, IPageViewModel
{
    private static readonly (string Name, string Image, string Description)[] AppCategories =
    {
        ("Kaldırılabilir", "temizlik", "Bilinen gereksiz uygulamalar; kaldırmak güvenlidir"),
        ("İsteğe bağlı", "uygulama", "Kullanmıyorsanız kaldırabilirsiniz"),
        ("Bilinmiyor", "arama", "Tanınmayan paketler; emin değilseniz dokunmayın"),
        ("Dokunmayın", "gizlilik", "Sistem bileşenleri, kodekler ve sürücü uygulamaları")
    };

    private static readonly Dictionary<string, (string Image, string Description)> CleanCategories = new()
    {
        ["Geçici Dosyalar"] = ("temizlik", "Programların ve Windows'un bıraktığı geçici dosyalar"),
        ["Hata Kayıtları"] = ("cokme", "Hata raporları ve bellek dökümleri"),
        ["Güncelleme Artıkları"] = ("guncelleme", "Windows Update ve bileşen deposu kalıntıları"),
        ["Önbellekler"] = ("bellek", "Yeniden oluşturulabilen önbellek dosyaları"),
        ["Geri Dönüşüm Kutusu"] = ("temizlik", "Silinmiş ama hâlâ yer kaplayan dosyalar")
    };

    private readonly DebloatCleanerService _service;
    private readonly List<CleanupTarget> _targets;
    private CancellationTokenSource? _cts;
    private List<AppxPackageInfo> _allApps = new();
    private bool _loaded;

    public ObservableCollection<GroupViewModel<AppxPackageInfo>> AppGroups { get; } = new();
    public ObservableCollection<GroupViewModel<CleanupTarget>> CleanGroups { get; } = new();
    public ConsoleLog Console { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isBusy;

    [ObservableProperty] private bool _allUsers;
    [ObservableProperty] private bool _isTerminalOpen;
    [ObservableProperty] private string _appStatus = "Kurulu Store uygulamalarını görmek için 'Uygulamaları Tara' düğmesine basın.";
    [ObservableProperty] private string _cleanStatus = "";

    public bool IsIdle => !IsBusy;

    public DebloatViewModel(DebloatCleanerService service)
    {
        _service = service;
        _targets = _service.CreateTargets();

        foreach (var category in _targets.Select(t => t.Category).Distinct())
        {
            var info = CleanCategories.TryGetValue(category, out var i) ? i : ("temizlik", "");
            var group = new GroupViewModel<CleanupTarget>(category, info.Item1, info.Item2);
            group.SetItems(_targets.Where(t => t.Category == category));
            CleanGroups.Add(group);
        }

        Console.Append("Kaldırma ve temizlik işlemlerinin çıktısı burada canlı olarak görünür.");
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await AnalyzeAsync();
    }

    // ------------------------------------------------------------------ uygulamalar

    private void FillApps()
    {
        AppGroups.Clear();
        foreach (var (name, image, description) in AppCategories)
        {
            var apps = _allApps.Where(a => a.Recommendation == name).ToList();
            if (apps.Count == 0) continue;

            foreach (var a in apps) a.Image = image;
            var group = new GroupViewModel<AppxPackageInfo>(name, image, description);
            group.SetItems(apps);
            group.Subtitle = $"{description}  •  {apps.Count} uygulama";
            AppGroups.Add(group);
        }
    }

    [RelayCommand]
    private async Task ScanAppsAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        AppStatus = "Uygulamalar listeleniyor (PowerShell)...";
        try
        {
            _allApps = await _service.ListAppsAsync();
            FillApps();
            AppStatus = $"{_allApps.Count} paket bulundu  •  {_allApps.Count(a => a.IsKnownBloat)} tanesi bilinen gereksiz uygulama. Kategorilere tıklayarak inceleyin.";
        }
        catch (Exception ex)
        {
            AppStatus = "HATA: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void SelectRecommended()
    {
        foreach (var a in _allApps) a.IsSelected = a.IsKnownBloat;
        var group = AppGroups.FirstOrDefault(g => g.Name == "Kaldırılabilir");
        if (group != null) group.IsExpanded = true;
        AppStatus = $"{_allApps.Count(a => a.IsSelected)} bilinen gereksiz uygulama seçildi. Kaldırmadan önce listeyi gözden geçirin.";
    }

    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var a in _allApps) a.IsSelected = false;
        AppStatus = "Seçim temizlendi.";
    }

    [RelayCommand]
    private async Task RemoveSelectedAsync()
    {
        if (IsBusy) return;
        var selected = _allApps.Where(a => a.IsSelected).ToList();
        if (selected.Count == 0)
        {
            AppStatus = "Önce kaldırılacak uygulamaları işaretleyin.";
            return;
        }

        var protectedOnes = selected.Where(a => a.IsProtected).ToList();
        var names = string.Join("\n", selected.Take(15).Select(a => "  • " + a.FriendlyName)) +
                    (selected.Count > 15 ? $"\n  ... ve {selected.Count - 15} tane daha" : "");
        var warning = protectedOnes.Count > 0
            ? $"\n\nDİKKAT: Seçimde {protectedOnes.Count} adet 'Dokunmayın' olarak işaretli sistem paketi var!"
            : "";
        var scope = AllUsers
            ? "TÜM kullanıcılardan kaldırılacak ve yeni kullanıcılara da kurulmayacak."
            : "Yalnızca sizin hesabınızdan kaldırılacak.";

        if (!Dialogs.ConfirmWarning(
                $"{selected.Count} uygulama kaldırılacak. {scope}\n\n{names}{warning}\n\n" +
                "Kaldırılan uygulamalar yalnızca Microsoft Store'dan yeniden kurulabilir. Önce bir geri yükleme noktası oluşturmanız önerilir.\n\nDevam edilsin mi?"))
            return;

        var cts = _cts = new CancellationTokenSource();
        IsBusy = true;
        IsTerminalOpen = true;
        try
        {
            var removed = await Task.Run(() => _service.RemoveAppsAsync(selected, AllUsers, Console.Append, cts.Token));
            AppStatus = $"{removed} / {selected.Count} uygulama kaldırıldı. Liste yenileniyor...";
        }
        catch (OperationCanceledException)
        {
            Console.Append("■ İşlem iptal edildi.");
        }
        catch (Exception ex)
        {
            Console.Append("✖ HATA: " + ex.Message);
        }
        finally
        {
            IsBusy = false;
            cts.Dispose();
            _cts = null;
        }

        await ScanAppsAsync();
    }

    // ------------------------------------------------------------------ derin temizlik

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        CleanStatus = "Alanlar hesaplanıyor...";
        try
        {
            await _service.AnalyzeAsync(_targets);
            UpdateCleanStatus();
        }
        catch (Exception ex)
        {
            CleanStatus = "HATA: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void UpdateCleanStatus()
    {
        foreach (var group in CleanGroups)
        {
            long size = group.Items.Where(t => t.SizeBytes > 0).Sum(t => t.SizeBytes);
            group.Subtitle = $"{group.Description}  •  {Format.Bytes(size)}";
        }

        long total = _targets.Where(t => t.SizeBytes > 0).Sum(t => t.SizeBytes);
        long selected = _targets.Where(t => t.IsSelected && t.SizeBytes > 0).Sum(t => t.SizeBytes);
        CleanStatus = $"Temizlenebilir toplam: {Format.Bytes(total)}  •  Seçili: {Format.Bytes(selected)}";
    }

    [RelayCommand]
    private async Task CleanAsync()
    {
        if (IsBusy) return;
        var selected = _targets.Where(t => t.IsSelected).ToList();
        if (selected.Count == 0)
        {
            CleanStatus = "Önce temizlenecek alanları işaretleyin.";
            return;
        }

        long size = selected.Where(t => t.SizeBytes > 0).Sum(t => t.SizeBytes);
        var names = string.Join("\n", selected.Select(t => $"  • {t.Title} ({t.SizeText})"));
        if (!Dialogs.ConfirmWarning(
                $"Aşağıdaki alanlardaki dosyalar KALICI olarak silinecek (yaklaşık {Format.Bytes(size)}). Bu işlem geri alınamaz.\n\n{names}\n\nDevam edilsin mi?"))
            return;

        var cts = _cts = new CancellationTokenSource();
        IsBusy = true;
        IsTerminalOpen = true;
        try
        {
            var freed = await Task.Run(() => _service.CleanAsync(selected, Console.Append, cts.Token));
            await _service.AnalyzeAsync(_targets);
            UpdateCleanStatus();
            CleanStatus = $"Temizlik bitti: {Format.Bytes(freed)} kazanıldı.";
        }
        catch (OperationCanceledException)
        {
            Console.Append("■ Temizlik iptal edildi.");
            CleanStatus = "İptal edildi.";
        }
        catch (Exception ex)
        {
            Console.Append("✖ HATA: " + ex.Message);
            CleanStatus = "HATA: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
            cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void ClearConsole() => Console.Clear();
}
