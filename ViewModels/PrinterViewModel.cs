using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>9) Yazıcı Merkezi: sorun tespiti, USB aygıtları, yazıcılar, yazdırma kuyruğu ve onarım.</summary>
public partial class PrinterViewModel : ObservableObject, IPageViewModel
{
    private readonly PrinterService _printers;
    private readonly SystemRepairService _repair;
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public ObservableCollection<DiagnosisItem> Diagnosis { get; } = new();
    public ObservableCollection<UsbDeviceInfo> Devices { get; } = new();
    public ObservableCollection<PrinterInfo> Printers { get; } = new();
    public ObservableCollection<PrintJobInfo> Jobs { get; } = new();
    public ObservableCollection<InfoPair> RecentErrors { get; } = new();
    public IReadOnlyList<RepairAction> RepairActions => _printers.RepairActions;
    public ConsoleLog Console { get; } = new();

    [ObservableProperty] private string _diagnosisSubtitle = "Yazıcı neden çalışmıyor? Servis, kuyruk, yazıcılar ve USB bağlantısı denetlenir";
    [ObservableProperty] private string _devicesSubtitle = "Windows'un USB'de gördüğü yazıcı aygıtları ve tanınmayan aygıtlar";
    [ObservableProperty] private string _printersSubtitle = "Kurulu yazıcılar, durumları ve ayarları";
    [ObservableProperty] private string _jobsSubtitle = "Bekleyen ve takılan belgeler";
    [ObservableProperty] private string _errorsSubtitle = "Windows'un yazdırma günlüğündeki son hata ve uyarılar";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _runningTitle = "Onarım işlemlerinin canlı çıktısı";

    [ObservableProperty] private bool _isDiagnosing;
    [ObservableProperty] private bool _isDiagnosisExpanded;
    [ObservableProperty] private bool _isJobsExpanded;
    [ObservableProperty] private bool _isDevicesExpanded;
    [ObservableProperty] private bool _isTerminalOpen;
    [ObservableProperty] private bool _isRunning;

    public PrinterViewModel(PrinterService printers, SystemRepairService repair)
    {
        _printers = printers;
        _repair = repair;
        Console.Append("Yazıcı onarım işlemlerinin çıktısı burada canlı olarak görünür.");
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        await RefreshPrintersAsync();
        await RefreshJobsAsync();
        await RefreshDevicesAsync();
    }

    // ================================================================== SORUN TESPİTİ

    [RelayCommand]
    private async Task DiagnoseAsync()
    {
        if (IsDiagnosing) return;
        IsDiagnosing = true;
        IsDiagnosisExpanded = true;
        DiagnosisSubtitle = "Yazdırma sistemi denetleniyor...";
        try
        {
            var items = await _printers.DiagnoseAsync();
            Diagnosis.Clear();
            foreach (var i in items) Diagnosis.Add(i);

            int bad = items.Count(i => i.BadgeKind == "bad");
            int warn = items.Count(i => i.BadgeKind == "warn");
            DiagnosisSubtitle = bad > 0
                ? $"{bad} sorun, {warn} uyarı bulundu. Kırmızı bulguları açıp adımları izleyin."
                : warn > 0 ? $"{warn} uyarı bulundu, ciddi sorun yok." : "Yazdırma sisteminde sorun görünmüyor.";

            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            DiagnosisSubtitle = "Denetlenemedi: " + ex.Message;
        }
        finally
        {
            IsDiagnosing = false;
        }
    }

    // ================================================================== USB AYGITLARI

