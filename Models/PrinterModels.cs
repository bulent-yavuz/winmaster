namespace WinMasterPro.Models;

/// <summary>Windows'ta kurulu bir yazıcı (yazdırma kuyruğu).</summary>
public sealed class PrinterInfo
{
    public string Name { get; init; } = "";
    public string Driver { get; init; } = "";
    public string Port { get; init; } = "";
    public bool IsDefault { get; init; }
    public bool IsOffline { get; init; }
    public bool HasError { get; init; }
    public bool IsNetwork { get; init; }
    public bool IsVirtual { get; init; }
    public string StatusText { get; init; } = "";
    public int JobCount { get; init; }
    public List<InfoPair> Details { get; init; } = new();

    public string Summary => $"{StatusText}  •  {Driver}  •  {Port}" + (JobCount > 0 ? $"  •  {JobCount} iş bekliyor" : "");
    public string BadgeText => HasError ? "HATA" : IsOffline ? "Çevrimdışı" : IsDefault ? "Varsayılan" : "Hazır";
    public string BadgeKind => HasError ? "bad" : IsOffline ? "warn" : "ok";
}

/// <summary>Yazdırma kuyruğundaki tek belge.</summary>
public sealed class PrintJobInfo
{
    public string Printer { get; init; } = "";
    public int JobId { get; init; }
    public string Document { get; init; } = "";
    public string Owner { get; init; } = "";
    public string StatusText { get; init; } = "";
    public bool IsStuck { get; init; }
    public int TotalPages { get; init; }
    public long SizeBytes { get; init; }
    public DateTime Submitted { get; init; }

    public string Title => Document.Length > 0 ? Document : $"Belge #{JobId}";
    public string Summary => $"{Printer}  •  {StatusText}  •  {Owner}" +
                             (TotalPages > 0 ? $"  •  {TotalPages} sayfa" : "") +
                             (Submitted > DateTime.MinValue ? $"  •  {Submitted:dd.MM HH:mm}" : "");
    public string BadgeText => IsStuck ? "TAKILDI" : "Sırada";
    public string BadgeKind => IsStuck ? "bad" : "off";
}

/// <summary>Bilgisayara takılı, yazıcıyla ilgili ya da sorunlu bir aygıt (Aygıt Yöneticisi kaydı).</summary>
public sealed class UsbDeviceInfo
{
    public string Name { get; init; } = "";
    public string DeviceId { get; init; } = "";
    public string Vendor { get; init; } = "";
    public string ClassName { get; init; } = "";
    public int ErrorCode { get; init; }
    public string ErrorText { get; init; } = "";
    public bool IsPrinterRelated { get; init; }

    public bool HasProblem => ErrorCode != 0;
    public string Summary => (Vendor.Length > 0 ? Vendor + "  •  " : "") + (ClassName.Length > 0 ? ClassName + "  •  " : "") +
                             (HasProblem ? $"SORUN (kod {ErrorCode})" : "çalışıyor");
    public string BadgeText => HasProblem ? "SORUNLU" : "Çalışıyor";
    public string BadgeKind => HasProblem ? "bad" : "ok";
}

/// <summary>Sorun tespitinin tek bulgusu: ne bulundu ve ne yapılmalı.</summary>
public sealed class DiagnosisItem
{
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Steps { get; init; } = "";

    /// <summary>bad / warn / ok / off</summary>
    public string BadgeKind { get; init; } = "ok";
    public string Image { get; init; } = "yazici";

    public string BadgeText => BadgeKind switch { "bad" => "SORUN", "warn" => "UYARI", "ok" => "İYİ", _ => "BİLGİ" };

    // Güvenlik denetimi gibi gruplanan ve "şurayı aç" düğmesi olan bulgular için (isteğe bağlı)
    public string Category { get; init; } = "";
    public string ActionTarget { get; init; } = "";
    public string ActionText { get; init; } = "";
    public bool HasAction => ActionTarget.Length > 0;
}
