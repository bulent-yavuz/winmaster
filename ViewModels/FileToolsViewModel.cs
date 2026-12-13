using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Models;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>11) Dosya Araçları: gereksiz dosya tarayıcı, dosya düzenleyici, dosya parçalayıcı.</summary>
public partial class FileToolsViewModel : ObservableObject
{
    private readonly JunkScannerService _junk;
    private readonly FileOrganizerService _organizer;
    private readonly FileShredderService _shredder;
    private CancellationTokenSource? _cts;

    public ConsoleLog Console { get; } = new();

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isTerminalOpen;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _runningTitle = "Parçalama ve boş alan silme işlemlerinin canlı çıktısı";

    public FileToolsViewModel(JunkScannerService junk, FileOrganizerService organizer, FileShredderService shredder)
    {
        _junk = junk;
        _organizer = organizer;
        _shredder = shredder;

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var folder in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                     Path.Combine(profile, "Downloads")
                 })
            if (Directory.Exists(folder)) JunkFolders.Add(folder);

        OrganizeFolder = Path.Combine(profile, "Downloads");
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady)) Drives.Add(drive.Name);
        SelectedDrive = Drives.FirstOrDefault() ?? "";
        RefreshUndo();
        Console.Append("Parçalanan her dosya burada satır satır görünür.");
    }

    [RelayCommand]
    private void Cancel()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private void ClearConsole() => Console.Clear();

    [RelayCommand]
    private void OpenLocation(object? item)
    {
        var path = item switch
        {
            JunkItem j => j.Path,
            OrganizeMove m => File.Exists(m.Target) ? m.Target : m.Source,
            ShredItem s => s.Path,
            string s => s,
            _ => null
        };
        if (path != null) ProcessRunner.RevealInExplorer(path);
    }

    // ================================================================== GEREKSİZ DOSYALAR

    public ObservableCollection<string> JunkFolders { get; } = new();
    public ObservableCollection<GroupViewModel<JunkItem>> JunkGroups { get; } = new();

    [ObservableProperty] private string _junkSubtitle = "Geçici artıklar, yarım indirmeler, boş dosya ve klasörler, eski kurulum dosyaları";
    [ObservableProperty] private bool _isJunkBusy;
    [ObservableProperty] private bool _isJunkExpanded;

    [RelayCommand]
    private void AddJunkFolder()
    {
        var folder = Dialogs.PickFolder("Gereksiz dosya aranacak klasörü seçin");
        if (folder == null) return;
        if (JunkScannerService.IsProtectedRoot(folder))
        {
            Dialogs.Info("Windows ve program klasörleri taranmaz; oradaki dosyalar programlara aittir.\n\nWindows'un geçici dosyaları için Debloat & Derin Temizlik sekmesini kullanın.");
            return;
        }
        if (!JunkFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)) JunkFolders.Add(folder);
    }

    [RelayCommand]
    private void RemoveJunkFolder(string? folder)
    {
        if (folder != null) JunkFolders.Remove(folder);
    }

    [RelayCommand]
    private async Task ScanJunkAsync()
    {
        if (IsJunkBusy) return;
        if (JunkFolders.Count == 0)
        {
            Dialogs.Info("Önce taranacak en az bir klasör ekleyin.");
            return;
        }

        IsJunkBusy = true;
        IsJunkExpanded = true;
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<string>(m => JunkSubtitle = m);
            var items = await _junk.ScanAsync(JunkFolders.ToList(), progress, cts.Token).WaitAsync(cts.Token);

            JunkGroups.Clear();
            foreach (var (name, image, description) in JunkScannerService.Categories)
            {
                var matches = items.Where(i => i.Category == name).OrderByDescending(i => i.Size).ToList();
                if (matches.Count == 0) continue;
                var group = new GroupViewModel<JunkItem>(name, image, description);
                group.SetItems(matches);
                group.Subtitle = $"{matches.Count} öğe  •  {Format.Bytes(matches.Sum(i => i.Size))}  •  {description}";
                JunkGroups.Add(group);
            }

            JunkSubtitle = items.Count == 0
                ? "Seçili klasörlerde gereksiz dosya bulunamadı"
                : $"{items.Count} gereksiz öğe  •  {Format.Bytes(items.Sum(i => i.Size))} yer açılabilir  •  hepsi işaretli, istemediklerinizin işaretini kaldırın";
        }
        catch (OperationCanceledException)
        {
            JunkSubtitle = "Tarama iptal edildi";
        }
        catch (Exception ex)
        {
            JunkSubtitle = "Taranamadı: " + ex.Message;
        }
        finally
        {
            IsJunkBusy = false;
        }
    }

    [RelayCommand]
    private void SelectAllJunk() => SetJunkSelection(true);

    [RelayCommand]
    private void ClearJunkSelection() => SetJunkSelection(false);

    private void SetJunkSelection(bool value)
    {
        foreach (var item in JunkGroups.SelectMany(g => g.Items)) item.IsSelected = value;
    }

    [RelayCommand]
    private async Task RecycleJunkAsync()
    {
        var selected = JunkGroups.SelectMany(g => g.Items).Where(i => i.IsSelected).ToList();
        if (selected.Count == 0)
        {
            Dialogs.Info("İşaretli öğe yok.");
            return;
        }
        if (!Dialogs.Confirm($"{selected.Count} öğe ({Format.Bytes(selected.Sum(i => i.Size))}) Geri Dönüşüm Kutusu'na taşınacak.\n\n" +
                             "Yanlışlıkla sildiğiniz bir şey olursa Geri Dönüşüm Kutusu'ndan geri alabilirsiniz. Devam edilsin mi?")) return;

        IsJunkBusy = true;
        try
        {
            var (count, bytes, errors) = await _junk.RecycleAsync(selected, CancellationToken.None);
            foreach (var group in JunkGroups.ToList())
            {
                foreach (var item in group.Items.Where(i => i.IsSelected && !(i.IsFolder ? Directory.Exists(i.Path) : File.Exists(i.Path))).ToList())
                    group.Items.Remove(item);
                if (group.Items.Count == 0) JunkGroups.Remove(group);
                else group.Subtitle = $"{group.Items.Count} öğe  •  {Format.Bytes(group.Items.Sum(i => i.Size))}  •  {group.Description}";
            }
            JunkSubtitle = $"{count} öğe Geri Dönüşüm Kutusu'na taşındı, {Format.Bytes(bytes)} yer açıldı" +
                           (errors.Count > 0 ? $"  •  {errors.Count} öğe taşınamadı" : "");
            if (errors.Count > 0) Dialogs.Info("Taşınamayanlar:\n\n" + string.Join("\n", errors.Take(12)));
        }
        finally
        {
            IsJunkBusy = false;
        }
    }

    // ================================================================== DOSYA DÜZENLEYİCİ

    public ObservableCollection<OrganizeGroup> OrganizeGroups { get; } = new();
    public IReadOnlyList<string> OrganizeModes { get; } = new[]
    {
        "Türüne göre (Belgeler, Resimler, Videolar...)",
        "Tarihine göre (2026 \\ 12 Aralık)",
        "Türüne, sonra yılına göre (Resimler \\ 2026)"
    };

    [ObservableProperty] private string _organizeFolder = "";
    [ObservableProperty] private int _organizeModeIndex;
    [ObservableProperty] private string _organizeSubtitle = "Dağınık bir klasördeki dosyaları türüne ya da tarihine göre alt klasörlere ayırır";
    [ObservableProperty] private bool _isOrganizeBusy;
    [ObservableProperty] private bool _isOrganizeExpanded;
    [ObservableProperty] private bool _hasPlan;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private string _undoText = "";

    private string _plannedRoot = "";

    partial void OnOrganizeFolderChanged(string value) => ClearPlan();
    partial void OnOrganizeModeIndexChanged(int value) => ClearPlan();

    private void ClearPlan()
    {
        OrganizeGroups.Clear();
        HasPlan = false;
    }

    private void RefreshUndo()
    {
        var last = _organizer.LastRecord();
        CanUndo = last != null;
        UndoText = last is { } l
            ? $"Son düzenleme: {l.Record.Date:dd.MM.yyyy HH:mm}  •  {l.Record.Root}  •  {l.Record.Moves.Count} dosya taşındı"
            : "";
    }

    [RelayCommand]
    private void PickOrganizeFolder()
    {
        var folder = Dialogs.PickFolder("Düzenlenecek klasörü seçin");
        if (folder != null) OrganizeFolder = folder;
    }

    [RelayCommand]
    private async Task PreviewOrganizeAsync()
    {
        if (IsOrganizeBusy) return;
        if (!Directory.Exists(OrganizeFolder))
        {
            Dialogs.Info("Önce düzenlenecek klasörü seçin.");
            return;
        }
        if (FileOrganizerService.WhyNotAllowed(OrganizeFolder) is { } reason)
        {
            Dialogs.Info(reason);
            return;
        }

        IsOrganizeBusy = true;
        IsOrganizeExpanded = true;
        try
        {
            var root = OrganizeFolder;
            var mode = (OrganizeMode)OrganizeModeIndex;
            var plan = await Task.Run(() => _organizer.Plan(root, mode));
            OrganizeGroups.Clear();
            foreach (var group in plan) OrganizeGroups.Add(group);
            _plannedRoot = root;
            HasPlan = plan.Count > 0;
            int files = plan.Sum(g => g.Moves.Count);
            OrganizeSubtitle = files == 0
                ? "Bu klasörde taşınacak dosya yok (alt klasörlere ve kısayollara dokunulmaz)"
                : $"ÖNİZLEME: {files} dosya {plan.Count} klasöre ayrılacak  •  henüz hiçbir şey taşınmadı";
        }
        catch (Exception ex)
        {
            OrganizeSubtitle = "Plan çıkarılamadı: " + ex.Message;
        }
        finally
        {
            IsOrganizeBusy = false;
        }
    }

    [RelayCommand]
    private async Task ApplyOrganizeAsync()
    {
        if (IsOrganizeBusy || !HasPlan) return;
        int files = OrganizeGroups.Sum(g => g.Moves.Count);
        if (!Dialogs.Confirm($"{files} dosya \"{_plannedRoot}\" içindeki {OrganizeGroups.Count} alt klasöre taşınacak.\n\n" +
                             "Hiçbir dosya silinmez ve üzerine yazılmaz. \"Son Düzenlemeyi Geri Al\" ile her şey eski yerine döner. Devam edilsin mi?")) return;

        IsOrganizeBusy = true;
        try
        {
            var progress = new Progress<string>(m => OrganizeSubtitle = m);
            var (record, errors) = await _organizer.ApplyAsync(_plannedRoot, OrganizeGroups.ToList(), progress, CancellationToken.None);
            OrganizeSubtitle = $"{record.Moves.Count} dosya düzenlendi" + (errors.Count > 0 ? $"  •  {errors.Count} dosya taşınamadı (açık ya da kilitli)" : "");
            if (errors.Count > 0) Dialogs.Info("Taşınamayanlar:\n\n" + string.Join("\n", errors.Take(12)));
            ClearPlan();
            RefreshUndo();
        }
        catch (Exception ex)
        {
            Dialogs.Error("Düzenleme tamamlanamadı: " + ex.Message);
            RefreshUndo();
        }
        finally
        {
            IsOrganizeBusy = false;
        }
    }

    [RelayCommand]
    private async Task UndoOrganizeAsync()
    {
        if (IsOrganizeBusy || _organizer.LastRecord() is not { } last) return;
        if (!Dialogs.Confirm($"{last.Record.Date:dd.MM.yyyy HH:mm} tarihli düzenleme geri alınacak: {last.Record.Moves.Count} dosya eski yerine dönecek.\n\nDevam edilsin mi?")) return;

        IsOrganizeBusy = true;
        try
        {
            var (restored, errors) = await _organizer.UndoAsync(last.Record, last.File);
            OrganizeSubtitle = $"{restored} dosya eski yerine döndü" + (errors.Count > 0 ? $"  •  {errors.Count} dosya döndürülemedi" : "");
            if (errors.Count > 0) Dialogs.Info("Döndürülemeyenler:\n\n" + string.Join("\n", errors.Take(12)));
            ClearPlan();
            RefreshUndo();
        }
        finally
        {
            IsOrganizeBusy = false;
        }
    }

    // ================================================================== DOSYA PARÇALAYICI

    public ObservableCollection<ShredItem> ShredItems { get; } = new();
    public ObservableCollection<string> Drives { get; } = new();
    public IReadOnlyList<string> PassOptions { get; } = new[]
    {
        "1 geçiş - hızlı (günümüz diskleri için yeterli)",
        "3 geçiş - daha güvenli (eski tip sabit diskler)",
        "7 geçiş - en yavaş (çok hassas veriler)"
    };

    [ObservableProperty] private int _passIndex;
    [ObservableProperty] private string _selectedDrive = "";
    [ObservableProperty] private string _shredSubtitle = "Dosyaları kurtarılamayacak biçimde, üzerine yazarak yok eder";
    [ObservableProperty] private bool _isShredExpanded;

    private void UpdateShredSubtitle() =>
        ShredSubtitle = ShredItems.Count == 0
            ? "Dosyaları kurtarılamayacak biçimde, üzerine yazarak yok eder"
            : $"Listede {ShredItems.Count} öğe  •  {ShredItems.Sum(i => i.FileCount)} dosya  •  {Format.Bytes(ShredItems.Sum(i => i.Size))}";

    private void AddShredPath(string path)
    {
        if (ShredItems.Any(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase))) return;
        if (FileShredderService.WhyNotAllowed(path) is { } reason)
        {
            Dialogs.Info($"{path}\n\n{reason}");
            return;
        }
        try
        {
            ShredItems.Add(FileShredderService.Describe(path));
        }
        catch (Exception ex)
        {
            Dialogs.Error($"{path}\n\nEklenemedi: {ex.Message}");
        }
        UpdateShredSubtitle();
        IsShredExpanded = true;
    }

    [RelayCommand]
    private void AddShredFiles()
    {
        foreach (var file in Dialogs.PickFiles("Kalıcı olarak yok edilecek dosyaları seçin")) AddShredPath(file);
    }

    [RelayCommand]
    private void AddShredFolder()
    {
        var folder = Dialogs.PickFolder("Kalıcı olarak yok edilecek klasörü seçin");
        if (folder != null) AddShredPath(folder);
    }

    [RelayCommand]
    private void RemoveShredItem(ShredItem? item)
    {
        if (item != null) ShredItems.Remove(item);
        UpdateShredSubtitle();
    }

    [RelayCommand]
    private void ClearShredList()
    {
        ShredItems.Clear();
        UpdateShredSubtitle();
    }

    [RelayCommand]
    private async Task ShredAsync()
    {
        if (IsRunning) return;
        var items = ShredItems.Where(i => i.State is "Bekliyor" or "İptal edildi" or "Kısmen yapıldı").ToList();
        if (items.Count == 0)
        {
            Dialogs.Info("Listede parçalanacak öğe yok. Önce dosya ya da klasör ekleyin.");
            return;
        }

        int files = items.Sum(i => i.FileCount);
        int passes = PassIndex switch { 1 => 3, 2 => 7, _ => 1 };
        var names = string.Join("\n", items.Take(8).Select(i => "  • " + i.Path)) + (items.Count > 8 ? $"\n  ... ve {items.Count - 8} öğe daha" : "");
        if (!Dialogs.ConfirmWarning($"{files} dosya ({Format.Bytes(items.Sum(i => i.Size))}) KALICI OLARAK YOK EDİLECEK:\n\n{names}\n\n" +
                                    "Bu dosyalar Geri Dönüşüm Kutusu'na gitmez ve hiçbir programla geri getirilemez. Devam edilsin mi?", "Dosya Parçalayıcı")) return;
        if (!Dialogs.ConfirmWarning("Son onay: Bu işlem GERİ ALINAMAZ.\n\nDosyaları gerçekten yok etmek istiyor musunuz?", "Dosya Parçalayıcı")) return;

        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = "Dosyalar parçalanıyor...";
        var cts = _cts = new CancellationTokenSource();
        try
        {
            Console.Append($"--- Parçalama başladı: {files} dosya, {passes} geçiş ---");
            var progress = new Progress<string>(m => ShredSubtitle = m);
            var (count, bytes, errors) = await _shredder.ShredAsync(items, passes, Console.Append, progress, cts.Token);
            Console.Append($"--- Bitti: {count} dosya yok edildi ({Format.Bytes(bytes)}), {errors.Count} hata ---");
            ShredSubtitle = $"{count} dosya kalıcı olarak yok edildi ({Format.Bytes(bytes)})" +
                            (errors.Count > 0 ? $"  •  {errors.Count} dosya yapılamadı (açık ya da kilitli olabilir)" : "");
            RunningTitle = errors.Count > 0 ? "Bazı dosyalar parçalanamadı; ayrıntı terminalde" : "Parçalama tamamlandı";
            foreach (var done in ShredItems.Where(i => i.State == "Yok edildi").ToList()) ShredItems.Remove(done);
        }
        catch (Exception ex)
        {
            Console.Append("HATA: " + ex.Message);
            RunningTitle = "Parçalama tamamlanamadı";
        }
        finally
        {
            IsRunning = false;
        }
    }

    [RelayCommand]
    private async Task WipeFreeSpaceAsync()
    {
        if (IsRunning || SelectedDrive.Length == 0) return;
        if (!Dialogs.Confirm($"{SelectedDrive} sürücüsünün BOŞ alanının üzerine yazılacak.\n\n" +
                             "Mevcut dosyalarınıza dokunulmaz; yalnızca daha önce normal yolla silinmiş dosyaların kurtarılması engellenir.\n" +
                             "Büyük disklerde saatler sürebilir ve işlem sırasında disk dolu görünür. İstediğiniz an iptal edebilirsiniz.\n\nBaşlatılsın mı?")) return;

        IsRunning = true;
        IsTerminalOpen = true;
        RunningTitle = $"{SelectedDrive} boş alanı siliniyor (uzun sürer)...";
        var cts = _cts = new CancellationTokenSource();
        try
        {
            Console.Append($"--- cipher /w:{SelectedDrive} ---");
            int code = await FileShredderService.WipeFreeSpaceAsync(SelectedDrive, Console.Append, cts.Token);
            RunningTitle = code == 0 ? "Boş alan silindi" : $"Boş alan silme bitti (çıkış kodu {code})";
        }
        catch (OperationCanceledException)
        {
            Console.Append("İptal edildi. Windows yarım kalan geçici klasörü (EFSTMPWP) kendisi temizler; kalırsa elle silebilirsiniz.");
            RunningTitle = "Boş alan silme iptal edildi";
        }
        catch (Exception ex)
        {
            Console.Append("HATA: " + ex.Message);
            RunningTitle = "Boş alan silinemedi";
        }
        finally
        {
            IsRunning = false;
        }
    }
}
