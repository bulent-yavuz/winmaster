namespace WinMasterPro.Models;

/// <summary>Olay Günlüğü'nden okunan bir çökme (1000) ya da donma (1002) kaydı.</summary>
public sealed class CrashRecord
{
    public DateTime Time { get; set; }
    public int EventId { get; set; }
    public string AppName { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public string AppPath { get; set; } = "";
    public string ModuleName { get; set; } = "";
    public string ModulePath { get; set; } = "";
    public string ExceptionCode { get; set; } = "";

    /// <summary>Kısa Türkçe teşhis.</summary>
    public string Diagnosis { get; set; } = "";

    /// <summary>Türkçe çözüm önerisi.</summary>
    public string Suggestion { get; set; } = "";

    /// <summary>Olayın ham metni.</summary>
    public string RawMessage { get; set; } = "";

    public bool IsHang => EventId == 1002;
    public string KindText => IsHang ? "Dondu" : "Çöktü";
    public string TimeText => Time.ToString("dd.MM.yyyy HH:mm");

    /// <summary>Kart başlığının altında gösterilen tek satırlık özet.</summary>
    public string Summary => IsHang
        ? $"{TimeText}  •  Dondu"
        : $"{TimeText}  •  Çöktü  •  {(ModuleName.Length > 0 ? ModuleName : "modül bilinmiyor")}";
}

/// <summary>Aynı programın tekrarlayan çökmelerinin özeti.</summary>
public sealed class CrashSummary
{
    public string AppName { get; set; } = "";
    public int Count { get; set; }
    public DateTime Last { get; set; }
    public string Text => $"{AppName}  •  {Count} kez  •  son: {Last:dd.MM.yyyy HH:mm}";
}
