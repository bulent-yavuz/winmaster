using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

/// <summary>Bir ağ bağdaştırıcısı (Ethernet, Wi-Fi, sanal...).</summary>
public sealed class AdapterInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string TypeText { get; init; } = "";
    public bool IsUp { get; init; }
    public bool IsVirtual { get; init; }
    public long SpeedBps { get; init; }
    public string SpeedText { get; init; } = "";
    public string Mac { get; init; } = "";
    public string IPv4 { get; init; } = "";
    public string Mask { get; init; } = "";
    public string Gateway { get; init; } = "";
    public string Dns { get; init; } = "";
    public string Image { get; init; } = "ag";
    public List<InfoPair> Details { get; init; } = new();

    public string Summary => IsUp
        ? $"{TypeText}  •  {SpeedText}" + (IPv4.Length > 0 ? $"  •  {IPv4}" : "")
        : $"{TypeText}  •  bağlı değil";

    public string BadgeText => IsUp ? "Bağlı" : "Bağlı değil";
    public string BadgeKind => IsUp ? "ok" : "off";
}

/// <summary>Yerel ağda bulunan bir cihaz ve onun hakkında öğrenilebilenler.</summary>
public partial class NetDevice : ObservableObject
{
    public string Ip { get; init; } = "";
    public string Mac { get; set; } = "";
    public string HostName { get; set; } = "";
    public string Tag { get; init; } = "";
    public string PingText { get; init; } = "";

    // Keşifle doldurulan alanlar
    public string NetBiosName { get; set; } = "";
    public string Workgroup { get; set; } = "";
    public string Maker { get; set; } = "";
    public string Model { get; set; } = "";
    public string WebTitle { get; set; } = "";
    public string TypeText { get; set; } = "Tanımlanamadı";
    public string Image { get; set; } = "cihazlar";
    public List<int> OpenPorts { get; set; } = new();
    public List<InfoPair> Details { get; set; } = new();

    /// <summary>İstenince uzaktan okunan bilgisayar ayrıntıları (kurulum tarihi, sahibi...).</summary>
    [ObservableProperty]
    private string _remoteDetails = "";

    public string DisplayName =>
        NetBiosName.Length > 0 ? NetBiosName
        : HostName.Length > 0 ? HostName
        : Model.Length > 0 ? Model
        : WebTitle;

    public string Title => DisplayName.Length > 0 ? $"{Ip}  —  {DisplayName}" : Ip;
    public string Subtitle => TypeText + ((Maker + Model).Length > 0 ? $"  •  {(Maker + " " + Model).Trim()}" : "") + (Mac.Length > 0 ? $"  •  {Mac}" : "");

    public bool HasWeb => OpenPorts.Contains(80) || OpenPorts.Contains(443) || OpenPorts.Contains(8080) || OpenPorts.Contains(5000);
    public bool HasShares => OpenPorts.Contains(445);
    public bool IsWindows => OpenPorts.Contains(135) || OpenPorts.Contains(3389);

    public string BadgeText => Tag.Length > 0 ? Tag : TypeText == "Tanımlanamadı" ? "Bilinmiyor" : "Tanındı";
    public string BadgeKind => Tag.Length > 0 || TypeText != "Tanımlanamadı" ? "ok" : "off";
}

/// <summary>Dinleyen bir TCP/UDP portu ve sahibi olan süreç.</summary>
public sealed class PortInfo
{
    public string Protocol { get; init; } = "";
    public string Address { get; init; } = "";
    public int Port { get; init; }
    public int Pid { get; init; }
    public string ProcessName { get; init; } = "";
}

/// <summary>Hazır bir DNS sağlayıcısı.</summary>
public partial class DnsPreset : ObservableObject
{
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Primary { get; init; } = "";
    public string Secondary { get; init; } = "";
    public string Servers => $"{Primary}  /  {Secondary}";

    [ObservableProperty]
    private string _latencyText = "ölçülmedi";
}

/// <summary>Bilgisayarda kayıtlı bir Wi-Fi ağı.</summary>
public partial class WifiProfile : ObservableObject
{
    public string Name { get; init; } = "";

    /// <summary>netsh çıktısından okunan ayrıntılar (istenince doldurulur; parola dahil).</summary>
    [ObservableProperty]
    private string _details = "";
}

/// <summary>Eşleşmiş ya da algılanan bir Bluetooth cihazı.</summary>
public sealed class BluetoothDeviceInfo
{
    public string Name { get; init; } = "";
    public string Address { get; init; } = "";
    public long RawAddress { get; init; }
    public string Kind { get; init; } = "";
    public bool IsConnected { get; init; }
    public bool IsPaired { get; init; }
    public bool IsLowEnergy { get; init; }
    public string LastUsedText { get; init; } = "";

    public string Summary => $"{Kind}  •  {(IsLowEnergy ? "Bluetooth LE" : "Klasik Bluetooth")}" +
                             (LastUsedText.Length > 0 ? $"  •  son kullanım: {LastUsedText}" : "");

    public string BadgeText => IsConnected ? "Bağlı" : IsPaired ? "Eşleşmiş" : "Algılandı";
    public string BadgeKind => IsConnected ? "ok" : "off";

    /// <summary>Eşleşme yalnızca klasik cihazlarda bu uygulamadan kaldırılabilir.</summary>
    public bool CanRemove => !IsLowEnergy && RawAddress != 0;
}

/// <summary>Bir internet hız testi sonucu.</summary>
public sealed class SpeedTestResult
{
    public DateTime Time { get; init; } = DateTime.Now;
    public double PingMs { get; init; }
    public double JitterMs { get; init; }
    public double DownloadMbps { get; init; }
    public double UploadMbps { get; init; }
    public string Server { get; init; } = "";

    public string Text =>
        $"{Time:dd.MM HH:mm}   ↓ {DownloadMbps:0.0} Mbps   ↑ {UploadMbps:0.0} Mbps   ping {PingMs:0} ms   jitter {JitterMs:0.0} ms";
}

/// <summary>Hız testi sürerken arayüze gönderilen ara durum.</summary>
public sealed record SpeedProgress(string Phase, double Fraction, double CurrentMbps);
