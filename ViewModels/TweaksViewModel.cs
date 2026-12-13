using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>Bir ayar kartında gösterilen tek kayıt defteri satırı.</summary>
public partial class TweakActionLine : ObservableObject
{
    private readonly RegistryTweakService _service;
    public RegistryActionDef Def { get; }

    public string FullPath { get; }
    public string ValueName { get; }
    public string TypeText { get; }
    public string EnabledText { get; }
    public string DefaultText { get; }
    public string? Note { get; }
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    [ObservableProperty]
    private string _currentText = "";

    public TweakActionLine(RegistryActionDef def, RegistryTweakService service)
    {
        Def = def;
        _service = service;
        FullPath = RegistryTweakService.FullPath(def.Hive, def.Path);
        ValueName = def.Name.Length == 0 ? "(Varsayılan)" : def.Name;
        TypeText = def.Type.ToLowerInvariant() switch
        {
            "dword" => "REG_DWORD",
            "qword" => "REG_QWORD",
            "expandstring" => "REG_EXPAND_SZ",
            "multistring" => "REG_MULTI_SZ",
            "binary" => "REG_BINARY",
            _ => "REG_SZ"
        };
        EnabledText = RegistryTweakService.DisplayValue(RegistryTweakService.Canonical(def.EnabledValue, def.Type), def.Type);
        DefaultText = RegistryTweakService.DisplayValue(RegistryTweakService.Canonical(def.DefaultValue, def.Type), def.Type);
        Note = def.Note;
    }

    public void Refresh() => CurrentText = RegistryTweakService.DisplayValue(_service.ReadCurrent(Def), Def.Type);
}

/// <summary>Tek bir ayar kartı: anlık durumu okur, anahtar değişince kayıt defterine yazar.</summary>
public partial class TweakItemViewModel : ObservableObject
{
    private readonly RegistryTweakService _service;
    private bool _suppress;

    public TweakDefinition Def { get; }
    public ObservableCollection<TweakActionLine> Lines { get; } = new();

    public string Image { get; }
    public bool IsSupported { get; }
    public string SupportNote { get; }
    public string RestartText { get; }
    public bool IsRisky => Def.Risk != "Düşük";
    public string RiskText => "Risk: " + Def.Risk;

    [ObservableProperty]
    private bool _isApplied;

    /// <summary>Kullanıcıya gösterilecek mesaj üretildiğinde tetiklenir.</summary>
    public event Action<string>? Message;

    /// <summary>Ayarın durumu değiştiğinde (kategori özetlerini güncellemek için) tetiklenir.</summary>
    public event Action? StateChanged;

    public TweakItemViewModel(TweakDefinition def, RegistryTweakService service, int currentBuild)
    {
        Def = def;
        _service = service;
        Image = Img.Key(def.Image);
        IsSupported = def.MinBuild <= 0 || currentBuild >= def.MinBuild;
        SupportNote = IsSupported ? "" : $"Bu ayar Windows yapı {def.MinBuild} ve sonrasında geçerlidir (sizde: {currentBuild}).";
        RestartText = def.Restart switch
        {
            "Explorer" => "Dosya Gezgini yeniden başlatılınca etkinleşir",
            "Oturum" => "Oturumu kapatıp açınca etkinleşir",
            "Yeniden Başlatma" => "Bilgisayar yeniden başlatılınca etkinleşir",
            _ => "Anında etkinleşir"
        };
        foreach (var a in def.Actions) Lines.Add(new TweakActionLine(a, service));
        Refresh();
    }

    /// <summary>Kayıt defterindeki gerçek durumu yeniden okur (yazma tetiklemeden).</summary>
    public void Refresh()
    {
        _suppress = true;
        try
        {
            IsApplied = _service.IsApplied(Def);
            foreach (var line in Lines) line.Refresh();
        }
        finally
        {
            _suppress = false;
        }
    }

    partial void OnIsAppliedChanged(bool value)
    {
        if (_suppress) return;

        try
        {
            var backup = _service.Apply(Def, value);
            Message?.Invoke($"{(value ? "AÇILDI" : "VARSAYILANA DÖNDÜ")}: {Def.Name}  •  {RestartText}  •  Yedek: {System.IO.Path.GetFileName(backup)}");
        }
        catch (Exception ex)
        {
            Message?.Invoke($"HATA ({Def.Name}): {ex.Message}");
        }

        // Bağlama güncellemesi sürerken özelliği yeniden değiştirmek yok sayılabildiği için
        // gerçek durumu bir sonraki arayüz turunda okuyoruz (başarısızlıkta anahtar geri döner).
        Application.Current.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            Refresh();
            StateChanged?.Invoke();
        }));
    }

    [RelayCommand]
    private void OpenInRegedit(TweakActionLine? line)
    {
        var target = line ?? Lines.FirstOrDefault();
        if (target == null) return;
        try
        {
            _service.OpenInRegedit(target.Def.Hive, target.Def.Path);
        }
        catch (Exception ex)
        {
            Message?.Invoke("Regedit açılamadı: " + ex.Message);
        }
    }

    [RelayCommand]
    private void CopyPath(TweakActionLine? line)
    {
        var target = line ?? Lines.FirstOrDefault();
        if (target == null) return;
        Dialogs.CopyToClipboard(target.FullPath);
        Message?.Invoke("Yol panoya kopyalandı: " + target.FullPath);
    }
}

