using System.IO;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>12) Kurulu Programlar: ne kurulu, ne işe yarıyor, hangi sürüm, şu an çalışıyor mu.</summary>
public partial class ProgramsViewModel : ObservableObject, IPageViewModel
{
    private const string RecentGroup = "Son 30 Günde Kurulanlar";

    private readonly InstalledProgramsService _service;
    private List<InstalledProgram> _all = new();
    private bool _loaded;

    public ObservableCollection<GroupViewModel<InstalledProgram>> Groups { get; } = new();

    [ObservableProperty] private string _status = "Kurulu programlar okunuyor...";
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _showSystemComponents;
    [ObservableProperty] private bool _onlyRunning;
    [ObservableProperty] private bool _isBusy;

    public ProgramsViewModel(InstalledProgramsService service)
    {
        _service = service;
    }

    public async Task OnActivatedAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await RefreshAsync();
    }

    partial void OnSearchTextChanged(string value) => Fill();
    partial void OnShowSystemComponentsChanged(bool value) => Fill();
    partial void OnOnlyRunningChanged(bool value) => Fill();

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            _all = await _service.GetProgramsAsync();
            Fill();
        }
        catch (Exception ex)
        {
            Status = "Programlar okunamadı: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private List<InstalledProgram> Visible()
    {
        var query = SearchText.Trim();
        return _all.Where(p =>
                (ShowSystemComponents || !p.IsSystemComponent) &&
                (!OnlyRunning || p.IsRunning) &&
                (query.Length == 0 ||
                 p.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 p.Publisher.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                 p.Category.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private void Fill()
    {
        var expanded = Groups.Where(g => g.IsExpanded).Select(g => g.Name).ToHashSet();
        var visible = Visible();
        bool searching = SearchText.Trim().Length > 0;
        Groups.Clear();

        void Add(string name, string image, string description, List<InstalledProgram> items)
        {
            if (items.Count == 0) return;
            var group = new GroupViewModel<InstalledProgram>(name, image, description);
            group.SetItems(items);
            long size = items.Sum(p => p.SizeBytes);
            int running = items.Count(p => p.IsRunning);
            group.Subtitle = $"{items.Count} program" + (size > 0 ? $"  •  {Format.Bytes(size)}" : "") + (running > 0 ? $"  •  {running} tanesi şu an çalışıyor" : "");
            group.IsExpanded = expanded.Contains(name) || (searching && visible.Count <= 12);
            Groups.Add(group);
        }

        var limit = DateTime.Now.AddDays(-30);
        Add(RecentGroup, "gorev", "", visible.Where(p => p.InstallDate >= limit).OrderByDescending(p => p.InstallDate).ToList());
        foreach (var (category, image) in InstalledProgramsService.CategoryOrder)
            Add(category, image, "", visible.Where(p => p.Category == category).ToList());

        long total = visible.Sum(p => p.SizeBytes);
        Status = $"{visible.Count} program" + (visible.Count != _all.Count ? $" (toplam {_all.Count})" : "") +
                 $"  •  bildirilen toplam boyut {Format.Bytes(total)}  •  {visible.Count(p => p.IsRunning)} tanesi şu an çalışıyor";
    }

    [RelayCommand]
    private async Task UninstallAsync(InstalledProgram? program)
    {
        if (program == null || !program.CanUninstall) return;
        var warning = program.Category == "Sistem Bileşenleri ve Çalışma Kitaplıkları" || program.Category == "Sürücüler ve Donanım Yazılımları"
            ? "\n\nDİKKAT: Bu bir altyapı bileşeni ya da sürücü. Kaldırılırsa ona bağlı programlar ya da donanım çalışmayabilir."
            : "";
        if (!Dialogs.ConfirmWarning($"\"{program.Name}\" kaldırılacak.{warning}\n\nProgramın kendi kaldırma penceresi açılacak; adımları oradan tamamlayın. Devam edilsin mi?")) return;

        Status = $"\"{program.Name}\" kaldırıcısı çalışıyor; penceresini kapatana kadar bekleniyor...";
        try
        {
            await _service.UninstallAsync(program);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Kaldırıcı başlatılamadı: " + ex.Message);
        }
        await RefreshAsync();
    }

    [RelayCommand]
    private void OpenLocation(InstalledProgram? program)
    {
        if (program is { HasLocation: true }) ProcessRunner.RevealInExplorer(program.InstallLocation);
    }

    [RelayCommand]
    private void SearchOnline(InstalledProgram? program)
    {
        if (program == null) return;
        try
        {
            ProcessRunner.ShellStart("https://www.bing.com/search?q=" + Uri.EscapeDataString($"{program.Name} {program.Publisher} nedir ne işe yarar"));
        }
        catch (Exception ex)
        {
            Dialogs.Error("Tarayıcı açılamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void CopyInfo(InstalledProgram? program)
    {
        if (program == null) return;
        Dialogs.CopyToClipboard($"{program.Name}\nSürüm: {program.VersionText}\nYayıncı: {program.Publisher}\nKurulum: {program.InstallDateText}\n" +
                                $"Boyut: {program.SizeText}\nMimari: {program.Architecture}\nKlasör: {program.InstallLocation}");
        Status = $"\"{program.Name}\" bilgileri panoya kopyalandı";
    }

    [RelayCommand]
    private void ExportCsv()
    {
        try
        {
            var file = _service.ExportCsv(Visible());
            Status = "Liste Masaüstü'ne kaydedildi: " + System.IO.Path.GetFileName(file);
            ProcessRunner.RevealInExplorer(file);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Liste kaydedilemedi: " + ex.Message);
        }
    }

    [RelayCommand]
    private void OpenAppsSettings()
    {
        try
        {
            ProcessRunner.ShellStart("ms-settings:appsfeatures");
        }
        catch (Exception ex)
        {
            Dialogs.Error("Ayarlar açılamadı: " + ex.Message);
        }
    }
}
