using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>Sol menüdeki bir sekme.</summary>
public sealed record NavItem(string Title, string Subtitle, string Image, object ViewModel);

/// <summary>Ana pencere: servisleri oluşturur, 6 sayfayı ve gezinmeyi yönetir.</summary>
public partial class MainViewModel : ObservableObject
{
    public ObservableCollection<NavItem> Items { get; } = new();

    [ObservableProperty]
    private NavItem? _selected;

    public string VersionText { get; } =
        "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0") +
        (AdminHelper.IsAdministrator() ? "  •  Yönetici" : "  •  Yönetici DEĞİL");

    public MainViewModel()
    {
        // Servisler (bileşim kökü). Uygulama küçük olduğundan DI kabı yerine elle kurulur.
        var registry = new RegistryTweakService();
        var restore = new RestorePointService();
        var crashes = new CrashDetectiveService();
        var systemInfo = new SystemInfoService(crashes, restore);
        var startup = new StartupScannerService(registry);
        var repair = new SystemRepairService();
        var debloat = new DebloatCleanerService();

        var tweaks = new TweaksViewModel(registry);

        Items.Add(new NavItem("Genel Bakış & Yedekleme", "Sistem özeti, sağlık, yedekler", Img.Key("bilgisayar"),
            new DashboardViewModel(systemInfo, restore, registry, tweaks)));
        Items.Add(new NavItem("Şeffaf Regedit & İnce Ayarlar", "Kayıt defteri ayarları", Img.Key("kayit_defteri"), tweaks));
        Items.Add(new NavItem("Gizli Kodlar & Araçlar", "Az bilinen Windows araçları", Img.Key("anahtar"),
            new HiddenToolsViewModel()));
        Items.Add(new NavItem("Başlangıç & Fazlalık Analizcisi", "Açılışta çalışanlar", Img.Key("baslangic"),
            new StartupViewModel(startup, registry)));
        Items.Add(new NavItem("Hatalı Programlar & Onarım", "Çökmeler ve onarım araçları", Img.Key("onarim"),
            new RepairViewModel(crashes, repair)));
        Items.Add(new NavItem("Debloat & Derin Temizlik", "Gereksiz uygulamalar, disk temizliği", Img.Key("temizlik"),
            new DebloatViewModel(debloat)));

        var duplicates = new DuplicateFinderService();
        var upnp = new UpnpService();
        var security = new SecurityService();
        Items.Add(new NavItem("Ağ & İnternet Merkezi", "Hız, modem, Wi-Fi, güvenlik, VPN", Img.Key("ag"),
            new NetworkViewModel(new NetworkInfoService(), new SpeedTestService(), upnp, new BluetoothService(),
                security, new LanDiscoveryService(upnp, security))));
        Items.Add(new NavItem("Çift Dosya & Resim Bulucu", "Kopyalar, benzer resimler, büyük dosyalar", Img.Key("kopya"),
            new FilesViewModel(duplicates, new ImageHashService(duplicates))));

        Items.Add(new NavItem("Yazıcı Merkezi", "Sorun tespiti, kuyruk, USB, sıfırlama", Img.Key("yazici"),
            new PrinterViewModel(new PrinterService(registry), repair)));

        Items.Add(new NavItem("Aygıtlar & Sürücüler", "Sürücü bul, kur, aygıt denetimi", Img.Key("surucu"),
            new DeviceViewModel(new DeviceService(), repair)));

        Items.Add(new NavItem("Dosya Araçları", "Gereksizleri sil, düzenle, parçala", Img.Key("duzenle"),
            new FileToolsViewModel(new JunkScannerService(), new FileOrganizerService(), new FileShredderService())));
        Items.Add(new NavItem("Kurulu Programlar", "Ne kurulu, ne işe yarar, hangi sürüm", Img.Key("program"),
            new ProgramsViewModel(new InstalledProgramsService())));

        Items.Add(new NavItem("Görünüm & Kilit Ekranı", "Arka plan, ekran süresi, kilit", Img.Key("duvar_kagidi"),
            new PersonalizationViewModel(new PersonalizationService(registry), registry)));

        var diskService = new DiskService();
        var audit = new SecurityAuditService();
        Items.Add(new NavItem("Disk & Depolama", "Disk sağlığı, doluluk, yer analizi", Img.Key("disk"),
            new DiskViewModel(diskService, repair)));
        Items.Add(new NavItem("Güvenlik Denetimi", "Koruma, güncelleme, hesaplar", Img.Key("kalkan"),
            new SecurityAuditViewModel(audit, repair)));
        Items.Add(new NavItem("Süreçler & Servisler", "Çalışan programlar, servisler", Img.Key("surec"),
            new ProcessViewModel(new ProcessService(registry))));
        Items.Add(new NavItem("Sistem Raporu", "Tam döküm, HTML olarak kaydet", Img.Key("rapor"),
            new ReportViewModel(new ReportService(diskService, new NetworkInfoService(), audit, new DeviceService(), new InstalledProgramsService()))));

        Selected = Items[0];
    }

    partial void OnSelectedChanged(NavItem? value)
    {
        if (value?.ViewModel is IPageViewModel page) _ = ActivateAsync(page);
    }

    private static async Task ActivateAsync(IPageViewModel page)
    {
        try
        {
            await page.OnActivatedAsync();
        }
        catch (Exception ex)
        {
            Dialogs.Error("Sayfa yüklenirken hata oluştu:\n" + ex.Message);
        }
    }
}