/// <summary>2) Şeffaf Regedit &amp; İnce Ayarlar: ayarlar kategorilere ayrılmış, kapalı kartlar halinde gösterilir.</summary>
public partial class TweaksViewModel : ObservableObject, IPageViewModel
{
    private readonly RegistryTweakService _service;
    private readonly List<TweakItemViewModel> _all = new();
    private readonly List<GroupViewModel<TweakItemViewModel>> _allGroups = new();

    public IReadOnlyList<TweakDefinition> Definitions { get; private set; } = Array.Empty<TweakDefinition>();

    /// <summary>Filtreye uyan en az bir ayarı olan kategoriler.</summary>
    public ObservableCollection<GroupViewModel<TweakItemViewModel>> Groups { get; } = new();

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _onlyApplied;
    [ObservableProperty] private string _status = "Bir kategoriye tıklayarak açın. Her değişiklikten önce yedek otomatik alınır.";
    [ObservableProperty] private string _countText = "";

    public TweaksViewModel(RegistryTweakService service)
    {
        _service = service;
        Load();
    }

    private void Load()
    {
        TweakCatalog catalog;
        try
        {
            catalog = DataService.LoadTweaks();
        }
        catch (Exception ex)
        {
            Status = "tweaks.json okunamadı: " + ex.Message;
            return;
        }

        Definitions = catalog.Tweaks;
        int build = SystemInfoService.CurrentBuild;
        foreach (var def in Definitions)
        {
            var item = new TweakItemViewModel(def, _service, build);
            item.Message += m => Status = m;
            item.StateChanged += UpdateSummaries;
            _all.Add(item);
        }

        // Kategori sırası ve görselleri JSON'daki "categories" listesinden gelir.
        foreach (var name in Definitions.Select(d => d.Category).Distinct())
        {
            var info = catalog.Categories.FirstOrDefault(c => c.Name == name);
            _allGroups.Add(new GroupViewModel<TweakItemViewModel>(name, info?.Image ?? "kayit_defteri", info?.Description ?? ""));
        }
        _allGroups.Sort((a, b) => Order(catalog, a.Name).CompareTo(Order(catalog, b.Name)));

        ApplyFilter();
    }

    private static int Order(TweakCatalog catalog, string name)
    {
        var index = catalog.Categories.FindIndex(c => c.Name == name);
        return index < 0 ? int.MaxValue : index;
    }

    public Task OnActivatedAsync()
    {
        RefreshStates();
        return Task.CompletedTask;
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();
    partial void OnOnlyAppliedChanged(bool value) => ApplyFilter();

    private void ApplyFilter()
    {
        var query = (SearchText ?? "").Trim();
        bool filtering = query.Length > 0 || OnlyApplied;

        Groups.Clear();
        foreach (var group in _allGroups)
        {
            IEnumerable<TweakItemViewModel> items = _all.Where(i => i.Def.Category == group.Name);
            if (OnlyApplied) items = items.Where(i => i.IsApplied);
            if (query.Length > 0)
            {
                items = items.Where(i =>
                    Contains(i.Def.Name, query) || Contains(i.Def.Description, query) ||
                    i.Lines.Any(l => Contains(l.FullPath, query) || Contains(l.ValueName, query)));
            }

            var list = items.ToList();
            group.SetItems(list);
            if (list.Count == 0) continue;

            // Arama yapılırken eşleşen kategoriler kendiliğinden açılır.
            if (filtering) group.IsExpanded = true;
            Groups.Add(group);
        }

        UpdateSummaries();
    }

    private void UpdateSummaries()
    {
        foreach (var group in _allGroups)
        {
            int total = _all.Count(i => i.Def.Category == group.Name);
            int applied = _all.Count(i => i.Def.Category == group.Name && i.IsApplied);
            group.Subtitle = $"{group.Description}  •  {total} ayar, {applied} uygulanmış";
        }
        CountText = $"{_all.Count} ayar  •  {_all.Count(i => i.IsApplied)} uygulanmış";
    }

    private static bool Contains(string source, string query) =>
        source.Contains(query, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Tüm kartların durumunu kayıt defterinden yeniden okur.</summary>
    [RelayCommand]
    public void RefreshStates()
    {
        foreach (var item in _all) item.Refresh();
        UpdateSummaries();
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

    [RelayCommand]
    private async Task RestartExplorerAsync()
    {
        if (!Dialogs.Confirm("Dosya Gezgini yeniden başlatılacak; açık klasör pencereleri kapanır. Devam edilsin mi?")) return;
        try
        {
            await Task.Run(ProcessRunner.RestartExplorer);
            Status = "Dosya Gezgini yeniden başlatıldı.";
        }
        catch (Exception ex)
        {
            Status = "HATA: " + ex.Message;
        }
    }
}
