using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>4) Başlangıç &amp; Fazlalık Analizcisi: kayıtlar kaynağına göre dört kategoriye ayrılır.</summary>
public partial class StartupViewModel : ObservableObject, IPageViewModel
{
    private readonly StartupScannerService _scanner;
    private readonly RegistryTweakService _registry;
    private List<StartupEntry> _all = new();
    private bool _scannedOnce;

    private readonly Dictionary<StartupSource, GroupViewModel<StartupEntry>> _groupBySource = new()
    {
        [StartupSource.RegistryRun] = new("Kayıt Defteri (Run Anahtarları)", "kayit_defteri", "Regedit'teki Run / RunOnce kayıtları"),
        [StartupSource.StartupFolder] = new("Başlangıç Klasörleri", "gezgin", "Başlangıç klasörlerine bırakılmış kısayollar"),
        [StartupSource.ScheduledTask] = new("Görev Zamanlayıcı", "gorev", "Zamanlanmış ve oturum açılışında çalışan görevler"),
        [StartupSource.Service] = new("Servisler", "servis", "Arka planda otomatik başlayan servisler")
    };

    public ObservableCollection<GroupViewModel<StartupEntry>> Groups { get; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _includeMicrosoft;
    [ObservableProperty] private bool _onlyProblems;
    [ObservableProperty] private bool _isScanning;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private string _summaryText = "Henüz tarama yapılmadı.";

    public StartupViewModel(StartupScannerService scanner, RegistryTweakService registry)
    {
        _scanner = scanner;
        _registry = registry;
        foreach (var g in _groupBySource.Values) Groups.Add(g);
    }

    public async Task OnActivatedAsync()
    {
        if (_scannedOnce) return;
        _scannedOnce = true;
        await ScanAsync();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnOnlyProblemsChanged(bool value) => ApplyFilter();

    [RelayCommand]
    private async Task ScanAsync()
    {
        IsScanning = true;
        try
        {
            var progress = new Progress<string>(m => Status = m);
            _all = await _scanner.ScanAsync(IncludeMicrosoft, progress);
            foreach (var e in _all) e.Image = _groupBySource[e.Source].Image;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            Status = "Tarama hatası: " + ex.Message;
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void ApplyFilter()
    {
        var query = (SearchText ?? "").Trim();
        bool filtering = query.Length > 0 || OnlyProblems;

        foreach (var (source, group) in _groupBySource)
        {
            IEnumerable<StartupEntry> items = _all.Where(e => e.Source == source);
            if (OnlyProblems) items = items.Where(e => e.IsBroken || e.IsUnsigned);
            if (query.Length > 0)
            {
                items = items.Where(e =>
                    e.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    e.Command.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    e.Publisher.Contains(query, StringComparison.CurrentCultureIgnoreCase));
            }

            var list = items.ToList();
            group.SetItems(list);
            if (filtering) group.IsExpanded = list.Count > 0;
        }

        UpdateSummary();
    }

    private void UpdateSummary()
    {
        foreach (var (source, group) in _groupBySource)
        {
            var all = _all.Where(e => e.Source == source).ToList();
            int broken = all.Count(e => e.IsBroken);
            int unsigned = all.Count(e => e.IsUnsigned);
            var text = $"{all.Count} kayıt";
            if (broken > 0) text += $"  •  {broken} BOZUK";
            if (unsigned > 0) text += $"  •  {unsigned} imzasız";
            if (group.Items.Count != all.Count) text += $"  •  gösterilen {group.Items.Count}";
            group.Subtitle = text;
        }

        SummaryText =
            $"Toplam {_all.Count} kayıt  •  {_all.Count(e => e.IsBroken)} bozuk/yetim  •  " +
            $"{_all.Count(e => e.IsUnsigned)} imzasız  •  {_all.Count(e => !e.IsEnabled)} devre dışı";
    }

    [RelayCommand]
    private async Task ToggleEnabledAsync(StartupEntry? entry)
    {
        if (entry == null) return;

        bool enable = !entry.IsEnabled;
        if (!enable && entry.Source == StartupSource.Service &&
            !Dialogs.ConfirmWarning($"'{entry.Name}' servisi devre dışı bırakılacak.\n\nBir programın ya da donanımın çalışması bu servise bağlı olabilir. Devam edilsin mi?"))
            return;

        try
        {
            await _scanner.SetEnabledAsync(entry, enable);
            Status = $"{entry.Name}: {(enable ? "etkinleştirildi" : "devre dışı bırakıldı")}.";
            UpdateSummary();
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
    }

    [RelayCommand]
    private async Task RemoveAsync(StartupEntry? entry)
    {
        if (entry == null) return;

        if (!Dialogs.ConfirmWarning(
                $"Bu başlangıç kaydı kalıcı olarak kaldırılacak:\n\n{entry.Name}\n{entry.SourceText}\n{entry.Command}\n\n" +
                "Kaldırmadan önce yedeği alınır (Yedekler klasörü). Devam edilsin mi?"))
            return;

        try
        {
            var backup = await _scanner.RemoveAsync(entry);
            _all.Remove(entry);
            _groupBySource[entry.Source].Items.Remove(entry);
            UpdateSummary();
            Status = $"Kaldırıldı: {entry.Name}  •  Yedek: {backup}";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
            Dialogs.Error(ex.Message);
        }
    }

    [RelayCommand]
    private void OpenFileLocation(StartupEntry? entry)
    {
        if (entry == null) return;
        try
        {
            ProcessRunner.RevealInExplorer(entry.FilePath);
        }
        catch (Exception ex)
        {
            Status = "Konum açılamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private void OpenSource(StartupEntry? entry)
    {
        if (entry == null) return;
        try
        {
            switch (entry.Source)
            {
                case StartupSource.RegistryRun:
                case StartupSource.Service:
                    _registry.OpenInRegedit(entry.Hive, entry.RegPath);
                    break;
                case StartupSource.StartupFolder:
                    ProcessRunner.RevealInExplorer(entry.ItemFile);
                    break;
                case StartupSource.ScheduledTask:
                    ProcessRunner.ShellStart("taskschd.msc");
                    Status = "Görev yolu: " + entry.TechnicalName;
                    break;
            }
        }
        catch (Exception ex)
        {
            Status = "Kaynak açılamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private void CopyCommandLine(StartupEntry? entry)
    {
        if (entry == null) return;
        Dialogs.CopyToClipboard(entry.Command);
        Status = "Komut panoya kopyalandı.";
    }
}
