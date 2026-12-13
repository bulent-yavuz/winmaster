using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>16) Süreçler &amp; Servisler: çalışan programlar, Windows servisleri, kapatma zamanlayıcısı.</summary>
public partial class ProcessViewModel : ObservableObject, IPageViewModel
{
    private static readonly int[] TimerMinutes = { 10, 15, 30, 45, 60, 90, 120, 180, 240 };

    private readonly ProcessService _service;
    private List<ProcessGroupInfo> _processes = new();
    private List<ServiceItemInfo> _services = new();
    private bool _loaded;

    public ObservableCollection<ProcessGroupInfo> Processes { get; } = new();
    public ObservableCollection<GroupViewModel<ServiceItemInfo>> ServiceGroups { get; } = new();
    public IReadOnlyList<string> TimerOptions { get; } = TimerMinutes.Select(m => m < 60 ? $"{m} dakika sonra" : m % 60 == 0 ? $"{m / 60} saat sonra" : $"{m} dakika sonra").ToList();

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _processSubtitle = "Çalışan programlar okunuyor...";
    [ObservableProperty] private string _processSearch = "";
    [ObservableProperty] private bool _showSystemProcesses;
    [ObservableProperty] private bool _isProcessBusy;
    [ObservableProperty] private bool _isProcessExpanded;
    [ObservableProperty] private string _serviceSubtitle = "Servisler okunuyor...";
    [ObservableProperty] private string _serviceSearch = "";
    [ObservableProperty] private bool _isServiceBusy;
    [ObservableProperty] private int _timerIndex = 4;
    [ObservableProperty] private string _timerSubtitle = "Bilgisayarı belirlediğiniz süre sonra kapatır ya da yeniden başlatır";

    public ProcessViewModel(ProcessService service)
    {
        _service = service;
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await Task.WhenAll(RefreshProcessesAsync(), RefreshServicesAsync());
    }

    // ================================================================== SÜREÇLER

    partial void OnProcessSearchChanged(string value) => FillProcesses();
    partial void OnShowSystemProcessesChanged(bool value) => FillProcesses();

    [RelayCommand]
    private async Task RefreshProcessesAsync()
    {
        if (IsProcessBusy) return;
        IsProcessBusy = true;
        try
        {
            _processes = await _service.GetProcessesAsync();
            FillProcesses();
        }
        catch (Exception ex)
        {
            ProcessSubtitle = "Okunamadı: " + ex.Message;
        }
        finally
        {
            IsProcessBusy = false;
        }
    }

    private void FillProcesses()
    {
        var query = ProcessSearch.Trim();
        var visible = _processes.Where(p =>
            (ShowSystemProcesses || !p.IsCritical) &&
            (query.Length == 0 || p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             p.Description.Contains(query, StringComparison.OrdinalIgnoreCase) || p.Company.Contains(query, StringComparison.OrdinalIgnoreCase))).ToList();

        Processes.Clear();
        foreach (var process in visible.Take(query.Length > 0 ? 200 : 50)) Processes.Add(process);

        var top = _processes.FirstOrDefault(p => !p.IsCritical);
        ProcessSubtitle = $"{_processes.Sum(p => p.Count)} süreç  •  toplam {Format.Bytes(_processes.Sum(p => p.MemoryBytes))} bellek" +
                          (top != null ? $"  •  en çok bellek: {top.Name} ({Format.Bytes(top.MemoryBytes)})" : "") +
                          (query.Length == 0 && visible.Count > 50 ? "  •  en çok bellek kullanan 50 program gösteriliyor" : "");
    }

