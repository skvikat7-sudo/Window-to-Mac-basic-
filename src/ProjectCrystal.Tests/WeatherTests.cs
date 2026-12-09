using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using ProjectCrystal.Native.System;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class WeatherTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-01-01T00:10:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class ForecastHandler : HttpMessageHandler
    {
        public List<(Uri Uri, string Agent, DateTimeOffset? Modified)> Requests { get; } = new();
        public HttpStatusCode Status = HttpStatusCode.OK;
        private const string Forecast = """
            {"properties":{"timeseries":[
            {"time":"2026-01-01T00:00:00Z","data":{"instant":{"details":{"air_temperature":14,"relative_humidity":61,"wind_speed":2}},"next_1_hours":{"summary":{"symbol_code":"clearsky_night"}}}},
            {"time":"2026-01-01T01:00:00Z","data":{"instant":{"details":{"air_temperature":15,"relative_humidity":55,"wind_speed":3}},"next_6_hours":{"summary":{"symbol_code":"rain"}}}}]}}
            """;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add((request.RequestUri!, request.Headers.UserAgent.ToString(), request.Headers.IfModifiedSince));
            var res = new HttpResponseMessage(Status) { Content = new StringContent(Forecast) };
            res.Content.Headers.LastModified = DateTimeOffset.Parse("2025-12-31T23:00:00Z");
            res.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromHours(1));
            return Task.FromResult(res);
        }
    }

    [Fact]
    public async Task LocationRequiresRefreshAndHonorsDenial()
    {
        var handler = new ForecastHandler();
        using var http = new HttpClient(handler);
        int count = 0;
        var service = new WeatherService(http, () => { count++; return Task.FromResult<(double, double)?>(null); });
        Assert.False((await service.GetWeatherAsync("Auto")).IsAvailable);
        Assert.Equal(0, count);
        Assert.False((await service.GetWeatherAsync("Auto", true)).IsAvailable);
        Assert.Equal(1, count);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AutoSendsRoundedCoordinatesAndIdentifiesCrystal()
    {
        var handler = new ForecastHandler();
        using var http = new HttpClient(handler);
        var service = new WeatherService(http, () => Task.FromResult<(double, double)?>((12.9734, 77.5833)), new Clock());
        Assert.True((await service.GetWeatherAsync("Auto", true)).IsAvailable);
        var req = Assert.Single(handler.Requests);
        Assert.Equal("https://api.met.no/weatherapi/locationforecast/2.0/compact?lat=13.0&lon=77.6", req.Uri.AbsoluteUri);
        Assert.Contains("ProjectCrystal", req.Agent);
    }

    [Fact]
    public async Task CurrentHourAndConditionalCacheSurviveRestart()
    {
        var handler = new ForecastHandler();
        using var http = new HttpClient(handler);
        var clock = new Clock();
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "forecast.json");
            WeatherService Open() => new(http, () => throw new Exception("City lookup requested Windows location"), clock, path);
            var first = await Open().GetWeatherAsync("Paris, FR");
            Assert.Equal(14, first.TemperatureC);
            Assert.Equal(7.2, first.WindKmh, 6);
            Assert.Equal("Clear sky", first.ConditionText);
            clock.Now = clock.Now.AddHours(1);
            var service = Open();
            Assert.Equal("Rain", (await service.GetWeatherAsync("Paris, FR", true)).ConditionText);
            Assert.Single(handler.Requests);
            clock.Now = clock.Now.AddHours(3);
            handler.Status = HttpStatusCode.NotModified;
            Assert.True((await service.GetWeatherAsync("Paris, FR")).IsAvailable);
            Assert.Equal(2, handler.Requests.Count);
            Assert.NotNull(handler.Requests.Last().Modified);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task OutageNeverLeaksAnotherCityOrServesOldForecast()
    {
        var handler = new ForecastHandler();
        using var http = new HttpClient(handler);
        var clock = new Clock();
        var service = new WeatherService(http, () => throw new Exception(), clock);
        Assert.False((await service.GetWeatherAsync("NoSuchCity-01")).IsAvailable);
        Assert.Empty(handler.Requests);
        Assert.True((await service.GetWeatherAsync("Paris")).IsAvailable);
        clock.Now = clock.Now.AddHours(4);
        handler.Status = HttpStatusCode.TooManyRequests;
        Assert.Contains("offline", (await service.GetWeatherAsync("Paris")).ConditionText);
        Assert.False((await service.GetWeatherAsync("Rome", true)).IsAvailable);
        Assert.Equal(2, handler.Requests.Count);
        clock.Now = clock.Now.AddDays(1);
        handler.Status = HttpStatusCode.ServiceUnavailable;
        Assert.False((await service.GetWeatherAsync("Paris")).IsAvailable);
        Assert.Equal(3, handler.Requests.Count);
    }
}
