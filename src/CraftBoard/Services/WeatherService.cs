using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace cn.johnny.CraftBoard.Services;

public record GeoCity(string Name, string Region, string Country, double Latitude, double Longitude)
{
    public override string ToString()
    {
        var parts = new List<string>(3);
        foreach (var part in new[] { Name, Region, Country })
        {
            if (string.IsNullOrWhiteSpace(part)) continue;
            var text = part.Trim();
            if (!parts.Exists(existing => string.Equals(existing, text, StringComparison.OrdinalIgnoreCase)))
                parts.Add(text);
        }
        return string.Join(" · ", parts);
    }
}

public record WeatherSnapshot(string Weather, string Temperature, DateTime UpdatedAt, string? Error = null);

/// <summary>Optional Open-Meteo access. The application calls this only while weather is enabled.</summary>
public sealed class WeatherService : IDisposable
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(12);
    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly object _cacheLock = new();
    private readonly Dictionary<(double Latitude, double Longitude), CacheEntry> _cache = new();
    private readonly Dictionary<(double Latitude, double Longitude), long> _latestRequests = new();
    private long _nextRequest;
    private bool _disposed;

    public WeatherService(HttpClient? httpClient = null)
    {
        _httpClient = httpClient ?? new HttpClient();
        _ownsHttpClient = httpClient is null;
    }

    /// <summary>Returns localized candidates; unavailable geocoding returns an empty list.</summary>
    public async Task<IReadOnlyList<GeoCity>> SearchCitiesAsync(string query, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query)) return Array.Empty<GeoCity>();

        var uri = "https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(query.Trim())
            + "&count=8&language=zh&format=json";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var document = await GetJsonAsync(uri, timeout.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("results", out var results)
                || results.ValueKind != JsonValueKind.Array)
                return Array.Empty<GeoCity>();

            var cities = new List<GeoCity>();
            foreach (var result in results.EnumerateArray())
            {
                if (result.ValueKind != JsonValueKind.Object) continue;
                var name = GetString(result, "name");
                if (name.Length == 0 || !TryGetDouble(result, "latitude", out var latitude)
                    || !TryGetDouble(result, "longitude", out var longitude) || !ValidCoordinates(latitude, longitude))
                    continue;
                cities.Add(new GeoCity(name, GetString(result, "admin1"), GetString(result, "country"), latitude, longitude));
                if (cities.Count == 8) break;
            }
            return cities;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Array.Empty<GeoCity>();
        }
        catch (Exception exception) when (IsRequestFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Array.Empty<GeoCity>();
        }
    }

    /// <summary>
    /// Caches each exact coordinate pair for 15 minutes. A failed refresh keeps only that location's
    /// last successful values and timestamp; caller cancellation always propagates.
    /// </summary>
    public async Task<WeatherSnapshot> GetWeatherAsync(double latitude, double longitude, bool force = false,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ValidCoordinates(latitude, longitude))
            return Unavailable("城市坐标无效");

        var coordinates = (latitude, longitude);
        long request;
        lock (_cacheLock)
        {
            if (!force && _cache.TryGetValue(coordinates, out var cached)
                && DateTimeOffset.UtcNow - cached.FetchedAt < CacheLifetime)
                return cached.Snapshot;
            request = ++_nextRequest;
            _latestRequests[coordinates] = request;
        }

        var uri = "https://api.open-meteo.com/v1/forecast?latitude=" + latitude.ToString("R", CultureInfo.InvariantCulture)
            + "&longitude=" + longitude.ToString("R", CultureInfo.InvariantCulture)
            + "&current=temperature_2m,weather_code&timezone=auto";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);
        try
        {
            using var document = await GetJsonAsync(uri, timeout.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("current", out var current)
                || current.ValueKind != JsonValueKind.Object
                || !TryGetDouble(current, "temperature_2m", out var temperature)
                || !double.IsFinite(temperature)
                || !current.TryGetProperty("weather_code", out var codeElement)
                || codeElement.ValueKind != JsonValueKind.Number
                || !codeElement.TryGetInt32(out var code))
                throw new JsonException("Missing or invalid current weather fields.");

            var rounded = Math.Round(temperature, 0, MidpointRounding.AwayFromZero);
            var snapshot = new WeatherSnapshot(DescribeWeather(code), rounded.ToString("0", CultureInfo.InvariantCulture) + "°C", DateTime.Now);
            lock (_cacheLock)
            {
                // A slower request must not replace a newer refresh for the same location.
                if (_latestRequests[coordinates] == request)
                    _cache[coordinates] = new CacheEntry(snapshot, DateTimeOffset.UtcNow);
            }
            return snapshot;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return RetainOrUnavailable(coordinates, request, "天气请求超时，请稍后重试");
        }
        catch (Exception exception) when (IsRequestFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RetainOrUnavailable(coordinates, request,
                exception is JsonException ? "天气数据无效，请稍后重试" : "无法连接天气服务，请检查网络");
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string uri, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    private WeatherSnapshot RetainOrUnavailable((double Latitude, double Longitude) coordinates, long request, string error)
    {
        lock (_cacheLock)
        {
            if (!_cache.TryGetValue(coordinates, out var cached)) return Unavailable(error);
            var retained = cached.Snapshot with { Error = error };
            if (_latestRequests[coordinates] == request) _cache[coordinates] = cached with { Snapshot = retained };
            return retained;
        }
    }

    private static WeatherSnapshot Unavailable(string error) => new("天气不可用", "--°C", DateTime.MinValue, error);

    private static bool IsRequestFailure(Exception exception) => exception is HttpRequestException or IOException or JsonException;

    private static bool ValidCoordinates(double latitude, double longitude) =>
        double.IsFinite(latitude) && double.IsFinite(longitude) && latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;

    private static string GetString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";

    private static bool TryGetDouble(JsonElement element, string property, out double value)
    {
        value = 0;
        return element.TryGetProperty(property, out var field) && field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out value);
    }

    // Open-Meteo's WMO interpretation table, including code 97 (heavy thunderstorm).
    // https://open-meteo.com/en/docs#weather_variable_documentation
    private static string DescribeWeather(int code) => code switch
    {
        0 => "晴",
        1 => "大部晴朗",
        2 => "多云",
        3 => "阴",
        45 => "雾",
        48 => "雾凇",
        51 => "小毛毛雨",
        53 => "中毛毛雨",
        55 => "强毛毛雨",
        56 => "小冻毛毛雨",
        57 => "强冻毛毛雨",
        61 => "小雨",
        63 => "中雨",
        65 => "大雨",
        66 => "小冻雨",
        67 => "大冻雨",
        71 => "小雪",
        73 => "中雪",
        75 => "大雪",
        77 => "米雪",
        80 => "小阵雨",
        81 => "中阵雨",
        82 => "强阵雨",
        85 => "小阵雪",
        86 => "大阵雪",
        95 => "雷暴",
        96 => "雷暴伴小冰雹",
        97 => "强雷暴",
        99 => "雷暴伴大冰雹",
        _ => "未知天气"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_ownsHttpClient) _httpClient.Dispose();
    }

    private sealed record CacheEntry(WeatherSnapshot Snapshot, DateTimeOffset FetchedAt);
}
