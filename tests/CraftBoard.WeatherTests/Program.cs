using System.Globalization;
using System.Net;
using System.Text;
using cn.johnny.CraftBoard.Services;

return args.Contains("--live", StringComparer.Ordinal) ? await WeatherTests.RunLiveAsync() : await WeatherTests.RunAsync();

internal static class WeatherTests
{
    private const string WeatherJson = """
        {"latitude":31.247803,"longitude":121.5,"generationtime_ms":0.1,"utc_offset_seconds":28800,
         "timezone":"Asia/Shanghai","timezone_abbreviation":"GMT+8","elevation":5.0,
         "current_units":{"time":"iso8601","interval":"seconds","temperature_2m":"°C","weather_code":"wmo code"},
         "current":{"time":"2026-12-07T17:45","interval":900,"temperature_2m":22.6,"weather_code":2}}
        """;

    internal static async Task<int> RunAsync()
    {
        (string Name, Func<Task> Test)[] tests =
        [
            ("City search uses localized names and escapes user input", SearchCitiesAsync),
            ("Empty city search avoids a request", EmptySearchAsync),
            ("City search returns empty on network and malformed responses", FailedSearchAsync),
            ("Forecast coordinates and temperature ignore the current culture", InvariantForecastAsync),
            ("Repeated city requests use cache while force bypasses it", CacheAsync),
            ("Switching city keeps independent cached weather", SwitchCityAsync),
            ("A failed refresh retains only that city's last successful snapshot", RetainSnapshotAsync),
            ("First-time failures return an unavailable snapshot", UnavailableAsync),
            ("Malformed forecast fields are unavailable", MalformedForecastAsync),
            ("Service timeout is an error snapshot", TimeoutAsync),
            ("Caller cancellation remains cancellation, including cache hits", CancellationAsync),
            ("Caller cancellation wins over a simultaneous response-read failure", CancellationFailureRaceAsync),
            ("All current documented WMO conditions are translated", ConditionsAsync),
            ("An in-flight request yields control to its caller", NonBlockingAsync),
            ("Disposing the service preserves a supplied HttpClient", DisposalAsync),
        ];
        var failures = 0;
        foreach (var (name, test) in tests)
        {
            try { await test(); Console.WriteLine($"PASS {name}"); }
            catch (Exception exception) { failures++; Console.WriteLine($"FAIL {name}: {exception.Message}"); }
        }
        Console.WriteLine($"{tests.Length - failures}/{tests.Length} tests passed.");
        return failures == 0 ? 0 : 1;
    }

    internal static async Task<int> RunLiveAsync()
    {
        using var service = new WeatherService();
        var cities = await service.SearchCitiesAsync("Shanghai");
        if (cities.Count == 0) { Console.WriteLine("LIVE FAIL: no city results."); return 1; }
        var city = cities[0];
        Console.WriteLine($"LIVE CITY: {city} ({city.Latitude.ToString(CultureInfo.InvariantCulture)}, {city.Longitude.ToString(CultureInfo.InvariantCulture)})");
        var weather = await service.GetWeatherAsync(city.Latitude, city.Longitude);
        Console.WriteLine($"LIVE WEATHER: {weather.Weather} {weather.Temperature}; Error={weather.Error ?? "none"}; UpdatedAt={weather.UpdatedAt:O}");
        return weather.Error is null ? 0 : 1;
    }

    private static async Task SearchCitiesAsync()
    {
        var handler = new FixtureHandler((request, _) =>
        {
            Equal("geocoding-api.open-meteo.com", request.RequestUri!.Host);
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            Contains("%26", request.RequestUri.Query);
            Contains("name=上海 & 浦东", query);
            Contains("count=8&language=zh&format=json", query);
            return Json("""
                {"results":[{"id":1796236,"name":"上海","latitude":31.22222,"longitude":121.45806,
                "country":"中国","admin1":"上海市","timezone":"Asia/Shanghai","country_code":"CN"},
                {"name":"No coordinates"},{"name":"Invalid coordinates","latitude":91,"longitude":1}],"generationtime_ms":0.1}
                """);
        });
        using var client = new HttpClient(handler);
        using var service = new WeatherService(client);
        var cities = await service.SearchCitiesAsync("  上海 & 浦东  ");
        Equal(1, cities.Count);
        Equal("上海", cities[0].Name);
        Equal("上海市", cities[0].Region);
        Equal("中国", cities[0].Country);
        Equal("上海 · 上海市 · 中国", cities[0].ToString());
        Equal("上海 · 中国", new GeoCity("上海", "上海", "中国", 1, 2).ToString());
    }

    private static async Task EmptySearchAsync()
    {
        var handler = new FixtureHandler((_, _) => throw new Exception("Unexpected HTTP request"));
        using var client = new HttpClient(handler);
        using var service = new WeatherService(client);
        Equal(0, (await service.SearchCitiesAsync("  ")).Count);
        Equal(0, handler.Requests);
    }