    [RelayCommand]
    private async Task RefreshDevicesAsync()
    {
        try
        {
            var list = await _printers.GetDevicesAsync();
            Devices.Clear();
            foreach (var d in list) Devices.Add(d);
            int problems = list.Count(d => d.HasProblem);
            DevicesSubtitle = list.Count == 0
                ? "USB'de yazıcı aygıtı ya da tanınmayan aygıt görünmüyor"
                : $"{list.Count} aygıt" + (problems > 0 ? $"  •  {problems} SORUNLU" : "  •  hepsi çalışıyor");
        }
        catch (Exception ex)
        {
            DevicesSubtitle = "Okunamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task ReinstallDeviceAsync(UsbDeviceInfo? device)
    {
        if (device == null) return;
        if (!Dialogs.ConfirmWarning(
                $"'{device.Name}' aygıtının kaydı Windows'tan kaldırılacak ve donanım yeniden taranacak.\n\n" +
                "Aygıt takılıysa birkaç saniye içinde baştan tanınır. Devam edilsin mi?"))
            return;

        try
        {
            await RunActionAsync(PrinterService.ReinstallDevice(device), confirm: false);
            await Task.Delay(2500);
            await RefreshDevicesAsync();
            await RefreshPrintersAsync();
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }

    // ================================================================== YAZICILAR

    [RelayCommand]
    private async Task RefreshPrintersAsync()
    {
        try
        {
            var list = await _printers.GetPrintersAsync();
            Printers.Clear();
            foreach (var p in list) Printers.Add(p);
            int real = list.Count(p => !p.IsVirtual);
            int trouble = list.Count(p => !p.IsVirtual && (p.HasError || p.IsOffline));
            PrintersSubtitle = $"{real} yazıcı, {list.Count - real} sanal yazıcı" + (trouble > 0 ? $"  •  {trouble} tanesi çevrimdışı / hatalı" : "");
        }
        catch (Exception ex)
        {
            Printers.Clear();
            PrintersSubtitle = "Yazıcılar okunamadı (yazdırma servisi kapalı olabilir): " + ex.Message;
        }
    }

    private async Task PrinterActionAsync(PrinterInfo? printer, Func<string, Task> action, string done)
    {
        if (printer == null) return;
        try
        {
            await action(printer.Name);
            Status = $"{printer.Name}: {done}";
            await RefreshPrintersAsync();
            await RefreshJobsAsync();
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
    }

    [RelayCommand]
    private Task SetDefaultAsync(PrinterInfo? p) => PrinterActionAsync(p, _printers.SetDefaultAsync, "varsayılan yazıcı yapıldı.");

    [RelayCommand]
    private Task PrintTestPageAsync(PrinterInfo? p) => PrinterActionAsync(p, _printers.PrintTestPageAsync, "test sayfası gönderildi.");

    [RelayCommand]
    private Task PausePrinterAsync(PrinterInfo? p) => PrinterActionAsync(p, _printers.PauseAsync, "duraklatıldı.");

    [RelayCommand]
    private Task ResumePrinterAsync(PrinterInfo? p) => PrinterActionAsync(p, _printers.ResumeAsync, "sürdürüldü.");

    [RelayCommand]
    private async Task CancelPrinterJobsAsync(PrinterInfo? p)
    {
        if (p == null) return;
        if (!Dialogs.Confirm($"'{p.Name}' yazıcısının kuyruğundaki TÜM belgeler iptal edilecek. Devam edilsin mi?")) return;
        await PrinterActionAsync(p, _printers.CancelAllJobsAsync, "tüm işler iptal edildi.");
    }

    private void OpenUi(PrinterInfo? p, string verb)
    {
        if (p == null) return;
        try
        {
            _printers.OpenPrintUi(p.Name, verb);
        }
        catch (Exception ex)
        {
            Status = "Açılamadı: " + ex.Message;
        }
    }

    [RelayCommand] private void OpenQueue(PrinterInfo? p) => OpenUi(p, "o");
    [RelayCommand] private void OpenPreferences(PrinterInfo? p) => OpenUi(p, "e");
    [RelayCommand] private void OpenProperties(PrinterInfo? p) => OpenUi(p, "p");

    [RelayCommand]
    private void ResetPreferences(PrinterInfo? p)
    {
        if (p == null) return;
        if (!Dialogs.Confirm(
                $"'{p.Name}' için kaydettiğiniz yazdırma tercihleri (kâğıt boyutu, kalite, çift taraflı, renk...) silinecek ve yazıcı sürücünün varsayılan ayarlarına dönecek.\n\n" +
                "Silmeden önce yedeği alınır. Devam edilsin mi?"))
            return;

        try
        {
            var backup = _printers.ResetPreferences(p.Name);
            Status = $"{p.Name}: tercihler sıfırlandı. Açık programları yeniden başlatın.  •  Yedek: {System.IO.Path.GetFileName(backup)}";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
    }

    [RelayCommand]
    private async Task RemovePrinterAsync(PrinterInfo? p)
    {
        if (p == null) return;
        if (!Dialogs.ConfirmWarning(
                $"'{p.Name}' yazıcısı Windows'tan kaldırılacak.\n\nSürücüsü bilgisayarda kalır; yazıcıyı 'Yazıcı Ekle' ile ya da kabloyu çıkarıp takarak yeniden kurabilirsiniz. " +
                "Bozuk kurulmuş bir yazıcıyı temiz kurmak için kullanılır. Devam edilsin mi?"))
            return;
        await PrinterActionAsync(p, _printers.RemovePrinterAsync, "kaldırıldı.");
    }

    // ================================================================== KUYRUK

    [RelayCommand]
    private async Task RefreshJobsAsync()
    {
        try
        {
            var list = await _printers.GetJobsAsync();
            Jobs.Clear();
            foreach (var j in list) Jobs.Add(j);
            int stuck = list.Count(j => j.IsStuck);
            JobsSubtitle = list.Count == 0 ? "Kuyruk boş" : $"{list.Count} belge bekliyor" + (stuck > 0 ? $"  •  {stuck} TAKILMIŞ" : "");
        }
        catch (Exception ex)
        {
            JobsSubtitle = "Okunamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task CancelJobAsync(PrintJobInfo? job)
    {
        if (job == null) return;
        try
        {
            await _printers.CancelJobAsync(job);
            Status = "İptal edildi: " + job.Title;
        }
        catch (Exception ex)
        {
            Status = $"İptal edilemedi ({ex.Message}). İş takıldıysa 'Takılan İşleri Zorla Temizle' düğmesini kullanın.";
        }

        await Task.Delay(700);
        await RefreshJobsAsync();
    }

    [RelayCommand]
    private async Task CancelAllJobsAsync()
    {
        var names = Jobs.Select(j => j.Printer).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (names.Count == 0)
        {
            Status = "Kuyrukta iptal edilecek iş yok.";
            return;
        }

        if (!Dialogs.Confirm($"Kuyruktaki {Jobs.Count} belgenin tümü iptal edilecek. Devam edilsin mi?")) return;

        foreach (var name in names)
        {
            try
            {
                await _printers.CancelAllJobsAsync(name);
            }
            catch (Exception ex)
            {
                Status = $"{name}: {ex.Message}";
            }
        }

        await Task.Delay(900);
        await RefreshJobsAsync();
        Status = Jobs.Count == 0
            ? "Tüm işler iptal edildi."
            : $"{Jobs.Count} iş iptal edilemedi; 'Takılan İşleri Zorla Temizle' düğmesini kullanın.";
    }

    [RelayCommand]
    private Task ForceClearAsync() => RunRepairAsync(PrinterService.ForceClearQueue);

    [RelayCommand]
    private Task RescanAsync() => RunRepairAsync(PrinterService.RescanDevices);

    // ================================================================== ONARIM

    [RelayCommand]
    private async Task RunRepairAsync(RepairAction? action)
    {
        if (action == null) return;
        await RunActionAsync(action, confirm: true);
        await Task.Delay(1500);
        await RefreshAllAsync();
    }

    private async Task RunActionAsync(RepairAction action, bool confirm)
    {
        if (IsRunning) return;
        if (confirm && !Dialogs.Confirm($"{action.Title}\n\n{action.Description}\n\nBaşlatılsın mı?")) return;

        var cts = _cts = new CancellationTokenSource();
        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = "Çalışıyor: " + action.Title;
        try
        {
            // Biriktirici onarımları sonucu doğrulayan kendi koduyla, diğerleri komut adımlarıyla yürür.
            var ok = PrinterService.IsSpoolerRepair(action)
                ? await _printers.RunSpoolerRepairAsync(action, Console.Append, cts.Token)
                : await Task.Run(() => _repair.RunAsync(action, Console.Append, cts.Token));
            RunningTitle = (ok ? "Tamamlandı: " : "TAMAMLANAMADI (terminale bakın): ") + action.Title;
            Status = ok ? action.Title + ": tamamlandı." : action.Title + ": sonuç alınamadı; nedenleri terminalde yazıyor.";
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

    [RelayCommand]
    private async Task LoadErrorsAsync()
    {
        var list = await _printers.GetRecentErrorsAsync();
        RecentErrors.Clear();
        foreach (var e in list) RecentErrors.Add(e);
        ErrorsSubtitle = list.Count == 0 ? "Son 14 günde yazdırma hatası kaydı yok (ya da günlük kapalı)" : $"Son 14 günde {list.Count} hata / uyarı kaydı";
    }

    [RelayCommand] private void Cancel() => _cts?.Cancel();
    [RelayCommand] private void ClearConsole() => Console.Clear();

    // ------------------------------------------------------------------ Windows araçları

    private void TryStart(string file, string arguments = "")
    {
        try
        {
            ProcessRunner.ShellStart(file, arguments);
        }
        catch (Exception ex)
        {
            Status = "Açılamadı: " + ex.Message;
        }
    }

    [RelayCommand] private void OpenAddPrinter() => TryStart("rundll32.exe", "printui.dll,PrintUIEntry /il");
    [RelayCommand] private void OpenPrinterSettings() => TryStart("ms-settings:printers");
    [RelayCommand] private void OpenDeviceManager() => TryStart("devmgmt.msc");
    [RelayCommand] private void OpenPrintServer() => TryStart("rundll32.exe", "printui.dll,PrintUIEntry /s /t2");
}
