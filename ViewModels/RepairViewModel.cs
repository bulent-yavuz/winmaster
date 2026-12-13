using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>5) Hatalı Programlar &amp; Onarım Merkezi: çökme kayıtları ve kategorilere ayrılmış onarım araçları.</summary>
public partial class RepairViewModel : ObservableObject, IPageViewModel
{
    private static readonly Dictionary<string, (string Image, string Description)> Categories = new()
    {
        ["Sistem Dosyaları"] = ("onarim", "SFC ve DISM ile Windows dosyalarını denetleme ve onarma"),
        ["Ağ & İnternet"] = ("ag", "Bağlantı sorunları için ağ ayarlarını sıfırlama"),
        ["Windows Update"] = ("guncelleme", "Takılan ya da hata veren güncellemeler"),
        ["Görünüm & Simgeler"] = ("ekran", "Bozuk simgeler ve Dosya Gezgini görünümü"),
        ["Disk"] = ("disk", "Dosya sistemi hata taraması"),
        ["Uygulamalar"] = ("uygulama", "Microsoft Store onarımı")
    };

    private readonly CrashDetectiveService _crashes;
    private readonly SystemRepairService _repair;
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public ObservableCollection<CrashRecord> Crashes { get; } = new();
    public ObservableCollection<CrashSummary> Summaries { get; } = new();
    public ObservableCollection<GroupViewModel<RepairAction>> RepairGroups { get; } = new();
    public ConsoleLog Console { get; } = new();

    [ObservableProperty] private bool _isLoadingCrashes;
    [ObservableProperty] private string _crashStatus = "Olay günlüğü henüz okunmadı.";
    [ObservableProperty] private bool _isTerminalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isRunning;

    [ObservableProperty] private string _runningTitle = "Bir onarım başlattığınızda çıktısı burada canlı görünür.";

    public bool IsIdle => !IsRunning;

    public RepairViewModel(CrashDetectiveService crashes, SystemRepairService repair)
    {
        _crashes = crashes;
        _repair = repair;

        foreach (var category in _repair.Actions.Select(a => a.Category).Distinct())
        {
            var info = Categories.TryGetValue(category, out var i) ? i : ("onarim", "");
            var group = new GroupViewModel<RepairAction>(category, info.Item1, info.Item2);
            group.SetItems(_repair.Actions.Where(a => a.Category == category));
            group.Subtitle = $"{info.Item2}  •  {group.Items.Count} araç";
            RepairGroups.Add(group);
        }

        Console.Append("WinMaster Pro Onarım Terminali hazır.");
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await LoadCrashesAsync();
    }

    [RelayCommand]
    private async Task LoadCrashesAsync()
    {
        IsLoadingCrashes = true;
        CrashStatus = "Olay günlüğü okunuyor...";
        try
        {
            var list = await _crashes.GetRecentAsync(150, 30);
            Crashes.Clear();
            foreach (var c in list) Crashes.Add(c);

            Summaries.Clear();
            foreach (var s in CrashDetectiveService.Summarize(list).Take(6)) Summaries.Add(s);

            CrashStatus = list.Count == 0
                ? "Son 30 günde çöken ya da donan program kaydı yok."
                : $"Son 30 günde {list.Count(c => !c.IsHang)} çökme, {list.Count(c => c.IsHang)} donma kaydı";
        }
        catch (Exception ex)
        {
            CrashStatus = "Olay günlüğü okunamadı: " + ex.Message;
        }
        finally
        {
            IsLoadingCrashes = false;
        }
    }

    [RelayCommand]
    private void OpenCrashLocation(CrashRecord? crash)
    {
        if (crash == null || crash.AppPath.Length == 0)
        {
            CrashStatus = "Bu kayıt için program yolu bilinmiyor.";
            return;
        }

        try
        {
            ProcessRunner.RevealInExplorer(crash.AppPath);
        }
        catch (Exception ex)
        {
            CrashStatus = "Konum açılamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private void OpenReliabilityMonitor()
    {
        try
        {
            ProcessRunner.ShellStart("perfmon.exe", "/rel");
        }
        catch (Exception ex)
        {
            CrashStatus = "Açılamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private async Task RunRepairAsync(RepairAction? action)
    {
        if (action == null || IsRunning) return;

        if (!Dialogs.Confirm($"{action.Title}\n\n{action.Description}\n\nTahmini süre: {action.Duration}\n\nBaşlatılsın mı?"))
            return;

        var cts = _cts = new CancellationTokenSource();
        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = "Çalışıyor: " + action.Title;
        try
        {
            var ok = await Task.Run(() => _repair.RunAsync(action, Console.Append, cts.Token));
            RunningTitle = ok ? "Tamamlandı: " + action.Title : "Hata ile bitti: " + action.Title;
        }
        catch (OperationCanceledException)
        {
            Console.Append("■ İşlem kullanıcı tarafından iptal edildi.");
            Console.Append("");
            RunningTitle = "İptal edildi: " + action.Title;
        }
        catch (Exception ex)
        {
            Console.Append("✖ HATA: " + ex.Message);
            Console.Append("");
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
    private void Cancel() => _cts?.Cancel();

    [RelayCommand]
    private void ClearConsole() => Console.Clear();

    [RelayCommand]
    private void CopyConsole() => Dialogs.CopyToClipboard(Console.Text);
}