    private static async Task FailedSearchAsync()
    {
        foreach (var body in new[] { "invalid", "null", "{\"results\":{}}" })
        {
            using var client = new HttpClient(new FixtureHandler((_, _) => Json(body)));
            using var service = new WeatherService(client);
            Equal(0, (await service.SearchCitiesAsync("上海")).Count);
        }
        using var failedClient = new HttpClient(new FixtureHandler((_, _) => throw new HttpRequestException("offline")));
        using var failedService = new WeatherService(failedClient);
        Equal(0, (await failedService.SearchCitiesAsync("上海")).Count);
    }

    private static async Task InvariantForecastAsync()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            using var client = new HttpClient(new FixtureHandler((request, _) =>
            {
                Equal("api.open-meteo.com", request.RequestUri!.Host);
                Contains("latitude=31.2304&longitude=121.4737", request.RequestUri.Query);
                Contains("current=temperature_2m,weather_code&timezone=auto", request.RequestUri.Query);
                return Json(WeatherJson);
            }));
            using var service = new WeatherService(client);
            var snapshot = await service.GetWeatherAsync(31.2304, 121.4737);
            Equal("多云", snapshot.Weather);
            Equal("23°C", snapshot.Temperature);
            True(snapshot.Error is null, "A valid forecast should have no error.");
            True(DateTime.Now - snapshot.UpdatedAt < TimeSpan.FromSeconds(5), "UpdatedAt should reflect the successful refresh.");
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    private static async Task CacheAsync()
    {
        var handler = new FixtureHandler((_, _) => Json(WeatherJson));
        using var client = new HttpClient(handler);
        using var service = new WeatherService(client);
        var initial = await service.GetWeatherAsync(31.2304, 121.4737);
        var cached = await service.GetWeatherAsync(31.2304, 121.4737);
        Equal(initial, cached);
        Equal(1, handler.Requests);
        await service.GetWeatherAsync(31.2304, 121.4737, force: true);
        Equal(2, handler.Requests);
    }

    private static async Task SwitchCityAsync()
    {
        var handler = new FixtureHandler((request, _) => Json(request.RequestUri!.Query.Contains("latitude=1&", StringComparison.Ordinal)
            ? WeatherJson : WeatherJson.Replace("22.6", "-4.2").Replace("\"weather_code\":2", "\"weather_code\":71")));
        using var client = new HttpClient(handler);
        using var service = new WeatherService(client);
        Equal("23°C", (await service.GetWeatherAsync(1, 2)).Temperature);
        var second = await service.GetWeatherAsync(3, 4);
        Equal("-4°C", second.Temperature);
        Equal("小雪", second.Weather);
        Equal("23°C", (await service.GetWeatherAsync(1, 2)).Temperature);
        Equal(2, handler.Requests);
    }

