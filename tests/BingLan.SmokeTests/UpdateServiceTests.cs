using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

/// <summary>Update checks and verified downloads, against an offline HTTP stub.</summary>
internal static class UpdateServiceTests
{
    private static readonly byte[] InstallerBytes = Encoding.UTF8.GetBytes("installer payload");

    internal static void TestVersionAndSchedule()
    {
        Check(UpdateService.ParseVersion("v0.2.2") == new Version(0, 2, 2), "v 前缀版本号可解析");
        Check(UpdateService.ParseVersion("0.3") == new Version(0, 3, 0), "两段版本号补齐为三段");
        Check(UpdateService.ParseVersion("nightly") is null, "非版本号标签被忽略");
        Check(UpdateService.Normalize(new Version(0, 2, 2, 0)) == new Version(0, 2, 2), "程序集四段版本按三段比较");

        var now = DateTimeOffset.Now;
        Check(UpdateService.IsAutoCheckDue(null, now), "从未检查过时到期");
        Check(!UpdateService.IsAutoCheckDue(now.AddHours(-23), now), "一天内不重复检查");
        Check(UpdateService.IsAutoCheckDue(now.AddHours(-24), now), "满一天后到期");
        Check(UpdateService.IsAutoCheckDue(now.AddHours(3), now), "时钟被调回时视为到期");

        Check(UpdateService.FormatAvailableBadgeText(null) is null, "无新版本时不生成徽标文案");
        var badgeRelease = new UpdateRelease(
            new Version(0, 4, 1, 0),
            string.Empty,
            new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.1"),
            null);
        Check(UpdateService.FormatAvailableBadgeText(badgeRelease) == "有新版本 0.4.1", "有新版本时格式化三段版本号徽标文案");

        var plain = UpdateNotesText.ToPlainText(
            "冰蓝桌面 1.1.1。\r\n\r\n\r\n### 改进\r\n\r\n- **新建**：右键 `新建`，见 [发布页](https://example.com)\r\n* 第二条\r\n\r\n");
        Check(plain == string.Join(Environment.NewLine, "冰蓝桌面 1.1.1。", "", "改进", "", "• 新建：右键 新建，见 发布页", "• 第二条"),
            $"更新说明应去掉标题、粗体、代码与链接标记，列表改为圆点并合并空行，实际：{plain}");
        Check(UpdateNotesText.ToPlainText("  ") == string.Empty, "空说明返回空字符串");
        Check(UpdateNotesText.ToPlainText("修复 `__init__.py` 读取") == "修复 __init__.py 读取", "文件名里的双下划线应保留");
    }

    internal static void TestReleaseParsing()
    {
        var release = UpdateService.ParseRelease(ReleaseJson("v0.3.0"));
        Check(release is { Installer: not null } && release.Version == new Version(0, 3, 0), "解析版本和安装包");
        Check(string.Equals(release!.Installer!.Sha256, Sha256Hex(InstallerBytes), StringComparison.OrdinalIgnoreCase), "读取 GitHub 公布的 SHA-256");
        Check(release.Notes == "更新说明", "读取更新说明");

        Check(UpdateService.ParseRelease(ReleaseJson("v0.3.0", prerelease: true)) is null, "预发布版本被忽略");
        Check(UpdateService.ParseRelease(ReleaseJson("v0.3.0", digest: null)) is { Installer: null },
            "没有校验值的安装包不可直接安装");
        Check(UpdateService.ParseRelease(ReleaseJson("v0.3.0", assetName: "other.zip")) is { Installer: null },
            "非安装包附件被忽略");
        Check(UpdateService.ParseRelease(ReleaseJson("v0.3.0", downloadUrl: "http://example.com/BingLan-Setup-0.3.0.exe")) is { Installer: null },
            "非 HTTPS 下载地址被拒绝");
        Check(UpdateService.ParseRelease(ReleaseJson("v0.3.0", downloadUrl: "https://evil.example.com/BingLan-Setup-0.3.0.exe")) is { Installer: null },
            "非可信域名下载地址被拒绝");
    }

