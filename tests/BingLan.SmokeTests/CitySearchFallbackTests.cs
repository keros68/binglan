using System.Diagnostics;
using System.Net;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

internal static class CitySearchFallbackTests
{
    private const string OpenMeteoHost = "geocoding-api.open-meteo.com";
    private const string NominatimHost = "nominatim.openstreetmap.org";
    private const string FallbackJson = """
        [{"place_id": 1547565, "name": "东京", "lat": "35.6895", "lon": "139.6917",
          "display_name": "东京, 日本", "address": {"country": "日本"}}]
        """;

    public static void PrefersOpenMeteo()
    {
        using var handler = new StubHandler((_, _) => Reply("""
            {"results": [
              {"id": 1, "name": "春田", "latitude": 39.8, "longitude": -89.6,
               "admin1": "伊利诺伊州", "admin2": "桑加蒙县", "admin3": "桑加蒙县",
               "admin4": "春田", "country": "美国"},
              {"id": 2, "name": "春田", "latitude": 44.0, "longitude": -123.0,
               "admin1": "俄勒冈州", "country": "美国"},
              {"id": 3, "name": "春田", "latitude": -43.3, "longitude": 171.9,
               "admin1": "坎特伯雷", "country": "新西兰"},
              {"name": "无效地点", "latitude": 91, "longitude": 0},
              {"name": "无效地点", "latitude": 0, "longitude": 1e999}
            ]}
            """));

        var outcome = CreateLookup(handler).SearchAsync("  春田 &  ").GetAwaiter().GetResult();

        AssertHosts(handler, OpenMeteoHost);
        var uri = handler.Requests[0];
        Assert(uri.AbsolutePath == "/v1/search" &&
               uri.Query == "?name=%E6%98%A5%E7%94%B0%20%26&count=8&language=zh&format=json",
            "只发送清理后的城市关键词和中文查询选项");
        Assert(outcome.Succeeded && outcome.Results.Select(result => result.DisplayName).SequenceEqual([
            "春田 · 桑加蒙县 · 伊利诺伊州 · 美国",
            "春田 · 俄勒冈州 · 美国",
            "春田 · 坎特伯雷 · 新西兰"
        ]), "过滤无效坐标并按行政区、国家区分同名地点");
        Assert(outcome.Results[0] is { Id: 1, Latitude: 39.8, Longitude: -89.6 },
            "选中的地点保留来源标识和坐标");
    }

    public static void FallsBackAfterFailure()
    {
        using var httpFailure = new StubHandler((request, _) => request.RequestUri!.Host == OpenMeteoHost
            ? Reply("{}", HttpStatusCode.ServiceUnavailable)
            : Reply(FallbackJson));
        using var malformed = new StubHandler((request, _) => request.RequestUri!.Host == OpenMeteoHost
            ? Reply("""{"results": {}}""")
            : Reply(FallbackJson));
        using var timedOut = new StubHandler((request, token) => request.RequestUri!.Host == OpenMeteoHost
            ? Hang(token)
            : Reply(FallbackJson));

        AssertFallback(httpFailure);
        AssertFallback(malformed);
        AssertFallback(timedOut, TimeSpan.FromMilliseconds(100));
    }

    public static void AcceptsSlowFallbackResponse()
    {
        using var handler = new StubHandler(async (request, token) =>
        {
            if (request.RequestUri!.Host == OpenMeteoHost)
            {
                return await Reply("{}");
            }

            await Task.Delay(TimeSpan.FromSeconds(7), token);
            return await Reply(FallbackJson);
        });
        var elapsed = Stopwatch.StartNew();

        AssertFallback(handler);
        Console.WriteLine($"城市搜索模拟备用服务延迟 7 秒，实际 {elapsed.ElapsedMilliseconds} ms 返回结果");
    }

    public static void UsesInjectedNominatim()
    {
        using var handler = new StubHandler((_, _) => Reply(FallbackJson));
        var lookup = new CityLookupService(new CitySearchService(handler), library: CityLibrary.Empty);

        var outcome = lookup.SearchAsync("东京").GetAwaiter().GetResult();

        AssertHosts(handler, NominatimHost);
        Assert(outcome.Succeeded && outcome.Results.Single().Name == "东京", "使用显式传入的在线服务");
    }

    public static void ReportsNetworkFailure()
    {
        using var handler = new StubHandler((request, _) => request.RequestUri!.Host == OpenMeteoHost
            ? throw new HttpRequestException("模拟连接失败")
            : Reply("{}", HttpStatusCode.BadGateway));

        var outcome = CreateLookup(handler).SearchAsync("东京").GetAwaiter().GetResult();

        AssertHosts(handler, OpenMeteoHost, NominatimHost);
        Assert(!outcome.Succeeded && outcome.Results.Count == 0 && outcome.Message.Contains("网络失败"),
            "两家服务都失败时显示网络错误");
    }

