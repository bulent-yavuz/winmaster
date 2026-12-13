using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

/// <summary>Onarım Merkezi'ndeki tek bir komut adımı.</summary>
public sealed record RepairStep(string File, string Arguments, bool UnicodeOutput = false, bool IgnoreExitCode = false);

/// <summary>Onarım Merkezi'ndeki bir onarım düğmesi.</summary>
public sealed class RepairAction
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Category { get; init; } = "";

    /// <summary>Görsel anahtarı (Assets/Images/&lt;image&gt;.png).</summary>
    public string Image { get; init; } = "";
    public string Description { get; init; } = "";
    public string Duration { get; init; } = "";
    public bool NeedsRestart { get; init; }
    public IReadOnlyList<RepairStep> Steps { get; init; } = Array.Empty<RepairStep>();
}

/// <summary>Kurulu bir Store (Appx/MSIX) paketi.</summary>
public partial class AppxPackageInfo : ObservableObject
{
    public string Name { get; set; } = "";
    public string PackageFullName { get; set; } = "";
    public string Publisher { get; set; } = "";
    public string Version { get; set; } = "";

    /// <summary>Bilinen paketler için Türkçe ad.</summary>
    public string FriendlyName { get; set; } = "";

    /// <summary>Kaldırılabilir / İsteğe bağlı / Dokunmayın</summary>
    public string Recommendation { get; set; } = "";
    public string Note { get; set; } = "";
    /// <summary>Görsel anahtarı.</summary>
    public string Image { get; set; } = "uygulama";
    public bool IsKnownBloat { get; set; }
    public bool IsProtected { get; set; }

    [ObservableProperty]
    private bool _isSelected;
}

/// <summary>Derin temizlikte taranan bir hedef.</summary>
public partial class CleanupTarget : ObservableObject
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Category { get; init; } = "";
    public string Image { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Paths { get; init; } = Array.Empty<string>();

    /// <summary>Yalnızca bu desene uyan dosyalar silinir (boş = hepsi).</summary>
    public string Pattern { get; init; } = "*";

    /// <summary>Klasör yerine özel işlem: "recyclebin" ya da "dism".</summary>
    public string Special { get; init; } = "";

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    private long _sizeBytes = -1;

    [ObservableProperty]
    private int _fileCount;

    public string SizeText => SizeBytes < 0 ? "—" : Services.Format.Bytes(SizeBytes);
}

public enum HealthLevel
{
    Ok,
    Warning,
    Critical,
    Info
}

/// <summary>Hızlı sağlık taramasının tek bir bulgusu.</summary>
public sealed class HealthItem
{
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public HealthLevel Level { get; init; }
    public string LevelText => Level switch
    {
        HealthLevel.Ok => "İYİ",
        HealthLevel.Warning => "UYARI",
        HealthLevel.Critical => "KRİTİK",
        _ => "BİLGİ"
    };
}

/// <summary>Genel Bakış ekranındaki ad/değer çifti.</summary>
public sealed record InfoPair(string Label, string Value);

/// <summary>Sistem geri yükleme noktası.</summary>
public sealed class RestorePointInfo
{
    public uint SequenceNumber { get; init; }
    public string Description { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public string CreatedText => CreatedAt == DateTime.MinValue ? "-" : CreatedAt.ToString("dd.MM.yyyy HH:mm");
}
