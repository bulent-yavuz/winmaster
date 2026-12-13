using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>10) Aygıtlar &amp; Sürücüler: bağlı tüm aygıtların denetimi, eksik sürücüleri bulup kurma, sürücü yedeği.</summary>
public partial class DeviceViewModel : ObservableObject, IPageViewModel
{
    private readonly DeviceService _devices;
    private readonly SystemRepairService _repair;
    private List<DeviceInfo> _all = new();
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public ObservableCollection<DiagnosisItem> Diagnosis { get; } = new();
    public ObservableCollection<GroupViewModel<DeviceInfo>> Groups { get; } = new();
    public ObservableCollection<DriverUpdateInfo> Updates { get; } = new();
    public ConsoleLog Console { get; } = new();

    [ObservableProperty] private string _diagnosisSubtitle = "Sürücüsü eksik, sorunlu, devre dışı ya da genel sürücüyle çalışan aygıtları bulur";
    [ObservableProperty] private string _updatesSubtitle = "Microsoft'un sürücü kataloğunda aygıtlarınız için bekleyen sürücüleri arar";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _runningTitle = "Sürücü kurulumu ve aygıt işlemlerinin canlı çıktısı";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _onlyExternal;

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isDiagnosisExpanded;
    [ObservableProperty] private bool _isSearchingDrivers;
    [ObservableProperty] private bool _isUpdatesExpanded;
    [ObservableProperty] private bool _isTerminalOpen;
    [ObservableProperty] private bool _isRunning;

    public DeviceViewModel(DeviceService devices, SystemRepairService repair)
    {
        _devices = devices;
        _repair = repair;
        Console.Append("Sürücü arama, kurulum ve aygıt işlemlerinin çıktısı burada canlı olarak görünür.");
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await ScanAsync();
    }

    partial void OnSearchTextChanged(string value) => FillGroups();
    partial void OnOnlyExternalChanged(bool value) => FillGroups();

