using System.Net.Http;
using Windows.Devices.Geolocation;
using System.Text.Json;
using ProjectCrystal.Core.Diagnostics;
using ProjectCrystal.Core.Models;

namespace ProjectCrystal.Native.System;

public sealed class WeatherService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(6) };
    private readonly HttpClient _http;
    private readonly Func<Task<(double Latitude, double Longitude)?>> _locate;
    private bool _autoLocationEnabled;

    public WeatherService() : this(Http, GetWindowsLocationAsync) { }

    internal WeatherService(HttpClient http, Func<Task<(double Latitude, double Longitude)?>> locate)
    {
        _http = http;
        _locate = locate;
    }

    private static async Task<(double Latitude, double Longitude)?> GetWindowsLocationAsync()
    {
        if (await Geolocator.RequestAccessAsync() != GeolocationAccessStatus.Allowed) return null;
        var locator = new Geolocator { DesiredAccuracy = PositionAccuracy.Default };
        var position = await locator.GetGeopositionAsync(TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(8));
        var point = position.Coordinate.Point.Position;
        // Weather only needs approximate coordinates.
        return (Math.Round(point.Latitude, 1), Math.Round(point.Longitude, 1));
    }

    private WeatherInfo? _cached;
    private string _cachedQuery = "";
    private DateTimeOffset _lastFetch = DateTimeOffset.MinValue;

    public async Task<WeatherInfo> GetWeatherAsync(string locationSetting, bool forceRefresh = false)
    {
        string query = string.IsNullOrWhiteSpace(locationSetting) ? "Auto" : locationSetting.Trim();
        if (!forceRefresh && _cached != null && _cachedQuery == query && (DateTimeOffset.Now - _lastFetch).TotalMinutes < 15)
            return _cached;

        try
        {
            double lat, lon;
            string locName;
            if (string.Equals(query, "Auto", StringComparison.OrdinalIgnoreCase))
            {
                if (!forceRefresh && !_autoLocationEnabled)
                    return Unavailable("Local weather", "Refresh to use Windows location for weather.");
                var position = await _locate();
                _autoLocationEnabled = position.HasValue;
                if (position is null)
                    return Unavailable("Local weather", "Location unavailable. Check Windows location settings.");
                (lat, lon) = position.Value;
                locName = "Current location";
            }
            else
            {
                string geoUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=1&language=en&format=json";
                string geoJson = await _http.GetStringAsync(geoUrl);
                using var geoDoc = JsonDocument.Parse(geoJson);
                if (!geoDoc.RootElement.TryGetProperty("results", out var arr) || arr.GetArrayLength() == 0)
                    return Unavailable(query, "City not found.");
                var first = arr[0];
                lat = first.GetProperty("latitude").GetDouble();
                lon = first.GetProperty("longitude").GetDouble();
                locName = first.GetProperty("name").GetString() ?? query;
            }

            string wxUrl = $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(global::System.Globalization.CultureInfo.InvariantCulture)}&longitude={lon.ToString(global::System.Globalization.CultureInfo.InvariantCulture)}&current=temperature_2m,apparent_temperature,relative_humidity_2m,weather_code,wind_speed_10m";
            string wxJson = await _http.GetStringAsync(wxUrl);
            using var wxDoc = JsonDocument.Parse(wxJson);
            var cur = wxDoc.RootElement.GetProperty("current");
            double temp = cur.GetProperty("temperature_2m").GetDouble();
            double apparent = cur.GetProperty("apparent_temperature").GetDouble();
            int humidity = cur.GetProperty("relative_humidity_2m").GetInt32();
            int code = cur.GetProperty("weather_code").GetInt32();
            double wind = cur.GetProperty("wind_speed_10m").GetDouble();

            _cached = new WeatherInfo(
                true,
                locName,
                temp,
                apparent,
                code,
                DecodeWmoWeatherCode(code),
                wind,
                humidity,
                DateTimeOffset.Now,
                "Open-Meteo Live");
            _cachedQuery = query;
            _lastFetch = DateTimeOffset.Now;
            return _cached;
        }
        catch (Exception ex)
        {
            CrystalLogger.Warn("Weather", $"Weather refresh failed ({ex.GetType().Name}).");
            return _cached != null && _cachedQuery == query
                ? _cached with { ConditionText = $"{_cached.ConditionText} (cached)", Source = "Cached" }
                : Unavailable(query, "Weather unavailable.");
        }
    }

    private static WeatherInfo Unavailable(string place, string message) =>
        new(false, place, 0, 0, -1, message, 0, 0, DateTimeOffset.Now, "Unavailable");

    private static string DecodeWmoWeatherCode(int code) => code switch
    {
        0 => "Clear Sky",
        1 => "Mainly Clear",
        2 => "Partly Cloudy",
        3 => "Overcast",
        45 or 48 => "Fog",
        51 or 53 or 55 => "Drizzle",
        61 or 63 or 65 => "Rain",
        71 or 73 or 75 => "Snow",
        80 or 81 or 82 => "Rain Showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Fair"
    };
}
