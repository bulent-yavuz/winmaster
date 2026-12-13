using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>15) Güvenlik Denetimi: koruma, güncelleme, hesaplar, uzaktan erişim, şifreleme.</summary>
public partial class SecurityAuditViewModel : ObservableObject, IPageViewModel
{
    private readonly SecurityAuditService _audit;
    private readonly SystemRepairService _repair;
    private CancellationTokenSource? _cts;
    private bool _loaded;

    public ObservableCollection<GroupViewModel<DiagnosisItem>> Groups { get; } = new();
    public ConsoleLog Console { get; } = new();
    public bool HasDefender => SecurityAuditService.HasDefender;

    [ObservableProperty] private string _scoreText = "—";
    [ObservableProperty] private string _summary = "Denetim başlatılıyor...";
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isTerminalOpen;
    [ObservableProperty] private string _runningTitle = "Virüs taraması ve tanım güncellemesi çıktısı";

    public SecurityAuditViewModel(SecurityAuditService audit, SystemRepairService repair)
    {
        _audit = audit;
        _repair = repair;
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await ScanAsync();
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (IsScanning) return;
        IsScanning = true;
        Summary = "Güvenlik ayarları okunuyor...";
        try
        {
            var items = await _audit.RunAsync();
            Groups.Clear();
            foreach (var (name, image, description) in SecurityAuditService.Categories)
            {
                var matches = items.Where(i => i.Category == name)
                    .OrderBy(i => i.BadgeKind switch { "bad" => 0, "warn" => 1, "off" => 2, _ => 3 }).ToList();
                if (matches.Count == 0) continue;
                int bad = matches.Count(i => i.BadgeKind == "bad"), warn = matches.Count(i => i.BadgeKind == "warn");
                var group = new GroupViewModel<DiagnosisItem>(name, image, description);
                group.SetItems(matches);
                group.Subtitle = bad > 0 ? $"{bad} sorun" + (warn > 0 ? $", {warn} uyarı" : "") : warn > 0 ? $"{warn} uyarı" : "Sorun yok";
                group.IsExpanded = bad + warn > 0;
                Groups.Add(group);
            }

            int score = SecurityAuditService.Score(items);
            int problems = items.Count(i => i.BadgeKind == "bad"), warnings = items.Count(i => i.BadgeKind == "warn");
            ScoreText = score.ToString();
            Summary = problems + warnings == 0
                ? "Denetlenen ayarların hepsi yerinde."
                : $"{problems} sorun ve {warnings} uyarı bulundu. Kırmızı olanlardan başlayın; her bulgunun içinde ne yapılacağı yazıyor.";
        }
        catch (Exception ex)
        {
            Summary = "Denetim tamamlanamadı: " + ex.Message;
        }
        finally
        {
            IsScanning = false;
        }
    }

    /// <summary>Bulgunun yanındaki "şurayı aç" düğmesi. Hedef "program.exe bağımsız değişkenler" biçiminde olabilir.</summary>
    [RelayCommand]
    private void RunItemAction(DiagnosisItem? item)
    {
        if (item is not { HasAction: true }) return;
        try
        {
            var target = item.ActionTarget;
            int split = target.IndexOf(".exe ", StringComparison.OrdinalIgnoreCase);
            if (split > 0) ProcessRunner.ShellStart(target[..(split + 4)], target[(split + 5)..]);
            else ProcessRunner.ShellStart(target);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Açılamadı: " + ex.Message);
        }
    }

    private async Task RunAsync(RepairAction action)
    {
        if (IsRunning) return;
        if (!HasDefender)
        {
            Dialogs.Info("Bu bilgisayarda Windows Defender bulunamadı. Taramayı kurulu antivirüs programınızdan başlatın.");
            return;
        }
        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = action.Title + " çalışıyor...";
        var cts = _cts = new CancellationTokenSource();
        try
        {
            await Task.Run(() => _repair.RunAsync(action, Console.Append, cts.Token));
            RunningTitle = action.Title + " bitti; sonuç terminalde";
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
        await ScanAsync();
    }

    [RelayCommand] private Task QuickScanAsync() => RunAsync(SecurityAuditService.QuickScan);
    [RelayCommand] private Task UpdateSignaturesAsync() => RunAsync(SecurityAuditService.UpdateSignatures);

    [RelayCommand]
    private void Cancel()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void ClearConsole() => Console.Clear();

    private static void Open(string target)
    {
        try
        {
            ProcessRunner.ShellStart(target);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Açılamadı: " + ex.Message);
        }
    }

    [RelayCommand] private void OpenWindowsSecurity() => Open("windowsdefender:");
    [RelayCommand] private void OpenWindowsUpdate() => Open("ms-settings:windowsupdate");
}
