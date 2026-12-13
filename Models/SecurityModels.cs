using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

/// <summary>Modemde tanımlı bir port yönlendirmesi: internetten gelen port → ağdaki cihaz.</summary>
public sealed class PortMapping
{
    public string RemoteHost { get; init; } = "";
    public int ExternalPort { get; init; }
    public string Protocol { get; init; } = "TCP";
    public string InternalClient { get; init; } = "";
    public int InternalPort { get; init; }
    public string Description { get; init; } = "";
    public bool Enabled { get; init; } = true;

    // Güvenlik değerlendirmesi (SecurityService doldurur)
    public string ServiceName { get; set; } = "";
    public string Level { get; set; } = "Düşük";
    public string Explanation { get; set; } = "";
    public string Steps { get; set; } = "";

    public string Title => $"{Protocol} {ExternalPort}  →  {InternalClient}:{InternalPort}";
    public string Subtitle => $"{ServiceName}" + (Description.Length > 0 ? $"  •  açan: {Description}" : "") + (Enabled ? "" : "  •  devre dışı");
    public string BadgeText => "Risk: " + Level;
    public string BadgeKind => Level switch { "Yüksek" => "bad", "Orta" => "warn", _ => "off" };
}

/// <summary>Güvenlik taramasının tek bulgusu: açık bir port ve onunla ne yapılacağı.</summary>
public partial class SecurityFinding : ObservableObject
{
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";

    /// <summary>Yüksek / Orta / Düşük / Yerel</summary>
    public string Level { get; init; } = "Düşük";
    public string Explanation { get; init; } = "";
    public string Steps { get; init; } = "";
    public string Protocol { get; init; } = "TCP";
    public int Port { get; init; }
    public string Image { get; init; } = "port";

    /// <summary>Bu bilgisayarın güvenlik duvarında tek tıkla engellenebilir mi?</summary>
    public bool CanBlock { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BlockText))]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeKind))]
    private bool _isBlocked;

    public string BlockText => IsBlocked ? "Engeli Kaldır" : "Güvenlik Duvarında Engelle";
    public string BadgeText => IsBlocked ? "Engellendi" : Level == "Yerel" ? "Yalnızca yerel" : "Risk: " + Level;
    public string BadgeKind => IsBlocked ? "ok" : Level switch { "Yüksek" => "bad", "Orta" => "warn", "Yerel" => "ok", _ => "off" };
}

/// <summary>Windows'ta kayıtlı bir VPN bağlantısı (rasphone.pbk).</summary>
public partial class VpnProfile : ObservableObject
{
    public string Name { get; init; } = "";
    public string Server { get; init; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BadgeText))]
    [NotifyPropertyChangedFor(nameof(BadgeKind))]
    [NotifyPropertyChangedFor(nameof(ToggleText))]
    private bool _isConnected;

    public string Subtitle => Server.Length > 0 ? "Sunucu: " + Server : "Windows VPN bağlantısı";
    public string BadgeText => IsConnected ? "Bağlı" : "Bağlı değil";
    public string BadgeKind => IsConnected ? "ok" : "off";
    public string ToggleText => IsConnected ? "Bağlantıyı Kes" : "Bağlan";
}

/// <summary>VPN ve güvenlik duvarı cihazı incelemesinin sonucu.</summary>
public sealed class VpnOverview
{
    public List<InfoPair> Summary { get; init; } = new();
    public List<VpnProfile> Profiles { get; init; } = new();
    public string Headline { get; init; } = "";
}
