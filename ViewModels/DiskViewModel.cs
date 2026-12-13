using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>14) Disk &amp; Depolama: disk sağlığı, sürücü doluluğu, yer analizi.</summary>
public partial class DiskViewModel : ObservableObject, IPageViewModel
{
    private readonly DiskService _disks;
    private readonly SystemRepairService _repair;
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public ObservableCollection<PhysicalDiskInfo> Disks { get; } = new();
    public ObservableCollection<VolumeInfo> Volumes { get; } = new();
    public ObservableCollection<FolderSizeItem> Items { get; } = new();
    public ConsoleLog Console { get; } = new();

    [ObservableProperty] private string _disksSubtitle = "Diskler okunuyor...";
    [ObservableProperty] private string _volumesSubtitle = "";
    [ObservableProperty] private string _analyzePath = "";
    [ObservableProperty] private string _analyzeSubtitle = "Bir sürücü ya da klasör seçin; en çok yer kaplayanlar büyükten küçüğe sıralanır";
    [ObservableProperty] private bool _isAnalyzing;
    [ObservableProperty] private bool _isAnalyzeExpanded;
    [ObservableProperty] private bool _isDisksExpanded;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isTerminalOpen;
    [ObservableProperty] private string _runningTitle = "Disk iyileştirme ve hata taraması çıktısı";

    public DiskViewModel(DiskService disks, SystemRepairService repair)
    {
        _disks = disks;
        _repair = repair;
        AnalyzePath = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        Volumes.Clear();
        foreach (var volume in _disks.GetVolumes()) Volumes.Add(volume);
        int full = Volumes.Count(v => v.BadgeKind != "ok");
        VolumesSubtitle = $"{Volumes.Count} sürücü" + (full > 0 ? $"  •  {full} tanesi dolmak üzere" : "  •  hepsinde yeterli boş yer var");

        var disks = await _disks.GetPhysicalDisksAsync();
        Disks.Clear();
        foreach (var disk in disks) Disks.Add(disk);
        int bad = disks.Count(d => d.BadgeKind == "bad"), warn = disks.Count(d => d.BadgeKind == "warn");
        DisksSubtitle = disks.Count == 0 ? "Disk sağlık bilgisi okunamadı"
            : bad > 0 ? $"DİKKAT: {bad} diskte ciddi sorun var; hemen yedek alın"
            : warn > 0 ? $"{disks.Count} disk  •  {warn} tanesinde uyarı var"
            : $"{disks.Count} disk  •  hepsi sağlıklı görünüyor";
        if (bad + warn > 0) IsDisksExpanded = true;
    }

    // ------------------------------------------------------------------ yer analizi

    [RelayCommand]
    private void PickAnalyzeFolder()
    {
        var folder = Dialogs.PickFolder("Yer analizi yapılacak klasörü seçin");
        if (folder == null) return;
        AnalyzePath = folder;
        _ = AnalyzeAsync();
    }

    [RelayCommand]
    private Task AnalyzeVolumeAsync(VolumeInfo? volume)
    {
        if (volume == null) return Task.CompletedTask;
        AnalyzePath = volume.Root + "\\";
        return AnalyzeAsync();
    }

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        if (IsAnalyzing) return;
        if (!Directory.Exists(AnalyzePath))
        {
            Dialogs.Info("Klasör bulunamadı: " + AnalyzePath);
            return;
        }

        IsAnalyzing = true;
        IsAnalyzeExpanded = true;
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<string>(m => AnalyzeSubtitle = m);
            var items = await _disks.AnalyzeAsync(AnalyzePath, progress, cts.Token);
            Items.Clear();
            foreach (var item in items.Take(60)) Items.Add(item);
            AnalyzeSubtitle = $"{AnalyzePath}  •  toplam {Format.Bytes(items.Sum(i => i.SizeBytes))}  •  {items.Count} öğe" +
                              (items.Count > 60 ? " (en büyük 60 tanesi gösteriliyor)" : "") +
                              (items.Any(i => i.Inaccessible) ? "  •  bazı klasörler okunamadı" : "");
        }
        catch (OperationCanceledException)
        {
            AnalyzeSubtitle = "Analiz iptal edildi";
        }
        catch (Exception ex)
        {
            AnalyzeSubtitle = "Analiz yapılamadı: " + ex.Message;
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    /// <summary>Klasörün içine girer ve onu analiz eder.</summary>
    [RelayCommand]
    private Task OpenItemAsync(FolderSizeItem? item)
    {
        if (item is not { IsFolder: true }) return Task.CompletedTask;
        AnalyzePath = item.Path;
        return AnalyzeAsync();
    }

    [RelayCommand]
    private Task GoUpAsync()
    {
        var parent = Path.GetDirectoryName(AnalyzePath.TrimEnd('\\'));
        if (string.IsNullOrEmpty(parent)) return Task.CompletedTask;
        AnalyzePath = parent;
        return AnalyzeAsync();
    }

    [RelayCommand]
    private void Reveal(FolderSizeItem? item)
    {
        if (item != null) ProcessRunner.RevealInExplorer(item.Path);
    }

    [RelayCommand]
    private void Cancel()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ bakım

    private async Task RunAsync(RepairAction action)
    {
        if (IsRunning) return;
        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = action.Title + " çalışıyor...";
        var cts = _cts = new CancellationTokenSource();
        try
        {
            bool ok = await Task.Run(() => _repair.RunAsync(action, Console.Append, cts.Token));
            RunningTitle = action.Title + (ok ? " tamamlandı" : " bitti; ayrıntı terminalde");
        }
        catch (OperationCanceledException)
        {
            RunningTitle = action.Title + " iptal edildi";
        }
        catch (Exception ex)
        {
            Console.Append("HATA: " + ex.Message);
            RunningTitle = action.Title + " tamamlanamadı";
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private Task OptimizeAsync(VolumeInfo? volume) => volume == null ? Task.CompletedTask : RunAsync(DiskService.Optimize(volume.Root));

    [RelayCommand]
    private Task CheckAsync(VolumeInfo? volume) => volume == null ? Task.CompletedTask : RunAsync(DiskService.Check(volume.Root));

    [RelayCommand]
    private void ClearConsole() => Console.Clear();

    private static void Open(string target, string arguments = "")
    {
        try
        {
            ProcessRunner.ShellStart(target, arguments);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Açılamadı: " + ex.Message);
        }
    }

    [RelayCommand] private void OpenStorageSettings() => Open("ms-settings:storagesense");
    [RelayCommand] private void OpenDiskManagement() => Open("diskmgmt.msc");
    [RelayCommand] private void OpenDiskCleanup() => Open("cleanmgr.exe");
}
