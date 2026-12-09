using System.Net;
using System.Net.Http;
using ProjectCrystal.Native.System;
using Xunit;

namespace ProjectCrystal.Tests;

public sealed class WeatherTests
{
    private sealed class ForecastHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = new();
        public bool Fail { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            Requests.Add(uri);
            string json = uri.Host == "geocoding-api.open-meteo.com"
                ? uri.Query.Contains("name=Paris") ? """{"results":[{"latitude":48.8,"longitude":2.4,"name":"Paris"}]}""" : "{}"
                : """{"current":{"temperature_2m":15,"apparent_temperature":14,"relative_humidity_2m":50,"weather_code":0,"wind_speed_10m":10}}""";
            return Task.FromResult(new HttpResponseMessage(Fail ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            });
        }
    }

    [Fact]
    public async Task AutoWeather_WaitsForRefreshAndHonorsDeniedLocation()
    {
        var handler = new ForecastHandler();
        using var client = new HttpClient(handler);
        int lookups = 0;
        var service = new WeatherService(client, () =>
        {
            lookups++;
            return Task.FromResult<(double, double)?>(null);
        });
        Assert.False((await service.GetWeatherAsync("Auto")).IsAvailable);
        Assert.Equal(0, lookups);
        Assert.False((await service.GetWeatherAsync("Auto", true)).IsAvailable);
        Assert.Equal(1, lookups);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task CityWeather_CachesByCityAndNeverSubstitutesAnotherForecast()
    {
        var handler = new ForecastHandler();
        using var client = new HttpClient(handler);
        var service = new WeatherService(client, () => throw new InvalidOperationException());
        var forecast = await service.GetWeatherAsync("Paris");
        Assert.True(forecast.IsAvailable);
        Assert.Equal("Paris", forecast.LocationName);
        Assert.Same(forecast, await service.GetWeatherAsync("Paris"));
        Assert.Equal(2, handler.Requests.Count);
        Assert.False((await service.GetWeatherAsync("Unknown")).IsAvailable);
        Assert.Equal(3, handler.Requests.Count);
        handler.Fail = true;
        Assert.False((await service.GetWeatherAsync("Rome")).IsAvailable);
        Assert.Equal("Cached", (await service.GetWeatherAsync("Paris", true)).Source);
        Assert.All(handler.Requests, uri => Assert.Equal("https", uri.Scheme));
    }
}
