namespace WinMasterPro.Models;

/// <summary>hidden_tools.json kök nesnesi.</summary>
public sealed class HiddenToolCatalog
{
    public int Version { get; set; }
    public List<CategoryInfo> Categories { get; set; } = new();
    public List<HiddenTool> Tools { get; set; } = new();
}

/// <summary>Windows'un gizli/az bilinen bir aracı veya kabuk komutu.</summary>
public sealed class HiddenTool
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";

    /// <summary>Görsel anahtarı (Assets/Images/&lt;image&gt;.png).</summary>
    public string Image { get; set; } = "";

    /// <summary>Kullanıcıya gösterilen, Çalıştır (Win+R) kutusuna yazılabilecek komut.</summary>
    public string Display { get; set; } = "";

    /// <summary>Gerçekte başlatılan dosya.</summary>
    public string Command { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string Description { get; set; } = "";
}