    public static void FallsBackAfterNoMatch()
    {
        using var fallbackMatch = new StubHandler((request, _) => request.RequestUri!.Host == OpenMeteoHost
            ? Reply("{}")
            : Reply(FallbackJson));
        AssertFallback(fallbackMatch);

        using var allEmpty = new StubHandler((request, _) => Reply(request.RequestUri!.Host == OpenMeteoHost
            ? """{"results": []}"""
            : "[]"));
        using var fallbackUnavailable = new StubHandler((request, _) => request.RequestUri!.Host == OpenMeteoHost
            ? Reply("{}")
            : Reply("{}", HttpStatusCode.BadGateway));
        using var primaryUnavailable = new StubHandler((request, _) => request.RequestUri!.Host == OpenMeteoHost
            ? Reply("{}", HttpStatusCode.BadGateway)
            : Reply("[]"));

        AssertNoMatch(allEmpty, "可换个写法");
        AssertNoMatch(fallbackUnavailable, "备用搜索服务暂不可用");
        AssertNoMatch(primaryUnavailable, "首选搜索服务暂不可用");
    }

    public static void CancelsOnUserRequest()
    {
        foreach (var cancelHost in new[] { OpenMeteoHost, NominatimHost })
        {
            using var cancellation = new CancellationTokenSource();
            using var handler = new StubHandler((request, token) =>
            {
                if (request.RequestUri!.Host != cancelHost)
                {
                    return Reply("{}");
                }

                cancellation.Cancel();
                return Hang(token);
            });

            try
            {
                _ = CreateLookup(handler).SearchAsync("东京", cancellation.Token).GetAwaiter().GetResult();
                throw new InvalidOperationException("用户取消应传播到调用方");
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                AssertHosts(handler, cancelHost == OpenMeteoHost ? [OpenMeteoHost] : [OpenMeteoHost, NominatimHost]);
            }
        }
    }

    public static void EnforcesTotalTimeout()
    {
        using var handler = new StubHandler((_, token) => Hang(token));
        var elapsed = Stopwatch.StartNew();
        var outcome = CreateLookup(handler, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(400))
            .SearchAsync("东京").WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();

        AssertHosts(handler, OpenMeteoHost, NominatimHost);
        Assert(!outcome.Succeeded && outcome.Message.Contains("超时"), "总时限到期时显示超时");
        Console.WriteLine($"城市搜索模拟总时限 400 ms，实际 {elapsed.ElapsedMilliseconds} ms");
    }

    public static void SkipsNetworkForLocalAndShortQueries()
    {
        using var handler = new StubHandler((_, _) => throw new InvalidOperationException("不应联网"));
        var library = CityLibrary.Parse("""{"schema":1,"entries":[{"n":"北京市","la":39.9,"lo":116.4}]}""");
        var lookup = CreateLookup(handler, library: library);

        var local = lookup.SearchAsync("北京").GetAwaiter().GetResult();
        var shortQuery = lookup.SearchAsync(" 京 ").GetAwaiter().GetResult();

        Assert(local.Succeeded && local.Results.Single().Name == "北京市", "内置城市优先命中");
        Assert(!shortQuery.Succeeded && shortQuery.Message.Contains("至少输入"), "短关键词提示补充输入");
        AssertHosts(handler);
    }

    private static CityLookupService CreateLookup(
        StubHandler handler,
        TimeSpan? primaryTimeout = null,
        TimeSpan? totalTimeout = null,
        CityLibrary? library = null) => new(
        new OpenMeteoCitySearchService(handler, primaryTimeout),
        new CitySearchService(handler),
        library ?? CityLibrary.Empty,
        totalTimeout);

    private static void AssertFallback(StubHandler handler, TimeSpan? primaryTimeout = null)
    {
        var outcome = CreateLookup(handler, primaryTimeout).SearchAsync("东京").GetAwaiter().GetResult();

        AssertHosts(handler, OpenMeteoHost, NominatimHost);
        Assert(outcome.Succeeded && outcome.Results.Single().DisplayName == "东京 · 日本",
            "备用服务返回地点");
        Assert(handler.UserAgents[1].Contains("BingLan/", StringComparison.Ordinal) &&
               handler.Requests[1].Query.Contains("accept-language=zh-CN", StringComparison.Ordinal),
            "备用服务保留应用标识和中文选项");
    }

    private static void AssertNoMatch(StubHandler handler, string detail)
    {
        var outcome = CreateLookup(handler).SearchAsync("东京").GetAwaiter().GetResult();

        AssertHosts(handler, OpenMeteoHost, NominatimHost);
        Assert(outcome.Succeeded && outcome.Results.Count == 0 &&
               outcome.Message.Contains("没有找到") && outcome.Message.Contains(detail),
            "至少一家服务返回空列表时提示没有匹配地点");
    }

    private static void AssertHosts(StubHandler handler, params string[] hosts) =>
        Assert(handler.Requests.Select(uri => uri.Host).SequenceEqual(hosts),
            $"预期请求 {string.Join(", ", hosts)}，实际为 {string.Join(", ", handler.Requests.Select(uri => uri.Host))}");

    private static Task<HttpResponseMessage> Reply(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json) });

    private static async Task<HttpResponseMessage> Hang(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("模拟请求应被取消");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];
        public List<string> UserAgents { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            UserAgents.Add(request.Headers.UserAgent.ToString());
            return send(request, cancellationToken);
        }
    }
}
