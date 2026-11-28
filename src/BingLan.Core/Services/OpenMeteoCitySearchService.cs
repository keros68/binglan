using System.Net.Http.Headers;
using System.Text.Json;
using BingLan.Core.Models;

namespace BingLan.Core.Services;

// Open-Meteo 地名搜索。请求只携带用户提交的地名和查询选项。
public sealed class OpenMeteoCitySearchService
{
    private const string Endpoint = "https://geocoding-api.open-meteo.com/v1/search";
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly HttpClient _httpClient;

    public OpenMeteoCitySearchService(HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.Timeout = timeout ?? DefaultTimeout;
        var version = typeof(OpenMeteoCitySearchService).Assembly.GetName().Version ?? new Version(0, 0, 0);
        _httpClient.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("BingLan", version.ToString(3)));
    }

    public async Task<CitySearchOutcome> SearchAsync(string name, CancellationToken cancellationToken)
    {
        try
        {
            var url = $"{Endpoint}?name={Uri.EscapeDataString(name)}&count=8&language=zh&format=json";
            var json = await _httpClient.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
            var results = ParseResults(json);
            return new CitySearchOutcome(true, results,
                results.Count == 0 ? "没有找到匹配地点" : $"找到 {results.Count} 个候选地点");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CitySearchOutcome(false, [], "城市搜索超时");
        }
        catch (HttpRequestException)
        {
            return new CitySearchOutcome(false, [], "城市搜索网络请求失败");
        }
        catch (JsonException)
        {
            return new CitySearchOutcome(false, [], "城市搜索结果无法解析");
        }
    }

    private static IReadOnlyList<CitySearchResult> ParseResults(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            (root.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.True))
        {
            throw new JsonException("城市搜索未返回有效结果");
        }

        // Open-Meteo omits empty fields, including the results list when it has no matches.
        if (!root.TryGetProperty("results", out var items))
        {
            return [];
        }
        if (items.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("城市搜索结果不是数组");
        }

        var results = new List<CitySearchResult>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !TryReadCoordinate(item, "latitude", 90, out var latitude) ||
                !TryReadCoordinate(item, "longitude", 180, out var longitude))
            {
                continue;
            }

            var name = ReadString(item, "name");
            if (name.Length == 0)
            {
                continue;
            }

            var country = ReadString(item, "country");
            string[] areas = [
                ReadString(item, "admin4"), ReadString(item, "admin3"),
                ReadString(item, "admin2"), ReadString(item, "admin1")
            ];
            var region = string.Join(" · ", areas
                .Where(area => area.Length > 0 &&
                    !area.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                    !area.Equals(country, StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase));
            var id = item.TryGetProperty("id", out var idElement) &&
                     idElement.ValueKind == JsonValueKind.Number &&
                     idElement.TryGetInt64(out var value)
                ? value
                : 0L;
            results.Add(new CitySearchResult(id, name, region, country, latitude, longitude));
        }

        return results;
    }

    private static string ReadString(JsonElement item, string property) =>
        item.TryGetProperty(property, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()?.Trim() ?? string.Empty
            : string.Empty;

    private static bool TryReadCoordinate(JsonElement item, string property, double limit, out double value)
    {
        value = 0;
        return item.TryGetProperty(property, out var element) &&
               element.ValueKind == JsonValueKind.Number &&
               element.TryGetDouble(out value) &&
               double.IsFinite(value) && value >= -limit && value <= limit;
    }
}