    [RelayCommand]
    private async Task KillAsync(ProcessGroupInfo? process)
    {
        if (process == null || !process.CanKill) return;
        if (!Dialogs.ConfirmWarning($"\"{process.Title}\" sonlandırılacak" + (process.Count > 1 ? $" ({process.Count} süreç)" : "") +
                                    ".\n\nProgram kapanma fırsatı bulamadan durdurulur; içinde KAYDEDİLMEMİŞ çalışma varsa kaybolur. Devam edilsin mi?")) return;
        try
        {
            int failed = _service.Kill(process);
            Status = failed == 0 ? $"\"{process.Name}\" sonlandırıldı" : $"\"{process.Name}\": {failed} süreç sonlandırılamadı (erişim reddedildi)";
        }
        catch (Exception ex)
        {
            Dialogs.Error("Sonlandırılamadı: " + ex.Message);
        }
        await RefreshProcessesAsync();
    }

    [RelayCommand]
    private void OpenProcessLocation(ProcessGroupInfo? process)
    {
        if (process is { HasPath: true }) ProcessRunner.RevealInExplorer(process.Path);
    }

    [RelayCommand]
    private void SearchProcess(ProcessGroupInfo? process)
    {
        if (process == null) return;
        try
        {
            ProcessRunner.ShellStart("https://www.bing.com/search?q=" + Uri.EscapeDataString($"{process.Name}.exe nedir"));
        }
        catch (Exception ex)
        {
            Dialogs.Error("Tarayıcı açılamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenTaskManager()
    {
        try
        {
            ProcessRunner.ShellStart("taskmgr.exe");
        }
        catch (Exception ex)
        {
            Dialogs.Error("Görev Yöneticisi açılamadı: " + ex.Message);
        }
    }

    // ================================================================== SERVİSLER

    partial void OnServiceSearchChanged(string value) => FillServices();

    [RelayCommand]
    private async Task RefreshServicesAsync()
    {
        if (IsServiceBusy) return;
        IsServiceBusy = true;
        try
        {
            _services = await _service.GetServicesAsync();
            FillServices();
        }
        catch (Exception ex)
        {
            ServiceSubtitle = "Servisler okunamadı: " + ex.Message;
        }
        finally
        {
            IsServiceBusy = false;
        }
    }

    private void FillServices()
    {
        var expanded = ServiceGroups.Where(g => g.IsExpanded).Select(g => g.Name).ToHashSet();
        var query = ServiceSearch.Trim();
        var visible = _services.Where(s => query.Length == 0 ||
                                           s.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                           s.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                           s.Description.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        ServiceGroups.Clear();
        foreach (var (name, image, description) in new[]
                 {
                     (ProcessService.GroupOptional, "temizlik", "Çoğu bilgisayarda gerekmeyen servisler. Her birinin içinde ne işe yaradığı ve ne zaman DOKUNULMAMASI gerektiği yazıyor."),
                     (ProcessService.GroupThirdParty, "uygulama", "Windows ile gelmeyen, kurduğunuz programların (antivirüs, yazıcı, veritabanı, güncelleyiciler) eklediği servisler."),
                     (ProcessService.GroupRunning, "servis", "Windows'un şu anda çalışan kendi servisleri. Çoğuna dokunmamak gerekir."),
                     (ProcessService.GroupStopped, "servis", "Windows'un şu anda çalışmayan servisleri; gerektiğinde kendiliğinden başlarlar.")
                 })
        {
            var items = visible.Where(s => s.Group == name).ToList();
            if (items.Count == 0) continue;
            var group = new GroupViewModel<ServiceItemInfo>(name, image, description);
            group.SetItems(items);
            group.Subtitle = $"{items.Count} servis  •  {items.Count(s => s.IsRunning)} tanesi çalışıyor";
            group.IsExpanded = expanded.Contains(name) || (query.Length > 0 && visible.Count <= 15);
            ServiceGroups.Add(group);
        }
        ServiceSubtitle = $"{_services.Count} servis  •  {_services.Count(s => s.IsRunning)} tanesi çalışıyor  •  " +
                          $"{_services.Count(s => !s.IsMicrosoft)} tanesi sonradan kurulan programlara ait";
    }

    private async Task ChangeAsync(ServiceItemInfo? item, Func<ServiceItemInfo, Task> change, string done)
    {
        if (item == null) return;
        try
        {
            await change(item);
            Status = $"{item.Title}: {done}  •  durum: {item.State}, başlangıç: {item.StartType}";
        }
        catch (Exception ex)
        {
            Dialogs.Error($"{item.Title}\n\nİşlem yapılamadı: {ex.Message}");
        }
    }

    [RelayCommand]
    private Task StartServiceAsync(ServiceItemInfo? item) => ChangeAsync(item, s => _service.SetRunningAsync(s, true), "başlatıldı");

    [RelayCommand]
    private Task StopServiceAsync(ServiceItemInfo? item)
    {
        if (item == null || !Dialogs.Confirm($"\"{item.Title}\" servisi durdurulacak.\n\nBu servise bağlı programlar çalışmayabilir. Bilgisayar yeniden başlatılınca (başlangıç türü Otomatik ise) yeniden başlar. Devam edilsin mi?"))
            return Task.CompletedTask;
        return ChangeAsync(item, s => _service.SetRunningAsync(s, false), "durduruldu");
    }

    [RelayCommand]
    private Task SetAutoAsync(ServiceItemInfo? item) => ChangeAsync(item, s => _service.SetStartTypeAsync(s, "auto"), "başlangıç türü Otomatik yapıldı");

    [RelayCommand]
    private Task SetManualAsync(ServiceItemInfo? item) => ChangeAsync(item, s => _service.SetStartTypeAsync(s, "demand"), "başlangıç türü Elle yapıldı");

    [RelayCommand]
    private Task SetDisabledAsync(ServiceItemInfo? item)
    {
        if (item == null || !Dialogs.ConfirmWarning($"\"{item.Title}\" servisi DEVRE DIŞI bırakılacak; Windows açılışında ve bir program istediğinde başlamayacak.\n\n" +
                                                    "Önce kayıt defteri yedeği alınır; Genel Bakış sekmesinden geri yüklenebilir ya da buradan yeniden Otomatik / Elle yapılabilir. Devam edilsin mi?"))
            return Task.CompletedTask;
        return ChangeAsync(item, s => _service.SetStartTypeAsync(s, "disabled"), "devre dışı bırakıldı");
    }

    [RelayCommand]
    private void OpenServicesConsole()
    {
        try
        {
            ProcessRunner.ShellStart("services.msc");
        }
        catch (Exception ex)
        {
            Dialogs.Error("Hizmetler açılamadı: " + ex.Message);
        }
    }

    // ================================================================== ZAMANLAYICI

    private async Task ScheduleAsync(bool restart)
    {
        int minutes = TimerMinutes[Math.Clamp(TimerIndex, 0, TimerMinutes.Length - 1)];
        var what = restart ? "yeniden başlatılacak" : "kapatılacak";
        if (!Dialogs.Confirm($"Bilgisayar {TimerOptions[TimerIndex]} {what}.\n\nO sırada açık olan programlar zorla kapatılır; kaydedilmemiş işler kaybolur. \"Zamanlayıcıyı İptal Et\" ile vazgeçebilirsiniz. Kurulsun mu?")) return;
        try
        {
            await ProcessService.ScheduleShutdownAsync(minutes, restart);
            TimerSubtitle = $"KURULU: bilgisayar {DateTime.Now.AddMinutes(minutes):HH:mm} saatinde {what}";
        }
        catch (Exception ex)
        {
            Dialogs.Error("Zamanlayıcı kurulamadı: " + ex.Message);
        }
    }

    [RelayCommand] private Task ScheduleShutdownAsync() => ScheduleAsync(false);
    [RelayCommand] private Task ScheduleRestartAsync() => ScheduleAsync(true);

    [RelayCommand]
    private async Task CancelShutdownAsync()
    {
        TimerSubtitle = await ProcessService.CancelShutdownAsync() ? "Zamanlayıcı iptal edildi" : "Kurulu bir zamanlayıcı yok";
    }
}
