using CommunityToolkit.Mvvm.ComponentModel;

namespace WinMasterPro.Models;

/// <summary>Taramada bulunan tek dosya.</summary>
public partial class FileEntry : ObservableObject
{
    public string Path { get; init; } = "";
    public long Size { get; init; }
    public DateTime Modified { get; init; }

    /// <summary>Benzer resim aramasında hesaplanan algısal parmak izi.</summary>
    public ulong ImageHash { get; set; }

    [ObservableProperty]
    private bool _isSelected;

    public string FileName => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
    public string SizeText => Services.Format.Bytes(Size);
    public string ModifiedText => Modified.ToString("dd.MM.yyyy HH:mm");
    public string Summary => $"{SizeText}  •  {ModifiedText}  •  {Folder}";
}

/// <summary>Birbirinin kopyası (ya da benzeri) olan dosyalar kümesi.</summary>
public sealed class DuplicateSet
{
    public List<FileEntry> Files { get; init; } = new();
    public string Title { get; init; } = "";
    public string Subtitle { get; init; } = "";
    public string Image { get; init; } = "kopya";

    /// <summary>Bir kopya dışındakiler silinirse kazanılacak alan.</summary>
    public long WastedBytes { get; init; }
}

public enum FileTypeFilter
{
    All,
    Images,
    Videos,
    Audio,
    Documents
}

public sealed class DuplicateOptions
{
    public long MinSizeBytes { get; init; } = 1024;
    public FileTypeFilter Filter { get; init; } = FileTypeFilter.All;
    public bool IncludeSubfolders { get; init; } = true;
}
