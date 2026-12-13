using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>1) Genel Bakış &amp; Yedekleme: sistem özeti, hızlı sağlık taraması, geri yükleme noktası, Regedit yedek yöneticisi.</summary>
public partial class DashboardViewModel : ObservableObject, IPageViewModel
{
    private readonly SystemInfoService _systemInfo;
    private readonly RestorePointService _restore;
    private readonly RegistryTweakService _registry;
    private readonly TweaksViewModel _tweaks;
    private bool _loaded;

    public ObservableCollection<InfoPair> Summary { get; } = new();
    public ObservableCollection<HealthItem> Health { get; } = new();
    public ObservableCollection<RestorePointInfo> RestorePoints { get; } = new();
    public ObservableCollection<BackupInfo> Backups { get; } = new();

    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _healthSummary = "Henüz tarama yapılmadı.";
    [ObservableProperty] private string _restoreDescription = "WinMaster Pro - ayar değişikliği öncesi";
    [ObservableProperty] private string _protectionText = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private BackupInfo? _selectedBackup;
    [ObservableProperty] private string _summarySubtitle = "Bilgisayarınızın donanım ve Windows bilgileri";
    [ObservableProperty] private string _backupsSubtitle = "Ayar değişikliklerinden önce alınan yedekler";
    [ObservableProperty] private bool _isHealthExpanded;

    public string BackupFolder => AppPaths.BackupDir;

    public DashboardViewModel(SystemInfoService systemInfo, RestorePointService restore,
        RegistryTweakService registry, TweaksViewModel tweaks)
    {
        _systemInfo = systemInfo;
        _restore = restore;
        _registry = registry;
        _tweaks = tweaks;
    }

    public async Task OnActivatedAsync()
    {
        RefreshBackups();
        if (_loaded) return;
        _loaded = true;
        await RefreshSummaryAsync();
        await RefreshRestorePointsAsync();
    }

    [RelayCommand]
    private async Task RefreshSummaryAsync()
    {
        var pairs = await _systemInfo.GetSummaryAsync();
        Summary.Clear();
        foreach (var p in pairs) Summary.Add(p);

        var os = pairs.FirstOrDefault(p => p.Label == "İşletim Sistemi")?.Value;
        var cpu = pairs.FirstOrDefault(p => p.Label == "İşlemci")?.Value;
        if (!string.IsNullOrEmpty(os)) SummarySubtitle = string.IsNullOrEmpty(cpu) ? os : $"{os}  •  {cpu}";
    }

    [RelayCommand]
    private async Task RunHealthScanAsync()
    {
        IsScanning = true;
        HealthSummary = "Taranıyor...";
        try
        {
            var items = await _systemInfo.RunHealthScanAsync();
            Health.Clear();
            foreach (var i in items) Health.Add(i);
            IsHealthExpanded = true;

            int critical = items.Count(i => i.Level == HealthLevel.Critical);
            int warning = items.Count(i => i.Level == HealthLevel.Warning);
            HealthSummary = critical > 0
                ? $"{critical} kritik, {warning} uyarı bulundu."
                : warning > 0
                    ? $"{warning} uyarı bulundu, kritik sorun yok."
                    : "Her şey yolunda görünüyor.";
        }
        catch (Exception ex)
        {
            HealthSummary = "Tarama tamamlanamadı: " + ex.Message;
        }
        finally
        {
            IsScanning = false;
        }
    }

    // ------------------------------------------------------------------ geri yükleme noktası

    private async Task RefreshRestorePointsAsync()
    {
        ProtectionText = _restore.IsProtectionEnabled()
            ? "Sistem Koruması: AÇIK"
            : "Sistem Koruması: KAPALI görünüyor (nokta oluşturmak için önce açın)";
        var points = await _restore.ListAsync();
        RestorePoints.Clear();
        foreach (var p in points) RestorePoints.Add(p);
    }

    [RelayCommand]
    private async Task CreateRestorePointAsync()
    {
        IsBusy = true;
        Status = "Geri yükleme noktası oluşturuluyor (bir dakika kadar sürebilir)...";
        try
        {
            await _restore.CreateAsync(RestoreDescription);
            await RefreshRestorePointsAsync();
            Status = "Geri yükleme noktası oluşturuldu: " + RestoreDescription;
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task EnableProtectionAsync()
    {
        IsBusy = true;
        try
        {
            await _restore.EnableProtectionAsync();
            await RefreshRestorePointsAsync();
            Status = "Sistem Koruması sistem sürücüsünde açıldı.";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenSystemRestore() => TryStart("rstrui.exe");

    [RelayCommand]
    private void OpenProtectionSettings() => TryStart("SystemPropertiesProtection.exe");

    private void TryStart(string file)
    {
        try
        {
            ProcessRunner.ShellStart(file);
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }

    // ------------------------------------------------------------------ Regedit yedek yöneticisi

    [RelayCommand]
    private void RefreshBackups()
    {
        try
        {
            var list = _registry.ListBackups();
            Backups.Clear();
            foreach (var b in list) Backups.Add(b);
            BackupsSubtitle = list.Count == 0
                ? "Henüz yedek yok; ilk ayar değişikliğinde otomatik alınır"
                : $"{list.Count} yedek  •  son: {list[0].CreatedText}";
        }
        catch (Exception ex)
        {
            Status = "Yedekler listelenemedi: " + ex.Message;
        }
    }

    [RelayCommand]
    private void CreateFullSnapshot()
    {
        try
        {
            var path = _registry.CreateFullSnapshot(_tweaks.Definitions);
            RefreshBackups();
            Status = "Tam anlık görüntü alındı: " + System.IO.Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }

    [RelayCommand]
    private void RestoreBackup()
    {
        var backup = SelectedBackup;
        if (backup == null)
        {
            Status = "Önce listeden bir yedek seçin.";
            return;
        }

        if (!Dialogs.Confirm($"Bu yedekteki {backup.EntryCount} değer kayıt defterine geri yazılacak:\n\n{backup.Title}\n{backup.CreatedText}\n\nDevam edilsin mi?"))
            return;

        try
        {
            var count = _registry.Restore(backup);
            RefreshBackups();
            _tweaks.RefreshStates();
            Status = $"{count} değer geri yüklendi. (Geri yükleme öncesi durumun da yedeği alındı.)";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error("Geri yükleme başarısız:\n" + ex.Message);
        }
    }

    [RelayCommand]
    private void DeleteBackup()
    {
        var backup = SelectedBackup;
        if (backup == null)
        {
            Status = "Önce listeden bir yedek seçin.";
            return;
        }

        if (!Dialogs.ConfirmWarning($"Yedek dosyaları (JSON + REG) kalıcı olarak silinecek ve geri alınamaz:\n\n{backup.Title}\n{backup.CreatedText}\n\nSilinsin mi?"))
            return;

        try
        {
            _registry.DeleteBackup(backup);
            RefreshBackups();
            Status = "Yedek silindi.";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }

    [RelayCommand]
    private void ShowRegFile()
    {
        var backup = SelectedBackup;
        if (backup == null)
        {
            Status = "Önce listeden bir yedek seçin.";
            return;
        }

        try
        {
            ProcessRunner.RevealInExplorer(backup.RegPath);
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        try
        {
            ProcessRunner.RevealInExplorer(AppPaths.BackupDir);
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }
}
