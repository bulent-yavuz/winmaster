using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

public enum StartupSource
{
    RegistryRun,
    StartupFolder,
    ScheduledTask,
    Service
}

public enum SignatureState
{
    Unknown,
    Signed,
    WindowsCatalog,
    Unsigned
}

/// <summary>Windows açılışında çalışan tek bir kayıt.</summary>
public partial class StartupEntry : ObservableObject
{
    public string Name { get; set; } = "";
    public StartupSource Source { get; set; }

    /// <summary>Kaynağın okunur adı (ör. "Kayıt Defteri (HKCU Run)").</summary>
    public string SourceText { get; set; } = "";

    /// <summary>Kaydın bulunduğu yer: anahtar yolu, klasör ya da görev yolu.</summary>
    public string Location { get; set; } = "";

    /// <summary>Ham komut satırı.</summary>
    public string Command { get; set; } = "";

    /// <summary>Komuttan çözümlenen çalıştırılabilir dosya yolu.</summary>
    public string FilePath { get; set; } = "";

    public string Publisher { get; set; } = "";
    public SignatureState Signature { get; set; }
    public string Impact { get; set; } = "";
    public bool IsMicrosoft { get; set; }

    /// <summary>Hedef dosya diskte yok: yetim / bozuk kayıt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeKind))]
    private bool _isBroken;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeKind))]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    private bool _isEnabled = true;

    /// <summary>Kaynağa göre atanan görsel adresi.</summary>
    public string Image { get; set; } = "";

    /// <summary>Başlıkta gösterilen kısa durum rozeti.</summary>
    public string BadgeText => IsBroken ? "BOZUK" : !IsEnabled ? "Devre dışı" : IsUnsigned ? "İMZASIZ" : "Etkin";

    /// <summary>bad / off / warn / ok</summary>
    public string BadgeKind => IsBroken ? "bad" : !IsEnabled ? "off" : IsUnsigned ? "warn" : "ok";

    public string ToggleText => IsEnabled ? "Devre Dışı Bırak" : "Etkinleştir";

    // --- Kaynağa özgü teknik alanlar (devre dışı bırakma / silme için) ---
    public string Hive { get; set; } = "";
    public string RegPath { get; set; } = "";
    public string ValueName { get; set; } = "";

    /// <summary>StartupApproved alt anahtarı: Run / Run32 / StartupFolder. Boş = onay kaydı yok (RunOnce).</summary>
    public string ApprovedSubKey { get; set; } = "";

    /// <summary>Başlangıç klasöründeki dosyanın ya da görev XML dosyasının tam yolu.</summary>
    public string ItemFile { get; set; } = "";

    /// <summary>Görev adı (\Klasör\Görev) ya da servis adı.</summary>
    public string TechnicalName { get; set; } = "";

    public bool IsUnsigned => Signature == SignatureState.Unsigned && !IsBroken;

    public string SignatureText => Signature switch
    {
        SignatureState.Signed => "İmzalı",
        SignatureState.WindowsCatalog => "Windows bileşeni",
        SignatureState.Unsigned => "İMZASIZ",
        _ => "-"
    };

    public string StatusText => IsBroken ? "BOZUK / YETİM" : IsEnabled ? "Etkin" : "Devre dışı";
}
