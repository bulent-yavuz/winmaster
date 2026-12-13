using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>Listede gösterilen tek araç (görsel adresiyle birlikte).</summary>
public sealed class HiddenToolItem
{
    public HiddenTool Tool { get; }
    public string Image { get; }

    public HiddenToolItem(HiddenTool tool)
    {
        Tool = tool;
        Image = Img.Key(tool.Image);
    }
}

/// <summary>3) Gizli Kodlar &amp; Araçlar: kategorilere ayrılmış rehber, "Şimdi Çalıştır" ve "Masaüstüne Kısayol Oluştur".</summary>
public partial class HiddenToolsViewModel : ObservableObject
{
    private readonly List<HiddenToolItem> _all = new();
    private readonly List<GroupViewModel<HiddenToolItem>> _allGroups = new();

    public ObservableCollection<GroupViewModel<HiddenToolItem>> Groups { get; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _status = "Bir kategoriye tıklayarak araçlarını görün. Komutları Win + R kutusuna da yazabilirsiniz.";
    [ObservableProperty] private string _countText = "";

    public HiddenToolsViewModel()
    {
        HiddenToolCatalog catalog;
        try
        {
            catalog = DataService.LoadTools();
        }
        catch (Exception ex)
        {
            Status = "hidden_tools.json okunamadı: " + ex.Message;
            return;
        }

        _all.AddRange(catalog.Tools.Select(t => new HiddenToolItem(t)));

        var names = catalog.Categories.Select(c => c.Name)
            .Concat(catalog.Tools.Select(t => t.Category))
            .Distinct();
        foreach (var name in names)
        {
            var info = catalog.Categories.FirstOrDefault(c => c.Name == name);
            _allGroups.Add(new GroupViewModel<HiddenToolItem>(name, info?.Image ?? "anahtar", info?.Description ?? ""));
        }

        ApplyFilter();
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = (SearchText ?? "").Trim();

        Groups.Clear();
        foreach (var group in _allGroups)
        {
            IEnumerable<HiddenToolItem> items = _all.Where(t => t.Tool.Category == group.Name);
            if (query.Length > 0)
            {
                items = items.Where(t =>
                    t.Tool.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    t.Tool.Display.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                    t.Tool.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase));
            }

            var list = items.ToList();
            group.SetItems(list);
            if (list.Count == 0) continue;

            group.Subtitle = $"{group.Description}  •  {list.Count} araç";
            if (query.Length > 0) group.IsExpanded = true;
            Groups.Add(group);
        }

        CountText = $"{Groups.Sum(g => g.Items.Count)} / {_all.Count} araç";
    }

    [RelayCommand]
    private void Run(HiddenToolItem? item)
    {
        if (item == null) return;
        var tool = item.Tool;
        try
        {
            ProcessRunner.ShellStart(tool.Command, tool.Arguments);
            Status = "Çalıştırıldı: " + tool.Name;
        }
        catch (Exception ex)
        {
            Status = $"'{tool.Name}' çalıştırılamadı: {ex.Message} (Bu araç Windows sürümünüzde bulunmuyor olabilir.)";
        }
    }

    [RelayCommand]
    private void CreateShortcut(HiddenToolItem? item)
    {
        if (item == null) return;
        var tool = item.Tool;
        try
        {
            // .msc / .cpl gibi yalın adlar kısayolda çözülemeyebildiği için System32 içindeki tam yol kullanılır.
            var target = tool.Command;
            if (!System.IO.Path.IsPathRooted(target))
            {
                var inSystem = System.IO.Path.Combine(Environment.SystemDirectory, target);
                var inWindows = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), target);
                if (System.IO.File.Exists(inSystem)) target = inSystem;
                else if (System.IO.File.Exists(inWindows)) target = inWindows;
            }

            var path = ShortcutService.CreateDesktopShortcut(tool.Name, target, tool.Arguments, tool.Description);
            Status = "Masaüstüne kısayol oluşturuldu: " + System.IO.Path.GetFileName(path);
        }
        catch (Exception ex)
        {
            Status = "Kısayol oluşturulamadı: " + ex.Message;
        }
    }

    [RelayCommand]
    private void Copy(HiddenToolItem? item)
    {
        if (item == null) return;
        Dialogs.CopyToClipboard(item.Tool.Display);
        Status = "Komut panoya kopyalandı: " + item.Tool.Display;
    }

    [RelayCommand]
    private void ExpandAll()
    {
        foreach (var g in Groups) g.IsExpanded = true;
    }

    [RelayCommand]
    private void CollapseAll()
    {
        foreach (var g in Groups) g.IsExpanded = false;
    }
}
