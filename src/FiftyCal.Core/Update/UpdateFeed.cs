using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace FiftyCal.Core.Update;

/// <summary>
/// Источник обновлений: https-папка (релиз GitHub) или локальная папка. Скачивает update.json, проверяет подпись,
/// скачивает установщик и сверяет размер и SHA-256 с подписанным манифестом.
/// </summary>
public sealed class UpdateFeed(string feedUrl, string publicKey, HttpClient? http = null)
{
    public const string ManifestName = "update.json";
    private const int MaxManifestBytes = 64 * 1024;

    private readonly HttpClient _http = http ?? CreateHttpClient();
    private readonly string _feed = feedUrl.EndsWith('/') || feedUrl.EndsWith('\\') ? feedUrl : feedUrl + "/";

    private bool IsLocal => !_feed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                            && !_feed.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

    public static HttpClient CreateHttpClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 10 })
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("FiftyCal-Updater", "1"));
        return http;
    }

    /// <summary>Последний релиз из источника. null, если в источнике пока нет update.json (релизов ещё не было).</summary>
    public async Task<UpdateManifest?> GetLatestAsync(CancellationToken ct)
    {
        byte[] envelope;
        if (IsLocal)
        {
            var path = Path.Combine(_feed, ManifestName);
            if (!File.Exists(path)) return null;
            envelope = await File.ReadAllBytesAsync(path, ct);
        }
        else
        {
            using var resp = await _http.GetAsync(_feed + ManifestName, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength > MaxManifestBytes)
                throw new UpdateVerificationException("update.json слишком большой");
            envelope = await resp.Content.ReadAsByteArrayAsync(ct);
        }
        if (envelope.Length > MaxManifestBytes) throw new UpdateVerificationException("update.json слишком большой");
        return UpdateSignature.Verify(envelope, publicKey);
    }

    /// <summary>
    /// Скачивает установщик в <paramref name="directory"/>. Возвращает путь к проверенному файлу.
    /// Если файл уже скачан и сходится с манифестом, второй раз не качает.
    /// </summary>
    public async Task<string> DownloadAsync(UpdateManifest m, string directory, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, m.File);
        if (File.Exists(target) && VerifyFile(target, m)) return target;

        var partial = target + ".partial";
        File.Delete(partial);
        try
        {
            await using (var dst = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                Stream src;
                HttpResponseMessage? resp = null;
                if (IsLocal)
                {
                    src = File.OpenRead(Path.Combine(_feed, m.File));
                }
                else
                {
                    var url = m.Url ?? _feed + Uri.EscapeDataString(m.File);
                    resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                    resp.EnsureSuccessStatusCode();
                    if (resp.Content.Headers.ContentLength is { } len && len != m.Size)
                        throw new UpdateVerificationException($"Размер установщика {len} байт, а в манифесте {m.Size}");
                    src = await resp.Content.ReadAsStreamAsync(ct);
                }

                using (resp)
                await using (src)
                {
                    using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    var buffer = new byte[1 << 16];
                    long total = 0;
                    int n;
                    while ((n = await src.ReadAsync(buffer, ct)) > 0)
                    {
                        total += n;
                        if (total > m.Size) throw new UpdateVerificationException("Установщик больше, чем указано в манифесте");
                        sha.AppendData(buffer, 0, n);
                        await dst.WriteAsync(buffer.AsMemory(0, n), ct);
                        progress?.Report((double)total / m.Size);
                    }
                    if (total != m.Size) throw new UpdateVerificationException($"Скачано {total} байт из {m.Size}");
                    var hash = Convert.ToHexString(sha.GetHashAndReset());
                    if (!hash.Equals(m.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new UpdateVerificationException("SHA-256 установщика не совпадает с подписанным манифестом");
                }
            }
            File.Move(partial, target, overwrite: true);
            return target;
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
    }

    public static bool VerifyFile(string path, UpdateManifest m)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return fs.Length == m.Size && UpdateSignature.Sha256Hex(fs).Equals(m.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
