using BingLan.Core.Models;

namespace BingLan.Core.Services;

// 城市搜索优先查内置离线库，在线依次查询 Open-Meteo 和 Nominatim。
public sealed class CityLookupService
{
    // Allow time for both requests, the one-second Nominatim interval, and scheduling.
    private static readonly TimeSpan DefaultTotalTimeout = TimeSpan.FromSeconds(19);

    private readonly OpenMeteoCitySearchService? _primary;
    private readonly CitySearchService _fallback;
    private readonly TimeSpan _totalTimeout = DefaultTotalTimeout;
    // The built-in library is parsed on the first search, not when the app starts.
    private readonly Lazy<CityLibrary> _library;

    public CityLookupService()
        : this(new OpenMeteoCitySearchService(), new CitySearchService())
    {
    }

    // An explicitly supplied Nominatim client remains the sole online provider for this overload.
    public CityLookupService(CitySearchService online, CityLibrary? library = null)
    {
        _fallback = online;
        _library = library is null ? new(CityLibrary.LoadDefault) : new(() => library);
    }

    public CityLookupService(
        OpenMeteoCitySearchService primary,
        CitySearchService fallback,
        CityLibrary? library = null,
        TimeSpan? totalTimeout = null)
        : this(fallback, library)
    {
        _primary = primary;
        _totalTimeout = totalTimeout ?? DefaultTotalTimeout;
    }

    public int LocalEntryCount => _library.Value.Count;

    public async Task<CitySearchOutcome> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var name = query?.Trim() ?? string.Empty;
        if (name.Length < 2)
        {
            return new CitySearchOutcome(false, [], "请至少输入 2 个字符");
        }

        var local = _library.Value.Search(name);
        cancellationToken.ThrowIfCancellationRequested();
        if (local.Count > 0)
        {
            return new CitySearchOutcome(true, local, $"找到 {local.Count} 个候选地点");
        }
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(_totalTimeout);
        CitySearchOutcome? primary = null;
        CitySearchOutcome? fallback = null;
        try
        {
            if (_primary is not null)
            {
                primary = await _primary.SearchAsync(name, deadline.Token).ConfigureAwait(false);
                // A completed response is still valid if the search deadline expires here.
                cancellationToken.ThrowIfCancellationRequested();
                if (primary.Succeeded && primary.Results.Count > 0)
                {
                    return primary;
                }
            }

            deadline.Token.ThrowIfCancellationRequested();
            fallback = await _fallback.SearchAsync(name, deadline.Token).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (_primary is null || (fallback.Succeeded && fallback.Results.Count > 0))
            {
                return fallback;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The shared deadline also covers waiting for the Nominatim request gate.
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (primary is { Succeeded: true, Results.Count: 0 })
        {
            return new CitySearchOutcome(true, [],
                fallback?.Succeeded == true
                    ? "没有找到匹配地点，可换个写法或输入上级城市"
                    : "没有找到匹配地点（备用搜索服务暂不可用）");
        }

        if (fallback?.Succeeded == true)
        {
            return new CitySearchOutcome(true, [], "没有找到匹配地点（首选搜索服务暂不可用）");
        }

        return new CitySearchOutcome(false, [], "城市搜索网络失败或超时，请检查网络或代理后重试");
    }
}