    private static async Task RetainSnapshotAsync()
    {
        var fail = false;
        var handler = new FixtureHandler((_, _) => fail
            ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)) : Json(WeatherJson));
        using var client = new HttpClient(handler);
        using var service = new WeatherService(client);
        var initial = await service.GetWeatherAsync(1, 2);
        fail = true;
        var retained = await service.GetWeatherAsync(1, 2, force: true);
        Equal(initial.Weather, retained.Weather);
        Equal(initial.Temperature, retained.Temperature);
        Equal(initial.UpdatedAt, retained.UpdatedAt);
        True(!string.IsNullOrWhiteSpace(retained.Error), "Refresh failures must be visible.");
        var differentCity = await service.GetWeatherAsync(3, 4);
        Equal("天气不可用", differentCity.Weather);
        Equal("--°C", differentCity.Temperature);
    }

    private static async Task UnavailableAsync()
    {
        using var client = new HttpClient(new FixtureHandler((_, _) => throw new HttpRequestException("offline")));
        using var service = new WeatherService(client);
        var result = await service.GetWeatherAsync(1, 2);
        Equal("天气不可用", result.Weather);
        Equal("--°C", result.Temperature);
        True(result.Error is not null, "An unavailable snapshot must include its error.");
        var invalid = await service.GetWeatherAsync(double.NaN, 2);
        True(invalid.Error is not null, "Invalid coordinates must fail gracefully.");
    }

    private static async Task MalformedForecastAsync()
    {
        foreach (var json in new[] { "not json", "null", "{}", "{\"current\":{\"temperature_2m\":null,\"weather_code\":0}}", "{\"current\":{\"temperature_2m\":20}}", "{\"current\":{\"temperature_2m\":20,\"weather_code\":\"0\"}}" })
        {
            using var client = new HttpClient(new FixtureHandler((_, _) => Json(json)));
            using var service = new WeatherService(client);
            var result = await service.GetWeatherAsync(1, 2);
            Equal("天气不可用", result.Weather);
            True(result.Error is not null, "Invalid JSON must include its error.");
        }
    }

    private static async Task TimeoutAsync()
    {
        using var client = new HttpClient(new FixtureHandler((_, _) => throw new TaskCanceledException("timeout")));
        using var service = new WeatherService(client);
        var result = await service.GetWeatherAsync(1, 2);
        Contains("超时", result.Error ?? "");
    }

    private static async Task CancellationAsync()
    {
        using var client = new HttpClient(new FixtureHandler((_, _) => Json(WeatherJson)));
        using var service = new WeatherService(client);
        await service.GetWeatherAsync(1, 2);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await ThrowsCancellationAsync(() => service.GetWeatherAsync(1, 2, cancellationToken: cancellation.Token));
        await ThrowsCancellationAsync(() => service.SearchCitiesAsync("上海", cancellation.Token));
        using var pendingClient = new HttpClient(new FixtureHandler(async (_, token) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        using var pendingService = new WeatherService(pendingClient);
        using var pendingCancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await ThrowsCancellationAsync(() => pendingService.GetWeatherAsync(3, 4, cancellationToken: pendingCancellation.Token));
    }

    private static async Task CancellationFailureRaceAsync()
    {
        using var cancellation = new CancellationTokenSource();
        using var client = new HttpClient(new FixtureHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new CancelingStream(cancellation)) })));
        using var service = new WeatherService(client);
        await ThrowsCancellationAsync(() => service.GetWeatherAsync(1, 2, cancellationToken: cancellation.Token));

        using var searchCancellation = new CancellationTokenSource();
        using var searchClient = new HttpClient(new FixtureHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StreamContent(new CancelingStream(searchCancellation)) })));
        using var searchService = new WeatherService(searchClient);
        await ThrowsCancellationAsync(() => searchService.SearchCitiesAsync("上海", searchCancellation.Token));
    }

    private static async Task ConditionsAsync()
    {
        (int Code, string Name)[] conditions =
        [
            (0,"晴"), (1,"大部晴朗"), (2,"多云"), (3,"阴"), (45,"雾"), (48,"雾凇"),
            (51,"小毛毛雨"), (53,"中毛毛雨"), (55,"强毛毛雨"), (56,"小冻毛毛雨"), (57,"强冻毛毛雨"),
            (61,"小雨"), (63,"中雨"), (65,"大雨"), (66,"小冻雨"), (67,"大冻雨"),
            (71,"小雪"), (73,"中雪"), (75,"大雪"), (77,"米雪"),
            (80,"小阵雨"), (81,"中阵雨"), (82,"强阵雨"), (85,"小阵雪"), (86,"大阵雪"),
            (95,"雷暴"), (96,"雷暴伴小冰雹"), (97,"强雷暴"), (99,"雷暴伴大冰雹"), (100,"未知天气")
        ];
        foreach (var (code, name) in conditions)
        {
            using var client = new HttpClient(new FixtureHandler((_, _) => Json(WeatherJson.Replace("\"weather_code\":2", $"\"weather_code\":{code}"))));
            using var service = new WeatherService(client);
            Equal(name, (await service.GetWeatherAsync(1, 2)).Weather);
        }
    }

    private static async Task NonBlockingAsync()
    {
        var release = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = new HttpClient(new FixtureHandler((_, _) => release.Task));
        using var service = new WeatherService(client);
        var pending = service.GetWeatherAsync(1, 2);
        True(!pending.IsCompleted, "The caller must regain control while the network is pending.");
        release.SetResult(await Json(WeatherJson));
        Equal("23°C", (await pending).Temperature);
    }

    private static async Task DisposalAsync()
    {
        var handler = new FixtureHandler((_, _) => Json(WeatherJson));
        using var client = new HttpClient(handler);
        var service = new WeatherService(client);
        service.Dispose();
        using var response = await client.GetAsync("https://example.invalid/");
        Equal(HttpStatusCode.OK, response.StatusCode);
        True(!handler.IsDisposed, "A supplied HttpClient belongs to its caller.");
    }

    private static Task<HttpResponseMessage> Json(string body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(body, Encoding.UTF8, "application/json") });

    private static async Task ThrowsCancellationAsync(Func<Task> action)
    {
        try { await action(); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Expected caller cancellation to propagate.");
    }

    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected '{expected}', got '{actual}'.");
    }

    private static void Contains(string expected, string actual) => True(actual.Contains(expected, StringComparison.Ordinal), $"Expected '{actual}' to contain '{expected}'.");
    private static void True(bool value, string message) { if (!value) throw new Exception(message); }

    private sealed class FixtureHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        internal bool IsDisposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return send(request, cancellationToken);
        }

        protected override void Dispose(bool disposing) { IsDisposed = true; base.Dispose(disposing); }
    }

    private sealed class CancelingStream(CancellationTokenSource cancellation) : MemoryStream(Encoding.UTF8.GetBytes("{}"))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            throw new IOException("The response stream failed as caller cancellation arrived.");
        }
    }
}
