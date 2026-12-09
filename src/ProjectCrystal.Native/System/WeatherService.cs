using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;
using Windows.Devices.Geolocation;

namespace ProjectCrystal.Native.System;

public sealed class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private readonly HttpClient _http;
    private readonly Func<Task<(double Latitude, double Longitude)?>> _locate;
    private readonly TimeProvider _clock;
    private readonly string? _cachePath;
    private readonly SemaphoreSlim _refresh = new(1);
    private bool _autoLocationEnabled;
    private Forecast? _cached;
    private DateTimeOffset _retryAfter;
    private string? _cityQuery;
    private (double Latitude, double Longitude)? _city;

    private sealed record Forecast(string Key, string Json, DateTimeOffset Expires, DateTimeOffset? Modified, DateTimeOffset Received);
    public WeatherService() : this(Http, GetWindowsLocationAsync, TimeProvider.System,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProjectCrystal", "weather.json")) { }

    internal WeatherService(HttpClient http, Func<Task<(double Latitude, double Longitude)?>> locate, TimeProvider? clock = null, string? cachePath = null)
    {
        _http = http;
        _locate = locate;
        _clock = clock ?? TimeProvider.System;
        _cachePath = cachePath;
        try
        {
            if (cachePath != null && new FileInfo(cachePath) is { Exists: true, Length: < 512000 })
                _cached = JsonSerializer.Deserialize<Forecast>(File.ReadAllText(cachePath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    private static async Task<(double Latitude, double Longitude)?> GetWindowsLocationAsync()
    {
        if (await Geolocator.RequestAccessAsync() != GeolocationAccessStatus.Allowed) return null;
        var position = await new Geolocator().GetGeopositionAsync(TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(8));
        return (position.Coordinate.Point.Position.Latitude, position.Coordinate.Point.Position.Longitude);
    }

    // Population order resolves duplicate names. "City, CC" restricts the lookup to a country.
    private static (double, double)? FindCity(string query)
    {
        string[] parts = query.Split(',', 2, StringSplitOptions.TrimEntries);
        if (string.IsNullOrWhiteSpace(parts[0])) return null;
        using var stream = typeof(WeatherService).Assembly.GetManifestResourceStream("ProjectCrystal.WeatherCities")
            ?? throw new InvalidDataException("City index is missing.");
        using var gzip = new GZipStream(stream, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (reader.ReadLine() is { } line)
        {
            var row = line.Split('\t');
            if (parts.Length == 2 && !row[2].Equals(parts[1], StringComparison.OrdinalIgnoreCase)) continue;
            if (row[0].Equals(parts[0], StringComparison.OrdinalIgnoreCase) || row[1].Equals(parts[0], StringComparison.OrdinalIgnoreCase))
                return (double.Parse(row[3], CultureInfo.InvariantCulture), double.Parse(row[4], CultureInfo.InvariantCulture));
        }
        return null;
    }

    public async Task<WeatherInfo> GetWeatherAsync(string locationSetting, bool forceRefresh = false)
    {
        await _refresh.WaitAsync();
        string place = string.IsNullOrWhiteSpace(locationSetting) ? "Auto" : locationSetting.Trim();
        string key = "";
        var now = _clock.GetUtcNow();
        try
        {
            (double Latitude, double Longitude)? position;
            if (place.Equals("Auto", StringComparison.OrdinalIgnoreCase))
            {
                place = "Local weather";
                if (!forceRefresh && !_autoLocationEnabled)
                    return Unavailable(place, "Refresh to share approximate location with MET Norway.", now);
                position = await _locate();
                _autoLocationEnabled = position.HasValue;
                if (position == null) return Unavailable(place, "Allow Windows location to see a forecast.", now);
            }
            else
            {
                if (!string.Equals(place, _cityQuery, StringComparison.OrdinalIgnoreCase))
                {
                    _city = await Task.Run(() => FindCity(place));
                    _cityQuery = place;
                }
                position = _city;
                if (position == null) return Unavailable(place, "City not found. Try a nearby city.", now);
            }
            string coords = FormattableString.Invariant($"lat={position.Value.Latitude:F1}&lon={position.Value.Longitude:F1}");
            key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(coords)));
            var prior = _cached?.Key == key ? _cached : null;
            if (prior != null && now < prior.Expires) return ReadForecast(prior.Json, place, now);
            if (now < _retryAfter) return Offline(key, place, now);
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.met.no/weatherapi/locationforecast/2.0/compact?{coords}");
            req.Headers.UserAgent.ParseAdd("ProjectCrystal/1.0 (+https://github.com/skvikat7-sudo/Window-to-Mac-basic-)");
            req.Headers.IfModifiedSince = prior?.Modified;
            using var response = await _http.SendAsync(req);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                _retryAfter = response.Headers.RetryAfter?.Date ?? now + (response.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(15));
            string json = response.StatusCode == HttpStatusCode.NotModified && prior != null ? prior.Json
                : await response.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
            var weather = ReadForecast(json, place, now);
            var expires = now.AddHours(3);
            if (response.Content.Headers.Expires is { } serverTime && serverTime > expires) expires = serverTime;
            _cached = new Forecast(key, json, expires, response.Content.Headers.LastModified ?? prior?.Modified, now);
            if (_cachePath != null) SaveCache(_cachePath, _cached);
            return weather;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Weather", $"Forecast unavailable ({ex.GetType().Name}).");
            if (_retryAfter < now.AddMinutes(5)) _retryAfter = now.AddMinutes(5);
            return Offline(key, place, now);
        }
        finally { _refresh.Release(); }
    }

    private static void SaveCache(string path, Forecast forecast)
    {
        var tmp = path + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(tmp, JsonSerializer.Serialize(forecast));
            File.Move(tmp, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private WeatherInfo Offline(string key, string place, DateTimeOffset now)
    {
        if (_cached is { } cached && cached.Key == key && now - cached.Received < TimeSpan.FromDays(1))
        {
            try
            {
                var value = ReadForecast(cached.Json, place, now);
                return value with { ConditionText = value.ConditionText + " (offline)", Source = "MET Norway · cached" };
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        }
        return Unavailable(place, "Weather unavailable.", now);
    }

    private static WeatherInfo ReadForecast(string json, string place, DateTimeOffset now)
    {
        using var doc = JsonDocument.Parse(json);
        var series = doc.RootElement.GetProperty("properties").GetProperty("timeseries");
        if (series.GetArrayLength() == 0) throw new JsonException("Empty forecast.");
        var frame = series[0];
        foreach (var item in series.EnumerateArray())
        {
            if (item.GetProperty("time").GetDateTimeOffset() > now) break;
            frame = item;
        }
        var data = frame.GetProperty("data");
        var d = data.GetProperty("instant").GetProperty("details");
        string symbol = "";
        foreach (var period in new[] { "next_1_hours", "next_6_hours", "next_12_hours" })
            if (data.TryGetProperty(period, out var part) && part.TryGetProperty("summary", out var summary)
                && summary.TryGetProperty("symbol_code", out var sym)) { symbol = sym.GetString() ?? ""; break; }
        (int code, string condition) = symbol switch
        {
            var s when s.Contains("thunder") => (95, "Thunderstorms"),
            var s when s.Contains("snow") => (71, "Snow"),
            var s when s.Contains("sleet") => (68, "Sleet"),
            var s when s.Contains("rain") => (61, "Rain"),
            var s when s.StartsWith("partlycloudy") => (2, "Partly cloudy"),
            var s when s.StartsWith("cloudy") => (3, "Cloudy"),
            var s when s.StartsWith("clearsky") => (0, "Clear sky"),
            var s when s.StartsWith("fair") => (1, "Mostly clear"),
            var s when s.StartsWith("fog") => (45, "Fog"),
            _ => (-1, "Forecast")
        };
        double temp = d.GetProperty("air_temperature").GetDouble();
        return new(true, place, temp, d.TryGetProperty("apparent_air_temperature", out var apparent) ? apparent.GetDouble() : temp,
            code, condition, d.GetProperty("wind_speed").GetDouble() * 3.6,
            (int)Math.Round(d.GetProperty("relative_humidity").GetDouble()), frame.GetProperty("time").GetDateTimeOffset(), "MET Norway");
    }

    private static WeatherInfo Unavailable(string place, string message, DateTimeOffset now) =>
        new(false, place, 0, 0, -1, message, 0, 0, now, "Unavailable");
}