    internal static void TestCheck()
    {
        Check(Run(new Version(0, 2, 2), "v0.3.0").Status == UpdateCheckStatus.Available, "新版本可用");
        Check(Run(new Version(0, 3, 0), "v0.3.0").Status == UpdateCheckStatus.UpToDate, "同版本视为最新");
        Check(Run(new Version(0, 4, 0), "v0.3.0").Status == UpdateCheckStatus.UpToDate, "本机更新时不提示降级");

        var failing = new UpdateService(new Version(0, 2, 2),
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        var failed = failing.CheckAsync().GetAwaiter().GetResult();
        Check(failed is { Status: UpdateCheckStatus.Failed, ErrorMessage: "GitHub 服务暂时不可用（HTTP 500），请稍后重试" },
            "服务器 500 返回明确状态提示");

        string? userAgent = null;
        var probe = new UpdateService(new Version(0, 2, 2), new StubHandler(request =>
        {
            userAgent = request.Headers.UserAgent.ToString();
            return Json(ReleaseJson("v0.2.2"));
        }));
        probe.CheckAsync().GetAwaiter().GetResult();
        Check(userAgent == "BingLan/0.2.2", "请求只带程序名和版本号");
    }

    internal static void TestRedirectDiscoverySkipsApiWhenUpToDate()
    {
        var apiCalls = 0;
        var headCalls = 0;
        var redirectOnlyHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                apiCalls++;
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (request.Method == HttpMethod.Head && request.RequestUri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                headCalls++;
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var upToDate = new UpdateService(new Version(0, 4, 8), redirectOnlyHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(upToDate.Status == UpdateCheckStatus.UpToDate, "302 发现版本不高于当前版本时判定最新");
        Check(headCalls == 1 && apiCalls == 0, "已是最新时通过 302 零次调用 api.github.com");

        // HEAD 返回 405 时回退 GET 仅读响应头
        var fallbackHeadCalls = 0;
        var fallbackGetCalls = 0;
        var fallbackApiCalls = 0;
        var headUnsupported = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                fallbackApiCalls++;
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (request.Method == HttpMethod.Head)
            {
                fallbackHeadCalls++;
                return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed);
            }
            if (request.Method == HttpMethod.Get && request.RequestUri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                fallbackGetCalls++;
                var redirect = new HttpResponseMessage(HttpStatusCode.MovedPermanently);
                redirect.Headers.Location = new Uri("/keros68/binglan/releases/tag/v0.4.8", UriKind.Relative);
                return redirect;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var fallbackResult = new UpdateService(new Version(0, 4, 8), headUnsupported)
            .CheckAsync().GetAwaiter().GetResult();
        Check(fallbackResult.Status == UpdateCheckStatus.UpToDate, "HEAD 不支持时回退 GET 301 仍可判定最新");
        Check(fallbackHeadCalls == 1 && fallbackGetCalls == 1 && fallbackApiCalls == 0,
            "HEAD 回退 GET 同样零次调用 api.github.com");

        var baseUri = new Uri(UpdateService.LatestReleasePageEndpoint);
        Check(!UpdateService.TryParseLatestRedirectLocation(
                new Uri("https://evil.example.com/keros68/binglan/releases/tag/v9.9.9"), baseUri, out _, out _, out _),
            "拒绝非 github.com 的重定向目标");
        Check(!UpdateService.TryParseLatestRedirectLocation(
                new Uri("http://github.com/keros68/binglan/releases/tag/v9.9.9"), baseUri, out _, out _, out _),
            "拒绝 HTTP 降级重定向目标");
    }

    internal static void TestRateLimitedApiFallsBackToChecksumsAndReleasePage()
    {
        var expectedSha = Sha256Hex(InstallerBytes);
        var checksumsBody = $"\uFEFF{expectedSha}  BingLan-Setup-0.4.8.exe\n" +
                            "0D5DC0353FCA7B857D57EB8F8CD9E702B6FDACE7039589BB5F351D72C694699A  BingLan-0.4.8-portable.zip\n";

        var degradedHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (request.Method == HttpMethod.Head && uri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            if (uri == "https://api.github.com/repos/keros68/binglan/releases/tags/v0.4.8")
            {
                var limited = new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    ReasonPhrase = "rate limit exceeded",
                    Content = new StringContent("""{"message":"API rate limit exceeded for 38.175.104.157."}""")
                };
                limited.Headers.Add("X-RateLimit-Remaining", "0");
                return limited;
            }
            if (request.Method == HttpMethod.Get
                && uri == "https://github.com/keros68/binglan/releases/download/v0.4.8/SHA256SUMS.txt")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Get,
                        "https://release-assets.githubusercontent.com/assets/SHA256SUMS.txt"),
                    Content = new StringContent(checksumsBody, Encoding.UTF8, "text/plain")
                };
            }
            if (request.Method == HttpMethod.Head
                && uri == "https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe")
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Head,
                        "https://release-assets.githubusercontent.com/assets/BingLan-Setup-0.4.8.exe"),
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = 47_321_600;
                return head;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var result = new UpdateService(new Version(0, 4, 6), degradedHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(result.Status == UpdateCheckStatus.Available && result.Release is not null,
            "API 403 限流时走 SHA256SUMS.txt + HEAD 降级仍发现新版本");
        Check(result.Release!.Version == new Version(0, 4, 8), "降级解析版本号为 0.4.8");
        Check(result.Release.PageUrl == new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8"),
            "降级保留官方发布页链接");
        Check(result.Release.Installer is { } asset
            && asset.Name == "BingLan-Setup-0.4.8.exe"
            && asset.Size == 47_321_600
            && string.Equals(asset.Sha256, expectedSha, StringComparison.OrdinalIgnoreCase),
            "降级解析 SHA256SUMS.txt 与 HEAD 安装包大小");

        // 资产不可得、重定向到不可信域名或超限时，降级为仅发布页可用（Installer == null）
        var untrustedRedirectHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (request.Method == HttpMethod.Head && uri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            if (uri.StartsWith(UpdateService.ReleaseByTagEndpointPrefix, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (uri.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(checksumsBody, Encoding.UTF8, "text/plain")
                };
            }
            if (request.Method == HttpMethod.Head && uri.EndsWith("BingLan-Setup-0.4.8.exe", StringComparison.Ordinal))
            {
                var evil = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(HttpMethod.Head, "https://evil.example.com/BingLan-Setup-0.4.8.exe"),
                    Content = new ByteArrayContent([])
                };
                evil.Content.Headers.ContentLength = 47_321_600;
                return evil;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var pageOnly = new UpdateService(new Version(0, 4, 6), untrustedRedirectHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(pageOnly is { Status: UpdateCheckStatus.Available, Release: { Installer: null } },
            "安装包最终重定向域名不可信时拒绝直接安装但仍返回发布页");

        var missingChecksumsHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (request.Method == HttpMethod.Head && uri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });

        var noAsset = new UpdateService(new Version(0, 4, 6), missingChecksumsHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(noAsset is { Status: UpdateCheckStatus.Available, Release: { Installer: null } }
            && noAsset.Release!.Version == new Version(0, 4, 8),
            "SHA256SUMS 不可得时仍降级返回 Available + PageUrl");
    }

    internal static void TestRateLimitMessageAndCooldown()
    {
        var fixedNowUtc = new DateTimeOffset(2026, 11, 24, 14, 0, 0, TimeSpan.Zero);
        var chinaZone = TimeZoneInfo.CreateCustomTimeZone("TestUTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var clock = new FixedTimeProvider(fixedNowUtc, chinaZone);
        var resetUtc = new DateTimeOffset(2026, 11, 24, 14, 24, 0, TimeSpan.Zero);

        var rateLimited = UpdateService.Create(
            new Version(0, 4, 6),
            handler: new StubHandler(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    ReasonPhrase = "rate limit exceeded"
                };
                response.Headers.Add("X-RateLimit-Remaining", "0");
                response.Headers.Add("X-RateLimit-Reset", resetUtc.ToUnixTimeSeconds().ToString());
                return response;
            }),
            noRedirectHandler: new StubHandler(_ =>
            {
                var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    ReasonPhrase = "rate limit exceeded"
                };
                response.Headers.Add("X-RateLimit-Remaining", "0");
                response.Headers.Add("X-RateLimit-Reset", resetUtc.ToUnixTimeSeconds().ToString());
                return response;
            }),
            timeProvider: clock);

        var limitedResult = rateLimited.CheckAsync().GetAwaiter().GetResult();
        Check(limitedResult.Status == UpdateCheckStatus.Failed, "403 限流返回失败状态");
        Check(limitedResult.ErrorMessage == "GitHub 访问受限（当前出口 IP 请求过多），请于 22:24 后重试或前往发布页查看",
            $"403 限流提示应包含本地重置时间 22:24，实际：{limitedResult.ErrorMessage}");
        Check(limitedResult.RetryAfterUtc == resetUtc, "403 限流应带出 RetryAfterUtc");

        Check(!UpdateService.IsAutoCheckDue(null, fixedNowUtc, limitedResult.RetryAfterUtc), "冷却期内阻止自动重试");
        Check(!UpdateService.IsAutoCheckDue(null, resetUtc.AddSeconds(-1), limitedResult.RetryAfterUtc), "冷却期结束前 1 秒仍阻止");
        Check(UpdateService.IsAutoCheckDue(null, resetUtc, limitedResult.RetryAfterUtc), "到达 RetryAfterUtc 后恢复自动检查");
        Check(UpdateService.IsRetryAllowed(limitedResult.RetryAfterUtc, fixedNowUtc.AddHours(-5)),
            "时钟大幅回调超过最大冷却上限时不永久锁死");

        var retryAfterHandler = new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(10));
            return response;
        });
        var retryAfterResult = UpdateService.Create(
            new Version(0, 4, 6),
            handler: retryAfterHandler,
            noRedirectHandler: retryAfterHandler,
            timeProvider: clock).CheckAsync().GetAwaiter().GetResult();
        Check(retryAfterResult.Status == UpdateCheckStatus.Failed
            && retryAfterResult.RetryAfterUtc == fixedNowUtc.AddMinutes(10)
            && retryAfterResult.ErrorMessage == "GitHub 访问受限（当前出口 IP 请求过多），请于 22:10 后重试或前往发布页查看",
            "429 Retry-After 解析冷却时间与本地提示");

        var bodyOnly403Handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("""{"message":"API rate limit exceeded for 38.175.104.157."}""")
        });
        var bodyOnlyResult = UpdateService.Create(
            new Version(0, 4, 6),
            handler: bodyOnly403Handler,
            noRedirectHandler: bodyOnly403Handler,
            timeProvider: clock).CheckAsync().GetAwaiter().GetResult();
        Check(bodyOnlyResult is { Status: UpdateCheckStatus.Failed, ErrorMessage: "GitHub 访问受限（当前出口 IP 请求过多），请稍后重试或前往发布页查看" },
            "无重置头但响应体含 rate limit 的 403 也能精准识别");
    }

    internal static void TestErrorClassificationForProxyTlsDnsAndHttpIOException()
    {
        var proxy407 = new UpdateService(new Version(0, 4, 6),
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ProxyAuthenticationRequired)))
            .CheckAsync().GetAwaiter().GetResult();
        Check(proxy407 is { Status: UpdateCheckStatus.Failed, ErrorMessage: "代理连接失败，请检查系统代理设置" },
            "407 映射为代理连接失败");

        var proxyTunnel = new UpdateService(new Version(0, 4, 6),
            new StubHandler(_ => throw new HttpRequestException(HttpRequestError.ProxyTunnelError)))
            .CheckAsync().GetAwaiter().GetResult();
        Check(proxyTunnel is { Status: UpdateCheckStatus.Failed, ErrorMessage: "代理连接失败，请检查系统代理设置" },
            "ProxyTunnelError 映射为代理连接失败");

        var dnsError = new UpdateService(new Version(0, 4, 6),
            new StubHandler(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError)))
            .CheckAsync().GetAwaiter().GetResult();
        Check(dnsError is { Status: UpdateCheckStatus.Failed, ErrorMessage: "无法解析 GitHub 域名，请检查网络或 DNS 设置" },
            "NameResolutionError 映射为 DNS 失败");

        var tlsError = new UpdateService(new Version(0, 4, 6),
            new StubHandler(_ => throw new HttpRequestException(HttpRequestError.SecureConnectionError)))
            .CheckAsync().GetAwaiter().GetResult();
        Check(tlsError is { Status: UpdateCheckStatus.Failed, ErrorMessage: "安全连接（TLS）失败，请检查系统时间或代理证书" },
            "SecureConnectionError 映射为 TLS 失败");

        var ioError = new UpdateService(new Version(0, 4, 6),
            new StubHandler(_ => throw new HttpIOException(HttpRequestError.ResponseEnded, "premature EOF")))
            .CheckAsync().GetAwaiter().GetResult();
        Check(ioError is { Status: UpdateCheckStatus.Failed, ErrorMessage: "网络连接中断，请稍后重试" },
            "HttpIOException 被安全捕获并映射为网络连接中断");

        var serviceUnavailable = new UpdateService(new Version(0, 4, 6),
            new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))
            .CheckAsync().GetAwaiter().GetResult();
        Check(serviceUnavailable is { Status: UpdateCheckStatus.Failed, ErrorMessage: "GitHub 服务暂时不可用（HTTP 503），请稍后重试" },
            "503 映射为服务暂时不可用");

        var genericConnection = new UpdateService(new Version(0, 4, 6),
            new StubHandler(_ => throw new HttpRequestException(HttpRequestError.ConnectionError)))
            .CheckAsync().GetAwaiter().GetResult();
        Check(genericConnection is { Status: UpdateCheckStatus.Failed, ErrorMessage: "网络请求失败" },
            "常规连接异常保留网络请求失败提示");

        var downloadDir = Path.Combine(Path.GetTempPath(), $"BingLan-update-io-{Guid.NewGuid():N}");
        try
        {
            var trustedUrl = new Uri("https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe");
            var asset = new UpdateAsset("BingLan-Setup-0.4.8.exe", trustedUrl,
                InstallerBytes.Length, Sha256Hex(InstallerBytes));
            var expectedPath = Path.Combine(downloadDir, asset.Name);

            var downloadService = new UpdateService(new Version(0, 4, 6),
                new StubHandler(_ => throw new HttpIOException(HttpRequestError.ResponseEnded, "stream cut")));
            ExpectFailure(() => downloadService.DownloadAsync(asset, downloadDir), "网络连接中断，请稍后重试");
            Check(!File.Exists(expectedPath), "HttpIOException 中断后不应残留文件");

            // 写入部分字节后网络流抛出普通 IOException（含 SocketException），应报网络中断且清理半截残留文件
            var socketCutService = new UpdateService(new Version(0, 4, 6),
                new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new FailingReadStream(InstallerBytes[..4]))
                }));
            ExpectFailure(() => socketCutService.DownloadAsync(asset, downloadDir), "网络连接中断，请稍后重试");
            Check(!File.Exists(expectedPath), "流读取中断后半截安装包文件必须被删除");

            // 403 错误响应体读取流抛出普通 IOException 时，同样应报网络中断而非本地写盘失败
            var forbiddenStreamCutService = new UpdateService(new Version(0, 4, 6),
                new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StreamContent(new FailingReadStream([]))
                }));
            ExpectFailure(() => forbiddenStreamCutService.DownloadAsync(asset, downloadDir), "网络连接中断，请稍后重试");
            Check(!File.Exists(expectedPath), "403 响应体读流中断后不应残留文件");
        }
        finally
        {
            if (Directory.Exists(downloadDir))
            {
                Directory.Delete(downloadDir, true);
            }
        }
    }

    internal static void TestDiscoveryFallbackAndSubTimeoutResilience()
    {
        // D2: github.com 遇到网络异常或非限流 403 时回退 api.github.com，保持与旧版网络兼容
        var apiFallbackCalls = 0;
        var blockedWebHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "github.com")
            {
                throw new HttpRequestException(HttpRequestError.ConnectionError, "web blocked");
            }
            if (request.RequestUri.AbsoluteUri == UpdateService.LatestReleaseEndpoint)
            {
                apiFallbackCalls++;
                return Json(ReleaseJson("v0.4.8", assetName: "BingLan-Setup-0.4.8.exe",
                    downloadUrl: "https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe"));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var fromApi = new UpdateService(new Version(0, 4, 6), blockedWebHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(fromApi is { Status: UpdateCheckStatus.Available, Release: { Version.Minor: 4, Version.Build: 8 } }
            && apiFallbackCalls == 1,
            "github.com 连接失败时应回退 api.github.com 并成功发现新版本");

        var nonRateLimit403Handler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = new StringContent("Access denied by corporate proxy")
                };
            }
            if (request.RequestUri.AbsoluteUri == UpdateService.LatestReleaseEndpoint)
            {
                return Json(ReleaseJson("v0.4.8", assetName: "BingLan-Setup-0.4.8.exe",
                    downloadUrl: "https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe"));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var fromApiAfter403 = new UpdateService(new Version(0, 4, 6), nonRateLimit403Handler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(fromApiAfter403.Status == UpdateCheckStatus.Available,
            "github.com 返回非限流 403 时应回退 api.github.com");

        // D7: 若外部注入了自动跟随重定向的 handler（返回 200 且最终 RequestUri 为 /releases/tag/），仍保持 0 次 API 调用
        var autoRedirectApiCalls = 0;
        var autoRedirectHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "api.github.com")
            {
                autoRedirectApiCalls++;
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = new HttpRequestMessage(request.Method,
                    "https://github.com/keros68/binglan/releases/tag/v0.4.8")
            };
        });
        var autoRedirectResult = new UpdateService(new Version(0, 4, 8), autoRedirectHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(autoRedirectResult.Status == UpdateCheckStatus.UpToDate && autoRedirectApiCalls == 0,
            "自动重定向 handler 返回 200 且终址为 /releases/tag/ 时仍保持零 API 调用");

        // D7 新版本路径：自动重定向 200 终址指向 v0.4.9 时，即便 API 受限也保留准确版本号与规范 PageUrl
        var autoRedirectNewerHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    RequestMessage = new HttpRequestMessage(request.Method,
                        "https://github.com/keros68/binglan/releases/tag/v0.4.9/")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });
        var autoRedirectNewer = new UpdateService(new Version(0, 4, 8), autoRedirectNewerHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(autoRedirectNewer is { Status: UpdateCheckStatus.Available, Release: { Installer: null } }
            && autoRedirectNewer.Release!.Version == new Version(0, 4, 9)
            && autoRedirectNewer.Release.PageUrl == new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.9"),
            "自动重定向 200 终址发现新版本时应保留 0.4.9 与规范 PageUrl");

        // D3: API tag 查询卡死触发子超时，不耗尽总超时，后续 SHA256SUMS.txt + HEAD 降级仍成功
        var expectedSha = Sha256Hex(InstallerBytes);
        var checksumsCrlf = $"# BingLan release checksums\r\n" +
                            $"{expectedSha.ToLowerInvariant()}\t*BingLan-Setup-0.4.8.exe\r\n" +
                            $"0D5DC0353FCA7B857D57EB8F8CD9E702B6FDACE7039589BB5F351D72C694699A  BingLan-0.4.8-portable.zip\r\n";
        var stallingApiHandler = new AsyncStubHandler(async (request, ct) =>
        {
            var uri = request.RequestUri!.AbsoluteUri;
            if (request.Method == HttpMethod.Head && uri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            if (uri == "https://api.github.com/repos/keros68/binglan/releases/tags/v0.4.8")
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (uri == "https://github.com/keros68/binglan/releases/download/v0.4.8/SHA256SUMS.txt")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(checksumsCrlf, Encoding.UTF8, "text/plain")
                };
            }
            if (request.Method == HttpMethod.Head
                && uri == "https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe")
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent([])
                };
                head.Content.Headers.ContentLength = 47_321_600;
                return head;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var subTimeoutResult = new UpdateService(new Version(0, 4, 6), stallingApiHandler, TimeSpan.FromMilliseconds(900))
            .CheckAsync().GetAwaiter().GetResult();
        Check(subTimeoutResult is { Status: UpdateCheckStatus.Available, Release: { Installer: not null } }
            && string.Equals(subTimeoutResult.Release!.Installer!.Sha256, expectedSha, StringComparison.OrdinalIgnoreCase),
            "API tag 子超时不耗尽总预算，仍可走 SHA256SUMS.txt（CRLF/* 注释变体）降级成功");
    }

    internal static void TestApiPathRateLimitAndExtremeResetValues()
    {
        var fixedNowUtc = new DateTimeOffset(2026, 11, 24, 14, 0, 0, TimeSpan.Zero);
        var chinaZone = TimeZoneInfo.CreateCustomTimeZone("TestUTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var clock = new FixedTimeProvider(fixedNowUtc, chinaZone);

        // T3 & D9: 发现阶段回退到 api.github.com，API 返回 403 + X-RateLimit-Reset + 存在 10 分钟时钟偏差的 Date 头
        var apiCalled = 0;
        var serverNowUtc = fixedNowUtc.AddMinutes(-10); // 服务器时钟比本机慢 10 分钟
        var serverResetUtc = serverNowUtc.AddMinutes(24); // 距服务器当前时间 24 分钟后重置 => 本地 22:24
        var apiRateLimitHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "github.com")
            {
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (request.RequestUri.AbsoluteUri == UpdateService.LatestReleaseEndpoint)
            {
                apiCalled++;
                var resp = new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    ReasonPhrase = "rate limit exceeded"
                };
                resp.Headers.Date = serverNowUtc;
                resp.Headers.Add("X-RateLimit-Remaining", "0");
                resp.Headers.Add("X-RateLimit-Reset", serverResetUtc.ToUnixTimeSeconds().ToString());
                return resp;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var apiLimited = UpdateService.Create(
            new Version(0, 4, 6),
            handler: apiRateLimitHandler,
            noRedirectHandler: apiRateLimitHandler,
            timeProvider: clock).CheckAsync().GetAwaiter().GetResult();
        Check(apiCalled == 1 && apiLimited.Status == UpdateCheckStatus.Failed,
            "回退到 API 路径后命中 403 限流应返回失败");
        Check(apiLimited.RetryAfterUtc == fixedNowUtc.AddMinutes(24)
            && apiLimited.ErrorMessage == "GitHub 访问受限（当前出口 IP 请求过多），请于 22:24 后重试或前往发布页查看",
            $"API 路径限流应按响应 Date 校正偏差得到 22:24，实际：{apiLimited.ErrorMessage}");

        // D1 & T5: 超大 X-RateLimit-Reset（超过 DateTimeOffset.MaxValue）与超大 Retry-After 均不抛异常且安全钳制
        foreach (var rawReset in new[] { "999999999999999", long.MaxValue.ToString() })
        {
            var hugeResetHandler = new StubHandler(_ =>
            {
                var resp = new HttpResponseMessage(HttpStatusCode.Forbidden);
                resp.Headers.Add("X-RateLimit-Remaining", "0");
                resp.Headers.Add("X-RateLimit-Reset", rawReset);
                return resp;
            });
            var hugeResetResult = UpdateService.Create(
                new Version(0, 4, 6),
                handler: hugeResetHandler,
                noRedirectHandler: hugeResetHandler,
                timeProvider: clock).CheckAsync().GetAwaiter().GetResult();
            Check(hugeResetResult.Status == UpdateCheckStatus.Failed
                && hugeResetResult.RetryAfterUtc == fixedNowUtc + UpdateService.MaxRateLimitCooldown,
                $"超大 X-RateLimit-Reset={rawReset} 不崩溃且钳制到 MaxRateLimitCooldown");
        }

        var hugeRetryAfterHandler = new StubHandler(_ =>
        {
            var resp = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            resp.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromDays(365));
            return resp;
        });
        var hugeRetryAfterResult = UpdateService.Create(
            new Version(0, 4, 6),
            handler: hugeRetryAfterHandler,
            noRedirectHandler: hugeRetryAfterHandler,
            timeProvider: clock).CheckAsync().GetAwaiter().GetResult();
        Check(hugeRetryAfterResult.Status == UpdateCheckStatus.Failed
            && hugeRetryAfterResult.RetryAfterUtc == fixedNowUtc + UpdateService.MaxRateLimitCooldown,
            "超大 Retry-After 不崩溃且钳制到 MaxRateLimitCooldown");
    }

    internal static void TestHopByHopRedirectsProxyFallbackAndPartialCooldown()
    {
        var fixedNowUtc = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
        var chinaZone = TimeZoneInfo.CreateCustomTimeZone("TestUTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        var clock = new FixedTimeProvider(fixedNowUtc, chinaZone);
        var expectedSha = Sha256Hex(InstallerBytes);
        var checksumsBody = $"{expectedSha}  BingLan-Setup-0.4.8.exe\n";

        // 1. 降级资产重定向至非白名单主机时，在发起下一跳请求前中止，evil.example.com 请求次数必须为 0；
        //    合法 2 跳可信重定向（github.com -> objects.githubusercontent.com -> release-assets.githubusercontent.com）正常成功。
        var evilHits = 0;
        var untrustedHopHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host.Equals("evil.example.com", StringComparison.OrdinalIgnoreCase))
            {
                evilHits++;
                return Bytes(InstallerBytes);
            }
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            if (uri.AbsoluteUri.StartsWith(UpdateService.ReleaseByTagEndpointPrefix, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (uri.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
            {
                var hop1 = new HttpResponseMessage(HttpStatusCode.Found);
                hop1.Headers.Location = new Uri("https://evil.example.com/steal-checksums.txt");
                return hop1;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var rejectedHopResult = new UpdateService(new Version(0, 4, 6), untrustedHopHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(rejectedHopResult is { Status: UpdateCheckStatus.Available, Release: { Installer: null } }
            && evilHits == 0,
            $"降级 SHA256SUMS 302 指向非白名单主机必须在请求前拦截（evilHits={evilHits}）");

        var headEvilHits = 0;
        var untrustedHeadHopHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host.Equals("evil.example.com", StringComparison.OrdinalIgnoreCase))
            {
                headEvilHits++;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            if (uri.AbsoluteUri.StartsWith(UpdateService.ReleaseByTagEndpointPrefix, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (uri.AbsoluteUri.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(checksumsBody, Encoding.UTF8, "text/plain")
                };
            }
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri.EndsWith("BingLan-Setup-0.4.8.exe", StringComparison.Ordinal))
            {
                var hop = new HttpResponseMessage(HttpStatusCode.Found);
                hop.Headers.Location = new Uri("https://evil.example.com/BingLan-Setup-0.4.8.exe");
                return hop;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var rejectedHeadHop = new UpdateService(new Version(0, 4, 6), untrustedHeadHopHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(rejectedHeadHop is { Status: UpdateCheckStatus.Available, Release: { Installer: null } }
            && headEvilHits == 0,
            $"降级安装包 HEAD 302 指向非白名单主机必须在请求前拦截（headEvilHits={headEvilHits}）");

        var trustedMultiHopHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            if (uri.AbsoluteUri.StartsWith(UpdateService.ReleaseByTagEndpointPrefix, StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }
            if (uri.AbsoluteUri == "https://github.com/keros68/binglan/releases/download/v0.4.8/SHA256SUMS.txt")
            {
                var hop1 = new HttpResponseMessage(HttpStatusCode.Found);
                hop1.Headers.Location = new Uri("https://release-assets.githubusercontent.com/hop1/SHA256SUMS.txt");
                return hop1;
            }
            if (uri.AbsoluteUri == "https://release-assets.githubusercontent.com/hop1/SHA256SUMS.txt")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(checksumsBody, Encoding.UTF8, "text/plain")
                };
            }
            if (request.Method == HttpMethod.Head
                && uri.AbsoluteUri == "https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe")
            {
                var hop1 = new HttpResponseMessage(HttpStatusCode.Found);
                hop1.Headers.Location = new Uri("https://objects.githubusercontent.com/hop1/BingLan-Setup-0.4.8.exe");
                return hop1;
            }
            if (request.Method == HttpMethod.Head
                && uri.AbsoluteUri == "https://objects.githubusercontent.com/hop1/BingLan-Setup-0.4.8.exe")
            {
                var head = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([]) };
                head.Content.Headers.ContentLength = 12_345_678;
                return head;
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var trustedMultiHopResult = new UpdateService(new Version(0, 4, 6), trustedMultiHopHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(trustedMultiHopResult is { Status: UpdateCheckStatus.Available, Release.Installer: { Size: 12_345_678 } },
            "合法可信域 302 跳转链应逐跳放行并成功解析安装包");

        // 2. 代理拦截 github.com（ProxyTunnelError 或 407）但放行 api.github.com 时，回退 API 发现新版本
        var tunnelFallbackHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "github.com")
            {
                throw new HttpRequestException(HttpRequestError.ProxyTunnelError, "proxy blocked github.com");
            }
            if (request.RequestUri.AbsoluteUri == UpdateService.LatestReleaseEndpoint)
            {
                return Json(ReleaseJson("v0.4.8", assetName: "BingLan-Setup-0.4.8.exe",
                    downloadUrl: "https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe"));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var tunnelFallback = new UpdateService(new Version(0, 4, 6), tunnelFallbackHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(tunnelFallback is { Status: UpdateCheckStatus.Available, Release.Version.Build: 8 },
            "ProxyTunnelError 阻断 github.com 时应先回退 api.github.com 成功发现新版本");

        var proxy407WebOnlyCalls = 0;
        var proxy407FallbackHandler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "github.com")
            {
                proxy407WebOnlyCalls++;
                return new HttpResponseMessage(HttpStatusCode.ProxyAuthenticationRequired);
            }
            if (request.RequestUri.AbsoluteUri == UpdateService.LatestReleaseEndpoint)
            {
                return Json(ReleaseJson("v0.4.8", assetName: "BingLan-Setup-0.4.8.exe",
                    downloadUrl: "https://github.com/keros68/binglan/releases/download/v0.4.8/BingLan-Setup-0.4.8.exe"));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var proxy407Fallback = new UpdateService(new Version(0, 4, 6), proxy407FallbackHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(proxy407Fallback is { Status: UpdateCheckStatus.Available, Release.Version.Build: 8 } && proxy407WebOnlyCalls == 1,
            "HEAD 命中 407 应直接回退 api.github.com（不重复发 github.com GET）");

        // 3. tag API 限流且降级资产也失败时，返回 Available + PageUrl 的同时保留 RetryAfterUtc
        var resetUtc = fixedNowUtc.AddMinutes(30);
        var partialLimitHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.4.8");
                return redirect;
            }
            if (uri.AbsoluteUri == "https://api.github.com/repos/keros68/binglan/releases/tags/v0.4.8")
            {
                var limited = new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    ReasonPhrase = "rate limit exceeded"
                };
                limited.Headers.Add("X-RateLimit-Remaining", "0");
                limited.Headers.Add("X-RateLimit-Reset", resetUtc.ToUnixTimeSeconds().ToString());
                return limited;
            }
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        });
        var partialResult = UpdateService.Create(
            new Version(0, 4, 6),
            handler: partialLimitHandler,
            noRedirectHandler: partialLimitHandler,
            timeProvider: clock).CheckAsync().GetAwaiter().GetResult();
        Check(partialResult is { Status: UpdateCheckStatus.Available, Release: { Installer: null } }
            && partialResult.RetryAfterUtc == resetUtc,
            $"tag API 限流且降级失败时必须保留 RetryAfterUtc={resetUtc}，实际={partialResult.RetryAfterUtc}");
    }

    internal static void TestLeftoverCleanup()
    {
        var root = Path.Combine(Path.GetTempPath(), "BingLan-LeftoverTest-" + Guid.NewGuid().ToString("N"));
        var downloads = Path.Combine(root, "dl");
        var logs = Path.Combine(root, "logs");
        Directory.CreateDirectory(downloads);
        Directory.CreateDirectory(logs);
        try
        {
            var stranger = Path.Combine(downloads, "notes.txt");
            File.WriteAllText(stranger, "keep");
            File.WriteAllText(Path.Combine(downloads, "BingLan-Setup-0.9.7.exe"), "old");
            File.WriteAllText(Path.Combine(downloads, "BingLan-Setup-0.9.8.exe"), "new");
            var start = DateTime.UtcNow.AddHours(-10);
            for (var i = 0; i < 5; i++)
            {
                var log = Path.Combine(logs, $"update-install-{i}.log");
                File.WriteAllText(log, "log");
                File.SetLastWriteTimeUtc(log, start.AddHours(i));
            }
            File.WriteAllText(Path.Combine(logs, "startup.log"), "keep");

            var removed = UpdateLeftoverCleaner.Clean(downloads, logs);
            Check(removed == 6, "清掉 2 个安装包和 4 份较旧的安装日志");
            Check(!Directory.EnumerateFiles(downloads, "BingLan-Setup-*.exe").Any() && File.Exists(stranger),
                "安装包全部清理，其他文件不动");
            Check(Directory.EnumerateFiles(logs, "update-install-*.log").Select(Path.GetFileName).Order()
                    .SequenceEqual(["update-install-4.log"])
                && File.Exists(Path.Combine(logs, "startup.log")),
                "只保留最新 1 份安装日志，其他日志不动");
            Check(UpdateLeftoverCleaner.Clean(Path.Combine(root, "missing"), Path.Combine(root, "missing2")) == 0,
                "目录不存在时安静跳过");
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    internal static void TestVerifiedDownload()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-update-{Guid.NewGuid():N}");
        try
        {
            var trustedUrl = new Uri("https://github.com/keros68/binglan/releases/download/v0.3.0/BingLan-Setup-0.3.0.exe");
            var asset = new UpdateAsset("BingLan-Setup-0.3.0.exe", trustedUrl,
                InstallerBytes.Length, Sha256Hex(InstallerBytes));
            var service = new UpdateService(new Version(0, 2, 2), new StubHandler(_ => Bytes(InstallerBytes)));
            var path = service.DownloadAsync(asset, directory).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(path).SequenceEqual(InstallerBytes), "校验通过的安装包保存到本地");

            var tampered = new UpdateService(new Version(0, 2, 2),
                new StubHandler(_ => Bytes(Encoding.UTF8.GetBytes("installer PAYLOAD"))));
            ExpectFailure(() => tampered.DownloadAsync(asset, directory), "下载的文件校验失败");
            Check(!File.Exists(path), "校验失败的文件被删除");

            var truncated = new UpdateService(new Version(0, 2, 2),
                new StubHandler(_ => Bytes(InstallerBytes[..5])));
            ExpectFailure(() => truncated.DownloadAsync(asset, directory), "下载的文件大小与发布信息不符");

            // D8 & T1: 不可信初始 URL 与不可信最终重定向域名均被强制拒绝
            var networkCalled = 0;
            var untrustedAsset = new UpdateAsset("BingLan-Setup-0.3.0.exe",
                new Uri("https://evil.example.com/BingLan-Setup-0.3.0.exe"),
                InstallerBytes.Length, Sha256Hex(InstallerBytes));
            var rejectInitial = new UpdateService(new Version(0, 2, 2), new StubHandler(_ =>
            {
                networkCalled++;
                return Bytes(InstallerBytes);
            }));
            ExpectFailure(() => rejectInitial.DownloadAsync(untrustedAsset, directory), "下载地址不受信任");
            Check(networkCalled == 0, "不可信初始下载 URL 在发起请求前即被拒绝");

            var rejectRedirect = new UpdateService(new Version(0, 2, 2), new StubHandler(_ =>
            {
                var resp = Bytes(InstallerBytes);
                resp.RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://evil.example.com/redirect.exe");
                return resp;
            }));
            ExpectFailure(() => rejectRedirect.DownloadAsync(asset, directory), "下载地址不受信任");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    internal static void TestMirrorManifestAndDownloadFallback()
    {
        var expectedSha = Sha256Hex(InstallerBytes).ToLowerInvariant();
        var mirrorJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["schema_version"] = 1,
            ["tag_name"] = "v0.8.6",
            ["html_url"] = "https://github.com/keros68/binglan/releases/tag/v0.8.6",
            ["draft"] = false,
            ["prerelease"] = false,
            ["body"] = "来自 R2 镜像的更新说明",
            ["assets"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["name"] = "BingLan-Setup-0.8.6.exe",
                    ["size"] = InstallerBytes.Length,
                    ["digest"] = $"sha256:{expectedSha}",
                    ["browser_download_url"] = "https://dl.binglan.win/releases/v0.8.6/BingLan-Setup-0.8.6.exe",
                    ["fallback_download_url"] = "https://github.com/keros68/binglan/releases/download/v0.8.6/BingLan-Setup-0.8.6.exe"
                }
            }
        });

        // 1. 镜像清单可用时优先命中，零次访问 GitHub，并正确解析镜像主链与 GitHub 回退链
        var githubCalls = 0;
        var mirrorHitHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsoluteUri == UpdateService.MirrorLatestManifestEndpoint)
            {
                return Json(mirrorJson);
            }
            githubCalls++;
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        });
        var fromMirror = new UpdateService(new Version(0, 8, 5), mirrorHitHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(fromMirror is { Status: UpdateCheckStatus.Available, Release: { Installer: not null } }
            && fromMirror.Release!.Version == new Version(0, 8, 6)
            && fromMirror.Release.Notes == "来自 R2 镜像的更新说明"
            && fromMirror.Release.PageUrl == new Uri("https://github.com/keros68/binglan/releases/tag/v0.8.6")
            && fromMirror.Release.Installer!.DownloadUrl == new Uri("https://dl.binglan.win/releases/v0.8.6/BingLan-Setup-0.8.6.exe")
            && fromMirror.Release.Installer.FallbackDownloadUrl == new Uri("https://github.com/keros68/binglan/releases/download/v0.8.6/BingLan-Setup-0.8.6.exe")
            && githubCalls == 0,
            "镜像清单命中新版本时直接返回且零次请求 GitHub");

        var mirrorUpToDate = new UpdateService(new Version(0, 8, 6), mirrorHitHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(mirrorUpToDate.Status == UpdateCheckStatus.UpToDate && githubCalls == 0,
            "镜像清单版本不高于本机时直接判定最新且零次请求 GitHub");

        var staleMirrorHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsoluteUri == UpdateService.MirrorLatestManifestEndpoint)
            {
                return Json(mirrorJson);
            }
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.8.7");
                return redirect;
            }
            if (uri.AbsoluteUri == "https://api.github.com/repos/keros68/binglan/releases/tags/v0.8.7")
            {
                return Json(ReleaseJson("v0.8.7", assetName: "BingLan-Setup-0.8.7.exe",
                    downloadUrl: "https://github.com/keros68/binglan/releases/download/v0.8.7/BingLan-Setup-0.8.7.exe"));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var verifiedOrigin = new UpdateService(new Version(0, 8, 6), staleMirrorHandler)
            .CheckAsync(verifyMirrorUpToDateWithOrigin: true).GetAwaiter().GetResult();
        Check(verifiedOrigin is { Status: UpdateCheckStatus.Available, Release.Version.Build: 7 },
            "手动检查更新在 R2 镜像陈旧时应交叉核验 GitHub 并发现新版本");

        var unreachableOrigin = new UpdateService(new Version(0, 8, 6), mirrorHitHandler)
            .CheckAsync(verifyMirrorUpToDateWithOrigin: true).GetAwaiter().GetResult();
        Check(unreachableOrigin.Status == UpdateCheckStatus.UpToDate,
            "手动检查更新交叉核验 GitHub 不可达时应保持镜像 UpToDate 结论不误报错");

        // 2. 镜像返回未知 schema_version、超时或服务错误时，无缝回退 GitHub 链路
        var invalidSchemaJson = mirrorJson.Replace("\"schema_version\":1", "\"schema_version\":99");
        var schemaFallbackHandler = new StubHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsoluteUri == UpdateService.MirrorLatestManifestEndpoint)
            {
                return Json(invalidSchemaJson);
            }
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.8.6");
                return redirect;
            }
            if (uri.AbsoluteUri == "https://api.github.com/repos/keros68/binglan/releases/tags/v0.8.6")
            {
                return Json(ReleaseJson("v0.8.6", assetName: "BingLan-Setup-0.8.6.exe",
                    downloadUrl: "https://github.com/keros68/binglan/releases/download/v0.8.6/BingLan-Setup-0.8.6.exe"));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var schemaFallbackResult = new UpdateService(new Version(0, 8, 5), schemaFallbackHandler)
            .CheckAsync().GetAwaiter().GetResult();
        Check(schemaFallbackResult is { Status: UpdateCheckStatus.Available, Release.Version.Build: 6 },
            "镜像 schema_version 不兼容时应自动回退 GitHub 发现新版本");

        var stallingMirrorHandler = new AsyncStubHandler(async (request, ct) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsoluteUri == UpdateService.MirrorLatestManifestEndpoint)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return Json(mirrorJson);
            }
            if (request.Method == HttpMethod.Head && uri.AbsoluteUri == UpdateService.LatestReleasePageEndpoint)
            {
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://github.com/keros68/binglan/releases/tag/v0.8.6");
                return redirect;
            }
            if (uri.AbsoluteUri == "https://api.github.com/repos/keros68/binglan/releases/tags/v0.8.6")
            {
                return Json(ReleaseJson("v0.8.6", assetName: "BingLan-Setup-0.8.6.exe",
                    downloadUrl: "https://github.com/keros68/binglan/releases/download/v0.8.6/BingLan-Setup-0.8.6.exe"));
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var timeoutFallbackResult = new UpdateService(new Version(0, 8, 5), stallingMirrorHandler, TimeSpan.FromMilliseconds(900))
            .CheckAsync().GetAwaiter().GetResult();
        Check(timeoutFallbackResult is { Status: UpdateCheckStatus.Available, Release.Version.Build: 6 },
            "镜像清单子超时不耗尽总预算，应自动回退 GitHub 成功检查更新");

        // 3. 下载优先走 dl.binglan.win；主源 502 或校验失败时自动回退 GitHub 并校验；不可信重定向仍硬拒绝
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-mirror-{Guid.NewGuid():N}");
        try
        {
            var asset = fromMirror.Release!.Installer!;
            var mirrorDownloadCalls = 0;
            var githubDownloadCalls = 0;

            var directMirrorService = new UpdateService(new Version(0, 8, 5), new StubHandler(request =>
            {
                if (request.RequestUri!.Host.Equals(UpdateService.MirrorHost, StringComparison.OrdinalIgnoreCase))
                {
                    mirrorDownloadCalls++;
                    return Bytes(InstallerBytes);
                }
                githubDownloadCalls++;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));
            var directPath = directMirrorService.DownloadAsync(asset, directory).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(directPath).SequenceEqual(InstallerBytes)
                && mirrorDownloadCalls == 1 && githubDownloadCalls == 0,
                "镜像下载成功时不访问 GitHub 且通过 SHA-256 校验");

            mirrorDownloadCalls = 0;
            githubDownloadCalls = 0;
            var fallbackService = new UpdateService(new Version(0, 8, 5), new StubHandler(request =>
            {
                if (request.RequestUri!.Host.Equals(UpdateService.MirrorHost, StringComparison.OrdinalIgnoreCase))
                {
                    mirrorDownloadCalls++;
                    return new HttpResponseMessage(HttpStatusCode.BadGateway);
                }
                if (request.RequestUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                {
                    githubDownloadCalls++;
                    return Bytes(InstallerBytes);
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));
            var fallbackPath = fallbackService.DownloadAsync(asset, directory).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(fallbackPath).SequenceEqual(InstallerBytes)
                && mirrorDownloadCalls == 1 && githubDownloadCalls == 1,
                "镜像下载 502 时应自动回退 GitHub 下载并通过 SHA-256 校验");

            mirrorDownloadCalls = 0;
            githubDownloadCalls = 0;
            var tamperedMirrorService = new UpdateService(new Version(0, 8, 5), new StubHandler(request =>
            {
                if (request.RequestUri!.Host.Equals(UpdateService.MirrorHost, StringComparison.OrdinalIgnoreCase))
                {
                    mirrorDownloadCalls++;
                    return Bytes(Encoding.UTF8.GetBytes("installer PAYLOAD"));
                }
                if (request.RequestUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                {
                    githubDownloadCalls++;
                    return Bytes(InstallerBytes);
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }));
            var tamperedFallbackPath = tamperedMirrorService.DownloadAsync(asset, directory).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(tamperedFallbackPath).SequenceEqual(InstallerBytes)
                && mirrorDownloadCalls == 1 && githubDownloadCalls == 1,
                "镜像下载 SHA-256 校验失败时应自动回退 GitHub 并通过校验");

            mirrorDownloadCalls = 0;
            githubDownloadCalls = 0;
            var stallingMirrorDownload = new UpdateService(new Version(0, 8, 5), new AsyncStubHandler(async (request, ct) =>
            {
                if (request.RequestUri!.Host.Equals(UpdateService.MirrorHost, StringComparison.OrdinalIgnoreCase))
                {
                    mirrorDownloadCalls++;
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                    return Bytes(InstallerBytes);
                }
                if (request.RequestUri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
                {
                    githubDownloadCalls++;
                    return Bytes(InstallerBytes);
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }))
            {
                DownloadIdleTimeout = TimeSpan.FromMilliseconds(150)
            };
            var timeoutFallbackPath = stallingMirrorDownload.DownloadAsync(asset, directory).GetAwaiter().GetResult();
            Check(File.ReadAllBytes(timeoutFallbackPath).SequenceEqual(InstallerBytes)
                && mirrorDownloadCalls == 1 && githubDownloadCalls == 1,
                "镜像下载发生连接挂死超时且外部未取消时应自动回退 GitHub 下载成功");

            githubDownloadCalls = 0;
            var evilRedirectService = new UpdateService(new Version(0, 8, 5), new StubHandler(request =>
            {
                if (request.RequestUri!.Host.Equals(UpdateService.MirrorHost, StringComparison.OrdinalIgnoreCase))
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://evil.example.com/BingLan-Setup-0.8.6.exe");
                    return redirect;
                }
                githubDownloadCalls++;
                return Bytes(InstallerBytes);
            }));
            ExpectFailure(() => evilRedirectService.DownloadAsync(asset, directory), "下载地址不受信任");
            Check(githubDownloadCalls == 0, "镜像遭遇不可信重定向时必须硬拒绝而非静默回退");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    internal static void TestRangeDownload()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-download-{Guid.NewGuid():N}");
        var mirror = new Uri("https://dl.binglan.win/releases/v0.8.6/BingLan-Setup-0.8.6.exe");
        var github = new Uri("https://github.com/keros68/binglan/releases/download/v0.8.6/BingLan-Setup-0.8.6.exe");
        var version = new Version(0, 8, 5);
        var asset = new UpdateAsset("BingLan-Setup-0.8.6.exe", mirror, InstallerBytes.Length, Sha256Hex(InstallerBytes));
        static HttpResponseMessage Slice(byte[] bytes, int first, int last)
        {
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent(bytes, first, last - first + 1)
            };
            response.Content.Headers.ContentRange = new(first, last, bytes.Length);
            return response;
        }
        static HttpResponseMessage Cut() => new(HttpStatusCode.OK)
        {
            Content = new StreamContent(new FailingReadStream(InstallerBytes[..4]))
        };

        try
        {
            var calls = 0;
            var resume = new UpdateService(version, new StubHandler(request =>
            {
                if (++calls == 1)
                {
                    return Cut();
                }
                var range = request.Headers.Range?.Ranges.Single();
                Check(range?.From == 4 && range.To == InstallerBytes.Length - 1, "只请求中断后缺少的字节");
                if (calls == 2)
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://release-assets.githubusercontent.com/setup");
                    return redirect;
                }
                return Slice(InstallerBytes, 4, InstallerBytes.Length - 1);
            }));
            var path = resume.DownloadAsync(asset, directory).GetAwaiter().GetResult();
            Check(calls == 3 && File.ReadAllBytes(path).SequenceEqual(InstallerBytes), "可信重定向保留续传范围");

            calls = 0;
            var wrongRange = new UpdateService(version, new StubHandler(_ =>
                ++calls == 1 ? Cut() : Slice(InstallerBytes, 3, InstallerBytes.Length - 1)));
            ExpectFailure(() => wrongRange.DownloadAsync(asset, directory), "下载的文件范围与发布信息不符");
            Check(calls == 2 && !File.Exists(path), "错误范围不能拼接或残留安装包");

            foreach (var corruptPrefix in new[] { false, true })
            {
                var primaryCalls = 0;
                var backupCalls = 0;
                var switchSource = new UpdateService(version, new StubHandler(request =>
                {
                    if (request.RequestUri == mirror)
                    {
                        if (++primaryCalls > 1)
                        {
                            return new HttpResponseMessage(HttpStatusCode.BadGateway);
                        }
                        return corruptPrefix ? new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StreamContent(new FailingReadStream("oops"u8.ToArray()))
                        } : Cut();
                    }
                    Check(request.RequestUri == github, "仅按清单切换至可信备用地址");
                    if (++backupCalls == 1)
                    {
                        Check(request.Headers.Range?.Ranges.Single().From == 4, "跨源续传保留已写入的字节");
                        return Slice(InstallerBytes, 4, InstallerBytes.Length - 1);
                    }
                    Check(request.Headers.Range is null, "混合来源校验失败时不再拼接已下载的内容");
                    return Bytes(InstallerBytes);
                }));
                path = switchSource.DownloadAsync(asset with { FallbackDownloadUrl = github }, directory)
                    .GetAwaiter().GetResult();
                Check(primaryCalls == 2 && backupCalls == (corruptPrefix ? 2 : 1)
                    && File.ReadAllBytes(path).SequenceEqual(InstallerBytes), "跨源续传和损坏前缀的整包恢复均校验完整文件");
            }

            calls = 0;
            var badRedirect = new UpdateService(version, new StubHandler(request =>
            {
                Check(request.RequestUri == mirror, "不可信跳转不能通过备用源继续");
                if (++calls == 1)
                {
                    return Cut();
                }
                var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                redirect.Headers.Location = new Uri("https://untrusted.example.org/installer");
                return redirect;
            }));
            ExpectFailure(() => badRedirect.DownloadAsync(asset with { FallbackDownloadUrl = github }, directory),
                "下载地址不受信任");
            Check(calls == 2 && !File.Exists(path), "续传地址不可信时停止并清理文件");

            var stalled = new UpdateService(version, new AsyncStubHandler(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Bytes(InstallerBytes);
            }))
            {
                DownloadIdleTimeout = TimeSpan.FromMilliseconds(150)
            };
            ExpectFailure(() => stalled.DownloadAsync(asset, directory), "下载连接超时，请稍后重试");
            Check(!File.Exists(path), "单一下载源长时间无响应时应清理残留");

            var bytes = new byte[8 * 1024 * 1024 + 1];
            new Random(625).NextBytes(bytes);
            var large = asset with { Size = bytes.Length, Sha256 = Sha256Hex(bytes), FallbackDownloadUrl = github };
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            calls = 0;
            var parallel = new UpdateService(version, new AsyncStubHandler(async (request, token) =>
            {
                var range = request.Headers.Range!.Ranges.Single();
                Check(request.RequestUri == mirror, "分段成功时不访问备用源");
                if (Interlocked.Increment(ref calls) == 2)
                {
                    ready.TrySetResult();
                }
                await ready.Task.WaitAsync(TimeSpan.FromSeconds(3), token);
                return Slice(bytes, (int)range.From!.Value, (int)range.To!.Value);
            }));
            path = parallel.DownloadAsync(large, directory).GetAwaiter().GetResult();
            Check(calls == 2 && File.ReadAllBytes(path).SequenceEqual(bytes), "大安装包仅并发两段，奇数长度无遗漏");

            var fullRequests = 0;
            var noRange = new UpdateService(version, new StubHandler(request =>
            {
                Check(request.RequestUri == mirror, "不支持分段的镜像可以直接整包下载");
                if (request.Headers.Range is null)
                {
                    fullRequests++;
                }
                return Bytes(bytes);
            }));
            path = noRange.DownloadAsync(large, directory).GetAwaiter().GetResult();
            Check(fullRequests == 1 && File.ReadAllBytes(path).SequenceEqual(bytes), "忽略 Range 的整包响应不会被重复拼接");

            using var cancel = new CancellationTokenSource();
            var cancelled = new UpdateService(version, new AsyncStubHandler(async (request, token) =>
            {
                Check(request.RequestUri == mirror, "主动取消不访问 GitHub");
                cancel.Cancel();
                await Task.Delay(Timeout.Infinite, token);
                return Bytes(bytes);
            }));
            ExpectFailure(() => cancelled.DownloadAsync(large, directory, cancellationToken: cancel.Token), "下载已取消");
            Check(!File.Exists(path), "取消后清理所有已下载的片段");
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
    }

    internal static void TestStateMigration()
    {
        var temp = Path.Combine(Path.GetTempPath(), $"BingLan-update-state-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(temp);
            var store = new LocalStateStore(temp);
            File.WriteAllText(store.StatePath, """{"SchemaVersion":20}""");
            var loaded = store.Load();
            Check(loaded.SchemaVersion == AppState.CurrentSchemaVersion, "v20 状态迁移到当前版本");
            Check(loaded.Updates is { AutoCheck: true, LastCheckedAt: null }, "升级后默认每天自动检查更新");

            loaded.Updates.AutoCheck = false;
            loaded.Updates.LastCheckedAt = DateTimeOffset.Now;
            store.Save(loaded);
            var reloaded = store.Load();
            Check(!reloaded.Updates.AutoCheck && reloaded.Updates.LastCheckedAt is not null, "更新设置保存后保留");
        }
        finally
        {
            if (Directory.Exists(temp))
            {
                Directory.Delete(temp, true);
            }
        }
    }

    private static UpdateCheckResult Run(Version current, string tag) =>
        new UpdateService(current, new StubHandler(_ => Json(ReleaseJson(tag))))
            .CheckAsync().GetAwaiter().GetResult();

    private static string ReleaseJson(
        string tag,
        bool prerelease = false,
        string? digest = "",
        string assetName = "BingLan-Setup-0.3.0.exe",
        string downloadUrl = "https://github.com/keros68/binglan/releases/download/v0.3.0/BingLan-Setup-0.3.0.exe")
    {
        var asset = new Dictionary<string, object?>
        {
            ["name"] = assetName,
            ["size"] = InstallerBytes.Length,
            ["browser_download_url"] = downloadUrl
        };
        if (digest is not null)
        {
            asset["digest"] = digest.Length == 0 ? $"sha256:{Sha256Hex(InstallerBytes).ToLowerInvariant()}" : digest;
        }
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["tag_name"] = tag,
            ["html_url"] = $"https://github.com/keros68/binglan/releases/tag/{tag}",
            ["draft"] = false,
            ["prerelease"] = prerelease,
            ["body"] = "更新说明",
            ["assets"] = new[] { asset }
        });
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Bytes(byte[] bytes) =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private static void ExpectFailure(Func<Task<string>> download, string message)
    {
        try
        {
            download().GetAwaiter().GetResult();
        }
        catch (UpdateDownloadException exception)
        {
            Check(exception.Message == message, $"失败原因应为“{message}”，实际“{exception.Message}”");
            return;
        }
        throw new InvalidOperationException($"应失败：{message}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow, TimeZoneInfo localTimeZone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public override TimeZoneInfo LocalTimeZone => localTimeZone;
    }

    private sealed class AsyncStubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            respond(request, cancellationToken);
    }

    private sealed class FailingReadStream(byte[] prefix) : Stream
    {
        private bool _sentPrefix;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_sentPrefix && prefix.Length > 0)
            {
                _sentPrefix = true;
                var n = Math.Min(count, prefix.Length);
                Array.Copy(prefix, 0, buffer, offset, n);
                return n;
            }
            throw new IOException("connection reset", new System.Net.Sockets.SocketException(10054));
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_sentPrefix && prefix.Length > 0)
            {
                _sentPrefix = true;
                var n = Math.Min(buffer.Length, prefix.Length);
                prefix.AsSpan(0, n).CopyTo(buffer.Span);
                return ValueTask.FromResult(n);
            }
            throw new IOException("connection reset", new System.Net.Sockets.SocketException(10054));
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