    // ================================================================== AYGIT DENETİMİ

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        DiagnosisSubtitle = "Aygıtlar ve sürücüleri okunuyor...";
        try
        {
            _all = await _devices.GetDevicesAsync();
            var items = await Task.Run(() => _devices.Diagnose(_all));

            Diagnosis.Clear();
            foreach (var i in items) Diagnosis.Add(i);
            FillGroups();

            int bad = _all.Count(d => d.BadgeKind == "bad");
            int warn = _all.Count(d => d.BadgeKind == "warn");
            DiagnosisSubtitle = $"{_all.Count} aygıt denetlendi  •  {bad} sorunlu, {warn} uyarı" +
                                (bad + warn == 0 ? "  •  eksik yok" : "");
            if (bad > 0) IsDiagnosisExpanded = true;
        }
        catch (Exception ex)
        {
            DiagnosisSubtitle = "Okunamadı: " + ex.Message;
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void FillGroups()
    {
        var query = (SearchText ?? "").Trim();
        IEnumerable<DeviceInfo> items = _all;
        if (OnlyExternal) items = items.Where(d => d.IsExternal);
        if (query.Length > 0)
        {
            items = items.Where(d =>
                d.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                d.Manufacturer.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                d.DeviceId.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var expanded = Groups.Where(g => g.IsExpanded).Select(g => g.Name).ToHashSet();
        Groups.Clear();
        foreach (var group in items.GroupBy(d => d.Category)
                     .OrderBy(g => g.Any(d => d.BadgeKind == "bad") ? 0 : g.Any(d => d.BadgeKind == "warn") ? 1 : 2)
                     .ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            var list = group.ToList();
            int bad = list.Count(d => d.BadgeKind == "bad");
            int warn = list.Count(d => d.BadgeKind == "warn");
            var vm = new GroupViewModel<DeviceInfo>(group.Key, list[0].Image,
                "Bu türdeki aygıtlar ve kullandıkları sürücüler. Bir aygıtı açarak sürücü ayrıntısını ve işlemleri görün.");
            vm.SetItems(list);
            vm.Subtitle = $"{list.Count} aygıt" + (bad > 0 ? $"  •  {bad} SORUNLU" : "") + (warn > 0 ? $"  •  {warn} uyarı" : "");
            vm.IsExpanded = expanded.Contains(group.Key) || query.Length > 0;
            Groups.Add(vm);
        }
    }

    // ================================================================== SÜRÜCÜ BUL / KUR (WINDOWS UPDATE)

    [RelayCommand]
    private async Task SearchDriversAsync()
    {
        if (IsSearchingDrivers || IsRunning) return;
        IsSearchingDrivers = true;
        IsUpdatesExpanded = true;
        UpdatesSubtitle = "Sürücüler aranıyor (bir-iki dakika sürebilir)...";
        try
        {
            var list = await _devices.SearchDriversAsync(Console.Append);
            Updates.Clear();
            foreach (var u in list) Updates.Add(u);
            UpdatesSubtitle = list.Count == 0
                ? "Microsoft'un kataloğunda aygıtlarınız için bekleyen sürücü yok"
                : $"{list.Count} sürücü bulundu  •  toplam {Format.Bytes(list.Sum(u => u.SizeBytes))}";
        }
        catch (Exception ex)
        {
            UpdatesSubtitle = "Arama yapılamadı: " + ex.Message.Trim();
            Console.Append("✖ " + ex.Message.Trim());
        }
        finally
        {
            IsSearchingDrivers = false;
        }
    }

    [RelayCommand]
    private async Task InstallSelectedAsync()
    {
        if (IsRunning) return;
        var selected = Updates.Where(u => u.IsSelected && u.State != "KURULDU").ToList();
        if (selected.Count == 0)
        {
            Status = "Önce kurulacak sürücüleri işaretleyin.";
            return;
        }

        var names = string.Join("\n", selected.Take(12).Select(u => "  • " + u.Title)) + (selected.Count > 12 ? $"\n  ... ve {selected.Count - 12} tane daha" : "");
        if (!Dialogs.ConfirmWarning(
                $"{selected.Count} sürücü Windows Update'ten indirilip kurulacak:\n\n{names}\n\n" +
                "Sürücüler Microsoft'un imzalı kataloğundan gelir. Kurulum sırasında ekran kısa süre kararabilir ya da ağ bağlantısı kopup gelebilir. " +
                "Önce Genel Bakış sekmesinden bir geri yükleme noktası oluşturmanız önerilir. Devam edilsin mi?"))
            return;

        var cts = _cts = new CancellationTokenSource();
        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = "Sürücüler kuruluyor...";
        try
        {
            var (installed, reboot) = await _devices.InstallDriversAsync(selected, Console.Append, cts.Token);
            RunningTitle = $"{installed} / {selected.Count} sürücü kuruldu";
            Status = $"{installed} / {selected.Count} sürücü kuruldu." + (reboot ? "  Bilgisayarı yeniden başlatın." : "");
        }
        catch (OperationCanceledException)
        {
            Console.Append("■ İptal edildi (süren kurulum tamamlandıktan sonra durduruldu).");
            RunningTitle = "İptal edildi";
        }
        catch (Exception ex)
        {
            Console.Append("✖ HATA: " + ex.Message.Trim());
            RunningTitle = "Hata";
        }
        finally
        {
            IsRunning = false;
            cts.Dispose();
            _cts = null;
        }

        await ScanAsync();
    }

    [RelayCommand]
    private void SelectAllUpdates()
    {
        foreach (var u in Updates) u.IsSelected = u.State != "KURULDU";
    }

    [RelayCommand]
    private void ClearUpdateSelection()
    {
        foreach (var u in Updates) u.IsSelected = false;
    }

    // ================================================================== KLASÖRDEN KUR / YEDEKLE

    [RelayCommand]
    private async Task InstallFromFolderAsync()
    {
        var folder = Dialogs.PickFolder("Sürücü dosyalarının (.inf) bulunduğu klasörü seçin");
        if (folder == null) return;
        if (!Dialogs.ConfirmWarning(
                $"Bu klasördeki ve alt klasörlerindeki TÜM sürücüler (.inf) sisteme eklenecek ve uygun aygıtlara kurulacak:\n\n{folder}\n\n" +
                "Yalnızca üreticinin sitesinden indirdiğiniz sürücüleri kurun. Devam edilsin mi?"))
            return;

        await RunActionAsync(DeviceService.InstallFromFolder(folder));
        await ScanAsync();
    }

    [RelayCommand]
    private async Task ExportDriversAsync()
    {
        var folder = Dialogs.PickFolder("Sürücü yedeğinin kaydedileceği klasörü seçin (boş bir klasör önerilir)");
        if (folder == null) return;
        await RunActionAsync(DeviceService.ExportDrivers(folder));
        Status = "Sürücü yedeği: " + folder + "  •  Geri kurmak için 'Klasörden Sürücü Kur' ile bu klasörü gösterin.";
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        await RunActionAsync(DeviceService.Rescan);
        await Task.Delay(2000);
        await ScanAsync();
    }

    // ================================================================== TEK AYGIT

    [RelayCommand]
    private async Task ToggleDeviceAsync(DeviceInfo? device)
    {
        if (device == null) return;
        bool enable = device.IsDisabled;
        if (!enable && !Dialogs.ConfirmWarning(
                $"'{device.Name}' devre dışı bırakılacak.\n\nKlavye, fare, ekran kartı, disk ya da ağ bağdaştırıcısı gibi bir aygıtı kapatırsanız bilgisayarı kullanamaz hâle gelebilirsiniz. Devam edilsin mi?"))
            return;

        try
        {
            await RunActionAsync(DeviceService.SetEnabled(device, enable));
            await Task.Delay(1500);
            await ScanAsync();
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ReinstallDeviceAsync(DeviceInfo? device)
    {
        if (device == null) return;
        if (!Dialogs.ConfirmWarning(
                $"'{device.Name}' aygıtının kaydı Windows'tan kaldırılacak ve donanım yeniden taranacak; aygıt takılıysa baştan tanınır.\n\n" +
                "Klavye, fare, disk ya da ekran kartında kullanmayın. Devam edilsin mi?"))
            return;

        try
        {
            await RunActionAsync(DeviceService.Reinstall(device));
            await Task.Delay(2500);
            await ScanAsync();
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }

    [RelayCommand]
    private void SearchOnline(DeviceInfo? device)
    {
        if (device == null) return;
        try
        {
            ProcessRunner.ShellStart(DeviceService.SearchUrl(device));
            Status = "Tarayıcıda arama açıldı. Sürücüyü yalnızca üreticinin kendi sitesinden indirin.";
        }
        catch (Exception ex)
        {
            Status = "Açılamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private void CopyHardwareId(DeviceInfo? device)
    {
        if (device == null) return;
        Dialogs.CopyToClipboard(device.HardwareId.Length > 0 ? device.HardwareId : device.DeviceId);
        Status = "Donanım kimliği panoya kopyalandı.";
    }

    [RelayCommand]
    private void OpenDeviceManager()
    {
        try
        {
            ProcessRunner.ShellStart("devmgmt.msc");
        }
        catch (Exception ex)
        {
            Status = "Açılamadı: " + ex.Message;
        }
    }

    // ================================================================== ortak

    private async Task RunActionAsync(RepairAction action)
    {
        if (IsRunning) return;
        var cts = _cts = new CancellationTokenSource();
        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = "Çalışıyor: " + action.Title;
        try
        {
            var ok = await Task.Run(() => _repair.RunAsync(action, Console.Append, cts.Token));
            RunningTitle = (ok ? "Tamamlandı: " : "Hata ile bitti: ") + action.Title;
        }
        catch (OperationCanceledException)
        {
            Console.Append("■ İptal edildi.");
            RunningTitle = "İptal edildi: " + action.Title;
        }
        catch (Exception ex)
        {
            Console.Append("✖ HATA: " + ex.Message);
            RunningTitle = "Hata: " + action.Title;
        }
        finally
        {
            IsRunning = false;
            cts.Dispose();
            _cts = null;
        }
    }

    [RelayCommand] private void Cancel() => _cts?.Cancel();
    [RelayCommand] private void ClearConsole() => Console.Clear();
}
