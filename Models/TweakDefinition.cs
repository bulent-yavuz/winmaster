using System.Text.Json;

namespace WinMasterPro.Models;

/// <summary>tweaks.json kök nesnesi.</summary>
public sealed class TweakCatalog
{
    public int Version { get; set; }
    public List<CategoryInfo> Categories { get; set; } = new();
    public List<TweakDefinition> Tweaks { get; set; } = new();
}

/// <summary>Bir kategorinin başlık bilgisi: ad, görsel anahtarı (Assets/Images/&lt;image&gt;.png) ve kısa açıklama.</summary>
public sealed class CategoryInfo
{
    public string Name { get; set; } = "";
    public string Image { get; set; } = "";
    public string Description { get; set; } = "";
}

/// <summary>Bir ince ayarın (tweak) veri tanımı. Tüm tanımlar Data/tweaks.json içinden gelir.</summary>
public sealed class TweakDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";

    /// <summary>Ayarın bilgisayarın hangi bölümüyle ilgili olduğunu gösteren görsel anahtarı.</summary>
    public string Image { get; set; } = "";

    /// <summary>Düşük / Orta / Yüksek</summary>
    public string Risk { get; set; } = "Düşük";

    /// <summary>Yok / Explorer / Oturum / Yeniden Başlatma</summary>
    public string Restart { get; set; } = "Yok";

    /// <summary>Ayarın anlamlı olduğu en düşük Windows yapı numarası (0 = hepsi).</summary>
    public int MinBuild { get; set; }

    public List<RegistryActionDef> Actions { get; set; } = new();
}

/// <summary>Tek bir kayıt defteri değeri üzerindeki işlem.</summary>
public sealed class RegistryActionDef
{
    /// <summary>HKCU / HKLM / HKCR / HKU</summary>
    public string Hive { get; set; } = "HKCU";
    public string Path { get; set; } = "";

    /// <summary>Değer adı. Boş metin = (Varsayılan) değer.</summary>
    public string Name { get; set; } = "";

    /// <summary>DWord / QWord / String / ExpandString</summary>
    public string Type { get; set; } = "DWord";

    /// <summary>Ayar AÇIK iken yazılacak değer. null = değer silinir.</summary>
    public JsonElement? EnabledValue { get; set; }

    /// <summary>Windows varsayılanı. null = değer varsayılan kurulumda yoktur (silinir).</summary>
    public JsonElement? DefaultValue { get; set; }

    /// <summary>Varsayılana dönerken tümüyle silinecek anahtar (hive'a göre göreli yol).</summary>
    public string? DeleteKeyOnDefault { get; set; }

    public string? Note { get; set; }
}
