using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

/// <summary>Bilgisayara bağlı bir aygıt ve sürücüsü (Aygıt Yöneticisi kaydı).</summary>
public sealed class DeviceInfo
{
    public string Name { get; init; } = "";
    public string DeviceId { get; init; } = "";
    public string HardwareId { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string Category { get; init; } = "";
    public string Image { get; init; } = "usb";
    public string Manufacturer { get; init; } = "";
    public int ErrorCode { get; init; }
    public string ErrorText { get; init; } = "";
    public bool IsExternal { get; init; }

    // Sürücü
    public string DriverProvider { get; init; } = "";
    public string DriverVersion { get; init; } = "";
    public DateTime DriverDate { get; init; }
    public string InfName { get; init; } = "";
    public bool IsSigned { get; init; } = true;
    public bool HasDriver { get; init; }

    /// <summary>Denetimde bulunan eksik / uyarı (yoksa boş).</summary>
    public string Issue { get; init; } = "";

    /// <summary>bad / warn / ok</summary>
    public string BadgeKind { get; init; } = "ok";

    public bool HasProblem => ErrorCode != 0;
    public bool IsDisabled => ErrorCode == 22;
    public string ToggleText => IsDisabled ? "Aygıtı Etkinleştir" : "Aygıtı Devre Dışı Bırak";
    public string BadgeText => BadgeKind switch { "bad" => "SORUNLU", "warn" => "UYARI", _ => "Çalışıyor" };

    public string Summary =>
        (HasDriver ? $"{DriverProvider}  •  sürüm {DriverVersion}" + (DriverDate > DateTime.MinValue ? $"  •  {DriverDate:dd.MM.yyyy}" : "") : "sürücü bilgisi yok") +
        (IsExternal ? "  •  USB / dış aygıt" : "");
}

/// <summary>Windows Update'in bu bilgisayar için önerdiği bir sürücü.</summary>
public partial class DriverUpdateInfo : ObservableObject
{
    public string Title { get; init; } = "";
    public string Model { get; init; } = "";
    public string Provider { get; init; } = "";
    public string DriverClass { get; init; } = "";
    public string HardwareId { get; init; } = "";
    public DateTime Date { get; init; }
    public long SizeBytes { get; init; }
    public string Description { get; init; } = "";
    public string Image { get; init; } = "surucu";

    /// <summary>Kurulum için saklanan Windows Update nesnesi (COM).</summary>
    public object? Handle { get; init; }

    [ObservableProperty]
    private bool _isSelected = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private string _state = "Kurulmaya hazır";

    public string Summary =>
        $"{State}  •  {Provider}" + (Date > DateTime.MinValue ? $"  •  {Date:dd.MM.yyyy}" : "") +
        (SizeBytes > 0 ? $"  •  {Services.Format.Bytes(SizeBytes)}" : "");
}
