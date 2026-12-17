using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace LocalExile.Mods.GmBridgePanel;

/// <summary>
/// Loopback JSON client for the gm-bridge 1.x server half (Mods/Binaries/gm-bridge, 127.0.0.1:6125 by default).
/// Every call resolves to a JSON object; transport failures come back as { ok:false, transport:true, error }.
/// </summary>
sealed class BridgeClient : IDisposable
{
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(12) };

    public string BaseUrl { get; private set; }

    public BridgeClient(string baseUrl) => BaseUrl = Normalize(baseUrl);

    public void SetBaseUrl(string baseUrl) => BaseUrl = Normalize(baseUrl);

    static string Normalize(string url)
    {
        string s = (url ?? "").Trim().TrimEnd('/');
        return s.Length > 0 ? s : "http://127.0.0.1:6125";
    }

    public async Task<JsonElement> GetAsync(string path)
    {
        try
        {
            using HttpResponseMessage resp = await _http.GetAsync(BaseUrl + path).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return ParseOrError(text, (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            return TransportError(ex);
        }
    }

    public async Task<JsonElement> PostAsync(string path, object? body)
    {
        try
        {
            string json = JsonSerializer.Serialize(body ?? new { });
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using HttpResponseMessage resp = await _http.PostAsync(BaseUrl + path, content).ConfigureAwait(false);
            string text = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            return ParseOrError(text, (int)resp.StatusCode);
        }
        catch (Exception ex)
        {
            return TransportError(ex);
        }
    }

    public async Task<byte[]?> GetBytesAsync(string path)
    {
        try
        {
            return await _http.GetByteArrayAsync(BaseUrl + path).ConfigureAwait(false);
        }
        catch
        {
            return null;
        }
    }

    static JsonElement ParseOrError(string text, int status)
    {
        if (text.Length > 0)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(text);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // fall through to the HTTP error
            }
        }
        return JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["error"] = "HTTP " + status,
        });
    }

    static JsonElement TransportError(Exception ex)
    {
        string message = ex is TaskCanceledException || ex is TimeoutException
            ? "请求超时（gm-bridge 服务端是否在运行？）"
            : ex.GetBaseException().Message;
        return JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["ok"] = false,
            ["error"] = message,
            ["transport"] = true,
        });
    }

    public void Dispose() => _http.Dispose();
}
