using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WinMasterPro.Services;

namespace WinMasterPro.ViewModels;

/// <summary>17) Sistem Raporu: bilgisayarın tam dökümü, HTML olarak kaydedilebilir.</summary>
public partial class ReportViewModel : ObservableObject
{
    private readonly ReportService _report;
    private CancellationTokenSource? _cts;

    public ObservableCollection<ReportSection> Sections { get; } = new();

    [ObservableProperty] private string _status = "Rapor henüz oluşturulmadı. \"Raporu Oluştur\" düğmesine basın (1-2 dakika sürebilir).";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _hasReport;

    public ReportViewModel(ReportService report)
    {
        _report = report;
    }

    [RelayCommand]
    private async Task BuildAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        var cts = _cts = new CancellationTokenSource();
        try
        {
            var progress = new Progress<string>(m => Status = m);
            var sections = await _report.CollectAsync(progress, cts.Token);
            Sections.Clear();
            foreach (var section in sections) Sections.Add(section);
            HasReport = sections.Count > 0;
            Status = $"Rapor hazır: {sections.Count} bölüm  •  {DateTime.Now:dd.MM.yyyy HH:mm}  •  kaydetmek için \"HTML Olarak Kaydet\" düğmesine basın";
        }
        catch (OperationCanceledException)
        {
            Status = "Rapor iptal edildi";
        }
        catch (Exception ex)
        {
            Status = "Rapor oluşturulamadı: " + ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void Cancel()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        if (!HasReport) await BuildAsync();
        if (!HasReport) return;
        try
        {
            var file = ReportService.Save(Sections.ToList());
            Status = "Rapor Masaüstü'ne kaydedildi: " + System.IO.Path.GetFileName(file);
            ProcessRunner.ShellStart(file);
        }
        catch (Exception ex)
        {
            Dialogs.Error("Rapor kaydedilemedi: " + ex.Message);
        }
    }
}
