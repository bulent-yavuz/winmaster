using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using WinMasterPro.Models;

namespace WinMasterPro.Services;

/// <summary>
/// İnternet hız testi: gecikme, jitter, indirme ve yükleme hızı.
/// Ölçüm Cloudflare'in herkese açık hız testi uçlarına (speed.cloudflare.com) karşı yapılır;
/// indirme ve yüklemede 4 paralel bağlantı kullanılır.
/// </summary>
public sealed class SpeedTestService
{
    private const int ParallelStreams = 4;
    private const int ChunkBytes = 25_000_000;

    private readonly string _baseUrl;
    private readonly TimeSpan _downloadTime;
    private readonly TimeSpan _uploadTime;

    public SpeedTestService(string baseUrl = "https://speed.cloudflare.com", double downloadSeconds = 8, double uploadSeconds = 7)
    {
        _baseUrl = baseUrl.TrimEnd('/');
        _downloadTime = TimeSpan.FromSeconds(downloadSeconds);
        _uploadTime = TimeSpan.FromSeconds(uploadSeconds);
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = ParallelStreams * 2,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("WinMasterPro/1.2");
        return client;
    }

    /// <summary>Genel IP, servis sağlayıcı ve test sunucusu bilgisi (alınamazsa boş liste).</summary>
    public async Task<List<InfoPair>> GetConnectionInfoAsync(CancellationToken ct = default)
    {
        var list = new List<InfoPair>();
        try
        {
            using var client = CreateClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(6));
            var json = await client.GetStringAsync(_baseUrl + "/meta", timeout.Token);
            using var doc = JsonDocument.Parse(json);

            string Get(string name) =>
                doc.RootElement.TryGetProperty(name, out var v)
                    ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind == JsonValueKind.Number ? v.GetRawText() : ""
                    : "";

            void Add(string label, string value)
            {
                if (!string.IsNullOrWhiteSpace(value)) list.Add(new InfoPair(label, value));
            }

            Add("Genel (dış) IP adresi", Get("clientIp"));
            Add("İnternet servis sağlayıcı", Get("asOrganization"));
            Add("AS numarası", Get("asn"));
            Add("Konum (IP'ye göre)", string.Join(", ", new[] { Get("city"), Get("region"), Get("country") }.Where(s => s.Length > 0)));
            Add("Test sunucusu (Cloudflare)", Get("colo"));
        }
        catch
        {
            // bilgi alınamadıysa hız testi yine çalışabilir
        }
        return list;
    }

    public async Task<SpeedTestResult> RunAsync(IProgress<SpeedProgress>? progress, CancellationToken ct)
    {
        using var client = CreateClient();

        // ---------------------------------------------------------------- 1) Gecikme
        progress?.Report(new SpeedProgress("Gecikme ölçülüyor...", 0, 0));
        var samples = new List<double>();
        for (int i = 0; i < 9; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            using (var response = await client.GetAsync(_baseUrl + "/__down?bytes=0", HttpCompletionOption.ResponseContentRead, ct))
            {
                response.EnsureSuccessStatusCode();
            }
            sw.Stop();
            if (i > 0) samples.Add(sw.Elapsed.TotalMilliseconds); // ilk istek TLS el sıkışmasını içerir
            progress?.Report(new SpeedProgress("Gecikme ölçülüyor...", (i + 1) / 9.0, 0));
        }

        double ping = Median(samples);
        double jitter = 0;
        for (int i = 1; i < samples.Count; i++) jitter += Math.Abs(samples[i] - samples[i - 1]);
        jitter = samples.Count > 1 ? jitter / (samples.Count - 1) : 0;

        // ---------------------------------------------------------------- 2) İndirme
        double down = await MeasureAsync("İndirme hızı ölçülüyor...", _downloadTime, progress, ct,
            async (counter, token) =>
            {
                var buffer = new byte[128 * 1024];
                while (!token.IsCancellationRequested)
                {
                    using var response = await client.GetAsync($"{_baseUrl}/__down?bytes={ChunkBytes}",
                        HttpCompletionOption.ResponseHeadersRead, token);
                    response.EnsureSuccessStatusCode();
                    await using var stream = await response.Content.ReadAsStreamAsync(token);
                    int read;
                    while ((read = await stream.ReadAsync(buffer, token)) > 0) counter.Add(read);
                }
            });

        // ---------------------------------------------------------------- 3) Yükleme
        double up = await MeasureAsync("Yükleme hızı ölçülüyor...", _uploadTime, progress, ct,
            async (counter, token) =>
            {
                while (!token.IsCancellationRequested)
                {
                    using var content = new CountingContent(ChunkBytes, counter);
                    using var response = await client.PostAsync(_baseUrl + "/__up", content, token);
                    response.EnsureSuccessStatusCode();
                }
            });

        progress?.Report(new SpeedProgress("Tamamlandı", 1, 0));
        return new SpeedTestResult
        {
            PingMs = ping,
            JitterMs = jitter,
            DownloadMbps = down,
            UploadMbps = up,
            Server = new Uri(_baseUrl).Host
        };
    }

    private sealed class ByteCounter
    {
        private long _total;
        public long Total => Interlocked.Read(ref _total);
        public void Add(long bytes) => Interlocked.Add(ref _total, bytes);
    }

    /// <summary>Verilen işi paralel akışlarla belirli süre çalıştırır, aktarılan bayttan Mbps hesaplar.</summary>
    private static async Task<double> MeasureAsync(string phase, TimeSpan duration, IProgress<SpeedProgress>? progress,
        CancellationToken ct, Func<ByteCounter, CancellationToken, Task> worker)
    {
        var counter = new ByteCounter();
        using var phaseCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sw = Stopwatch.StartNew();

        Exception? firstError = null;
        var tasks = Enumerable.Range(0, ParallelStreams).Select(_ => Task.Run(async () =>
        {
            try
            {
                await worker(counter, phaseCts.Token);
            }
            catch (OperationCanceledException)
            {
                // süre doldu ya da kullanıcı iptal etti
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref firstError, ex, null);
            }
        })).ToArray();

        while (sw.Elapsed < duration && !ct.IsCancellationRequested && tasks.Any(t => !t.IsCompleted))
        {
            await Task.Delay(200, CancellationToken.None);
            var seconds = sw.Elapsed.TotalSeconds;
            progress?.Report(new SpeedProgress(phase, Math.Min(1, seconds / duration.TotalSeconds),
                seconds > 0 ? counter.Total * 8 / seconds / 1_000_000 : 0));
        }

        sw.Stop();
        long total = counter.Total;
        phaseCts.Cancel();
        try
        {
            await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        }
        catch
        {
            // kapanmayan bağlantılar istemciyle birlikte kapatılır
        }

        ct.ThrowIfCancellationRequested();
        if (total == 0)
            throw new InvalidOperationException("Hız testi sunucusuyla veri alışverişi yapılamadı" +
                                                (firstError != null ? ": " + firstError.Message : "."));
        return total * 8 / sw.Elapsed.TotalSeconds / 1_000_000;
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2;
    }

    /// <summary>Rastgele veri gönderen ve gönderdiği baytı sayan istek gövdesi.</summary>
    private sealed class CountingContent : HttpContent
    {
        private static readonly byte[] Payload = CreatePayload();
        private readonly long _length;
        private readonly ByteCounter _counter;

        public CountingContent(long length, ByteCounter counter)
        {
            _length = length;
            _counter = counter;
            Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        }

        private static byte[] CreatePayload()
        {
            var data = new byte[64 * 1024];
            Random.Shared.NextBytes(data); // sıkıştırılamayan veri
            return data;
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            long remaining = _length;
            while (remaining > 0)
            {
                int size = (int)Math.Min(Payload.Length, remaining);
                await stream.WriteAsync(Payload.AsMemory(0, size), cancellationToken);
                _counter.Add(size);
                remaining -= size;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = _length;
            return true;
        }
    }
}
