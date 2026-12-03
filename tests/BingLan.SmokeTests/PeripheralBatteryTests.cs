using System.Text;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.TopBar;

/// <summary>BatteryHub CLI and MyFinder cache parsing, cancellation, shared refresh cadence and stale data.</summary>
internal static class PeripheralBatteryTests
{
    private const string SampleJson = """
        [
          {"key":"kysona:373B:1085","name":"CX Wireless mouse","via":"2.4 GHz receiver","kind":"mouse","percent":85,"charging":false,"asleep":false,"connected":true},
          {"key":"bt:headset","name":"无线耳机","via":"Bluetooth","kind":"headset","percent":60,"charging":true,"asleep":true,"connected":true}
        ]
        """;

    internal static void RunAll()
    {
        TestParseAndNormalize();
        TestRejectMalformedDocuments();
        TestCadenceAndForce().GetAwaiter().GetResult();
        TestFailureBackoffAndStaleData().GetAwaiter().GetResult();
        TestSingleFlightAndCompletionCadence().GetAwaiter().GetResult();
        TestCancellationDoesNotPublish().GetAwaiter().GetResult();
        TestWaiterCancellationIsIndependent().GetAwaiter().GetResult();
        TestModuleDefaultsAndFormatting();
        TestMyFinderSchema1And2AndBom();
        TestMyFinderMalformedDevicesAndCapAndEmpty();
        TestMyFinderStalenessAndReevaluation();
        TestMyFinderShownPeripheralsAndBatteryHubRule();
        TestSnapshotServiceCadenceAndBackoff().GetAwaiter().GetResult();
    }

    private static void TestParseAndNormalize()
    {
        var now = DateTimeOffset.UnixEpoch;
        var snapshot = PeripheralBatteryService.Parse(SampleJson, now);
        Check(snapshot.Status == PeripheralBatteryStatus.Fresh && snapshot.UpdatedAt == now,
            "合法数组应使用本次采样时间生成新鲜快照");
        Check(snapshot.Devices.Count == 2 &&
            snapshot.Devices[0] == new PeripheralDevice("kysona:373B:1085", "CX Wireless mouse",
                PeripheralDeviceKind.Mouse, "2.4 GHz receiver", 85, false, false, true),
            "公开 CLI 字段应逐项映射");
        Check(snapshot.Devices[1].Charging && snapshot.Devices[1].Asleep &&
            snapshot.Devices[1].Connected && snapshot.Devices[1].Kind == PeripheralDeviceKind.Headset,
            "充电、休眠和连接状态应保留来源值");
        Check(PeripheralBatteryService.Parse("[]", now).Devices.Count == 0,
            "空数组应作为合法成功结果");
        Check(PeripheralBatterySnapshot.Empty.Status == PeripheralBatteryStatus.NoData &&
            PeripheralBatterySnapshot.NotConfigured.Status == PeripheralBatteryStatus.NotConfigured,
            "未采样与未配置应有明确独立状态");

        var normalized = PeripheralBatteryService.Parse("""
            [
              {"key":" mouse ","name":" 鼠标 ","kind":" MOUSE ","via":" USB ","percent":101,"charging":"true","connected":true},
              {"key":"mouse","percent":30},
              {"key":"unknown","name":false,"kind":"future-kind","percent":null,"connected":1},
              {"key":"zero","percent":0},
              {"key":"full","percent":100},
              {"key":"negative","percent":-2},
              {"key":"missing"},
              {"key":"text","percent":"40"},
              {"key":"fraction","percent":50.5},
              {"key":"","name":"没有稳定标识"},
              {"name":"缺少标识"},
              {"key":42}
            ]
            """, now);
        Check(normalized.Devices.Count == 8, "空标识、错误类型标识和重复标识应被跳过");
        var first = normalized.Devices[0];
        Check(first.Key == "mouse" && first.Name == "鼠标" && first.Via == "USB" &&
            first.Kind == PeripheralDeviceKind.Mouse && first.Percent == -1 && !first.Charging,
            "文本应清洗，错误字段不能伪造有效百分比或布尔值");
        var unknown = normalized.Devices.Single(device => device.Key == "unknown");
        Check(unknown.Kind == PeripheralDeviceKind.Other && unknown.Name == "未命名设备" &&
            !unknown.Connected && unknown.Percent == -1,
            "未来种类、无名称和未知电量应使用明确回退");
        Check(normalized.Devices.Single(device => device.Key == "zero").Percent == 0 &&
            normalized.Devices.Single(device => device.Key == "full").Percent == 100,
            "0% 与 100% 都是有效值");
        Check(normalized.Devices.Where(device => device.Key is "negative" or "missing" or "text" or "fraction")
            .All(device => device.Percent == -1), "未知电量统一保留为 -1");
    }

    private static void TestRejectMalformedDocuments()
    {
        foreach (var json in new[] { "", "{", "null", "true", "42", "{}", """{"devices":[]}""", "[null]", "[3]" })
        {
            try
            {
                PeripheralBatteryService.Parse(json, DateTimeOffset.UnixEpoch);
            }
            catch (JsonException)
            {
                continue;
            }
            throw new InvalidOperationException("错误的 CLI 根结构或数组成员应被拒绝：" + json);
        }
    }

    private static async Task TestCadenceAndForce()
    {
        var time = new ManualTimeProvider();
        var calls = 0;
        var service = new PeripheralBatteryService(_ =>
        {
            calls++;
            return Task.FromResult<string?>(SampleJson);
        }, time);
        Check(service.IsAutomaticRefreshDue() && service.IsAutomaticRefreshDue(),
            "到期检查不应消费首次刷新机会");
        var fresh = await service.RefreshAsync();
        Check(calls == 1 && !service.IsAutomaticRefreshDue(), "首次成功后应进入刷新间隔");
        time.Advance(TimeSpan.FromSeconds(59));
        Check(ReferenceEquals(await service.RefreshAsync(), fresh) && calls == 1,
            "60 秒内重复请求应复用快照");
        time.Advance(TimeSpan.FromSeconds(1));
        Check(service.IsAutomaticRefreshDue(), "成功完成 60 秒后应允许自动刷新");
        await service.RefreshAsync();
        Check(calls == 2, "到期应重新读取来源");
        await service.RefreshAsync(force: true);
        Check(calls == 3 && !service.IsAutomaticRefreshDue(), "手动刷新可绕过本轮间隔");
        await service.RefreshAsync();
        Check(calls == 3, "手动刷新不能遗留下一轮放行标志");
    }

    private static async Task TestFailureBackoffAndStaleData()
    {
        var time = new ManualTimeProvider();
        string? json = null;
        var calls = 0;
        var service = new PeripheralBatteryService(_ =>
        {
            calls++;
            return Task.FromResult(json);
        }, time);
        foreach (var delay in new[] { 15, 30, 60, 60, 60 })
        {
            var unavailable = await service.RefreshAsync();
            Check(unavailable.Status == PeripheralBatteryStatus.SourceUnavailable &&
                unavailable.UpdatedAt is null && unavailable.Devices.Count == 0,
                "首次成功前失败应标为来源不可用");
            var previousCalls = calls;
            time.Advance(TimeSpan.FromSeconds(delay - 1));
            await service.RefreshAsync();
            Check(calls == previousCalls && !service.IsAutomaticRefreshDue(),
                "连续失败应遵守有上限的退避间隔");
            time.Advance(TimeSpan.FromSeconds(1));
            Check(service.IsAutomaticRefreshDue(), "退避结束后应允许再试");
        }

        json = SampleJson;
        var fresh = await service.RefreshAsync();
        var lastUpdated = fresh.UpdatedAt;
        json = """{"devices":[]}""";
        time.Advance(PeripheralBatteryService.SuccessRefreshInterval);
        var stale = await service.RefreshAsync();
        Check(stale.Status == PeripheralBatteryStatus.Stale &&
            stale.UpdatedAt == lastUpdated && ReferenceEquals(stale.Devices, fresh.Devices) &&
            !string.IsNullOrWhiteSpace(stale.ErrorMessage),
            "失败应保留最后成功读数与采样时间，并明确标记过期");
        json = "[]";
        time.Advance(PeripheralBatteryService.BaseRetryDelay);
        var recovered = await service.RefreshAsync();
        Check(recovered.Status == PeripheralBatteryStatus.Fresh && recovered.Devices.Count == 0 &&
            recovered.ErrorMessage is null && recovered.UpdatedAt > lastUpdated,
            "恢复后空数组应替换旧设备并清除错误状态");

        var throwing = new PeripheralBatteryService(_ => throw new IOException("读取失败"), time);
        Check((await throwing.RefreshAsync()).Status == PeripheralBatteryStatus.SourceUnavailable,
            "来源抛出异常应安静降级");
    }

    private static async Task TestSingleFlightAndCompletionCadence()
    {
        var time = new ManualTimeProvider();
        var output = NewOutput();
        var calls = 0;
        var service = new PeripheralBatteryService(_ =>
        {
            Interlocked.Increment(ref calls);
            return output.Task;
        }, time);
        var first = service.RefreshAsync();
        var joined = Enumerable.Range(0, 12).Select(_ => service.RefreshAsync(force: true)).ToArray();
        Check(calls == 1 && !service.IsAutomaticRefreshDue(), "并发自动与强制请求只能产生一次实际读取");
        time.Advance(TimeSpan.FromSeconds(90));
        output.SetResult(SampleJson);
        var snapshot = await first;
        await Task.WhenAll(joined);
        Check(joined.All(task => ReferenceEquals(task.Result, snapshot)),
            "并发请求应共享同一次读取结果");
        Check(snapshot.UpdatedAt == time.GetUtcNow(), "采样时间应记录读取完成时间");
        time.Advance(TimeSpan.FromSeconds(59));
        await service.RefreshAsync();
        Check(calls == 1, "较慢读取完成后仍应完整等待 60 秒");
        time.Advance(TimeSpan.FromSeconds(1));
        output = NewOutput();
        var next = service.RefreshAsync();
        Check(calls == 2, "间隔应从实际读取完成后计算");
        output.SetResult("[]");
        await next;
        Check(!service.IsAutomaticRefreshDue(), "并发强制请求不能排队追加另一轮读取");
    }

    private static async Task TestCancellationDoesNotPublish()
    {
        foreach (var failLate in new[] { false, true })
        {
            var time = new ManualTimeProvider();
            var output = NewOutput();
            var calls = 0;
            var service = new PeripheralBatteryService(_ =>
            {
                calls++;
                return calls == 1 ? Task.FromResult<string?>(SampleJson) : output.Task;
            }, time);
            var before = await service.RefreshAsync();
            using var cancellation = new CancellationTokenSource();
            var pending = service.RefreshAsync(force: true, cancellation.Token);
            cancellation.Cancel();
            time.Advance(PeripheralBatteryService.SuccessRefreshInterval);
            Check(!pending.IsCompleted && !service.IsAutomaticRefreshDue(),
                "取消后应等来源退出，再释放单次读取名额");
            Check(ReferenceEquals(service.GetSnapshot(), before), "取消不能发布中间状态");
            if (failLate)
            {
                output.SetException(new IOException("取消后迟到失败"));
            }
            else
            {
                output.SetResult("[]");
            }
            await ExpectCanceled(pending.WaitAsync(TimeSpan.FromSeconds(3)));
            Check(service.IsAutomaticRefreshDue(),
                "忽略取消的来源结束后应释放单次读取");
            Check(ReferenceEquals(service.GetSnapshot(), before),
                "取消后的迟到成功或失败均不能覆盖已有快照或发布过期状态");
        }

        var callsBeforeCancellation = 0;
        var canceledService = new PeripheralBatteryService(_ =>
        {
            callsBeforeCancellation++;
            return Task.FromResult<string?>(SampleJson);
        });
        using var alreadyCanceled = new CancellationTokenSource();
        alreadyCanceled.Cancel();
        try
        {
            await canceledService.RefreshAsync(cancellationToken: alreadyCanceled.Token);
            throw new InvalidOperationException("已取消请求应抛出取消异常");
        }
        catch (OperationCanceledException)
        {
            Check(callsBeforeCancellation == 0, "已取消请求不应读取来源");
        }
    }

    private static async Task TestWaiterCancellationIsIndependent()
    {
        var output = NewOutput();
        var service = new PeripheralBatteryService(_ => output.Task);
        var first = service.RefreshAsync();
        using var cancellation = new CancellationTokenSource();
        var waiter = service.RefreshAsync(force: true, cancellation.Token);
        cancellation.Cancel();
        await ExpectCanceled(waiter);
        Check(!first.IsCompleted, "取消等待者不能取消已有读取");
        output.SetResult(SampleJson);
        Check((await first).Status == PeripheralBatteryStatus.Fresh,
            "等待者取消后，发起者仍应发布成功快照");
    }

    private static void TestModuleDefaultsAndFormatting()
    {
        var state = new TopBarState();
        Check(!TopBarRules.IsModuleOn(state.Modules, TopBarModuleKind.PeripheralBattery),
            "外设电量模块默认关闭");
        TopBarRules.SetModule(state.Modules, TopBarModuleKind.PeripheralBattery, true);
        Check(TopBarRules.IsModuleOn(state.Modules, TopBarModuleKind.PeripheralBattery),
            "用户可开启外设电量模块");
        Check(TopBarRules.ResolveOrder(state).Right.Contains(TopBarModuleKind.PeripheralBattery),
            "启用模块后可直接在顶栏右侧显示");
        var (left, right) = TopBarRules.NormalizeOrder(
            [TopBarModuleKind.TodoSummary], [TopBarModuleKind.PeripheralBattery, TopBarModuleKind.Clock]);
        Check(right.Contains(TopBarModuleKind.PeripheralBattery) && left.Contains(TopBarModuleKind.TodoSummary),
            "用户调整后的顺序应保留");
        var snapshot = PeripheralBatteryService.Parse(SampleJson, DateTimeOffset.UnixEpoch);
        Check(TopBarModuleRules.ShownPeripherals(snapshot)
            .Select(device => TopBarModuleRules.FormatPeripheralPercent(device.Percent)).SequenceEqual(["85%", "60%"]),
            "顶栏应显示各已连接设备的电量");
        Check(TopBarModuleRules.FormatPeripheralBatteryTooltip(snapshot).Contains("休眠"),
            "详情应保留来源的休眠状态");
        var unknown = PeripheralBatteryService.Parse(
            """[{"key":"unknown","name":"未知电量","connected":true}]""", DateTimeOffset.UnixEpoch);
        Check(TopBarModuleRules.FormatPeripheralPercent(TopBarModuleRules.ShownPeripherals(unknown).Single().Percent) == "—",
            "已连接但电量未知的设备应保留并显示 —");
    }

    private static void TestMyFinderSchema1And2AndBom()
    {
        var now = new DateTimeOffset(2026, 6, 6, 12, 20, 0, TimeSpan.Zero);
        var fileWrite = now - TimeSpan.FromMinutes(2);

        // Schema 1 with UTF-8 BOM
        var schema1Json = """
            {
              "schema": 1,
              "devices": [
                {
                  "id": "device-0123456789abcdef01234567",
                  "name": "Logitech GPW",
                  "kind": "mouse",
                  "percent": 82,
                  "charging": true,
                  "online": true,
                  "approximate": false,
                  "transport": "2.4G",
                  "confirmedAtUtc": "2026-06-06T12:15:00Z"
                }
              ]
            }
            """;
        var schema1Bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(schema1Json)).ToArray();
        var s1 = MyFinderCacheParser.Parse(schema1Bytes, fileWrite, now);
        Check(s1.Status == PeripheralBatteryStatus.Fresh && s1.IsCachedSource && s1.ErrorMessage is null,
            "带 BOM 的 schema 1 缓存应成功解析为新鲜快照");
        Check(s1.UpdatedAt == new DateTimeOffset(2026, 6, 6, 12, 15, 0, TimeSpan.Zero),
            "快照时间应优先采用设备 confirmedAtUtc");
        var d1 = s1.Devices.Single();
        Check(d1.Key == "device-0123456789abcdef01234567" && d1.Name == "Logitech GPW"
            && d1.Kind == PeripheralDeviceKind.Mouse && d1.Via == "2.4G" && d1.Percent == 82
            && d1.IsCachedReading && !d1.IsApproximate && !d1.Connected && !d1.Charging && !d1.Asleep,
            "MyFinder 磁盘缓存设备应标记为缓存读数且不伪造实时连接/充电状态");

        // Schema 2 with nested dpi/health objects, approximate flag, alternate kinds, and fallback timestamps
        var schema2Json = """
            {
              "schema": 2,
              "complete": true,
              "checkedAtUtc": "2026-06-06T12:18:00Z",
              "health": [{"provider": "logitech", "state": "ok"}],
              "devices": [
                {
                  "id": "device-aaaaaaaaaaaaaaaaaaaaaaaa",
                  "name": "ATK X1",
                  "kind": "mouse",
                  "percent": 65,
                  "approximate": true,
                  "transport": "2.4G",
                  "dpi": {"supported": true, "current": 1600, "stages": [800, 1600]},
                  "confirmedAtUtc": "2026-06-06T12:10:00Z"
                },
                {
                  "id": "device-bbbbbbbbbbbbbbbbbbbbbbbb",
                  "name": "无线手柄",
                  "kind": "controller",
                  "percent": 0,
                  "updatedAtUtc": "2026-06-06T12:12:00Z"
                },
                {
                  "id": "device-cccccccccccccccccccccccc",
                  "name": "未知外设",
                  "kind": "stylus",
                  "percent": 100,
                  "timestamp": "2026-06-06T12:14:00Z"
                },
                {
                  "id": "device-dddddddddddddddddddddddd",
                  "name": "蓝牙耳麦",
                  "kind": "headphone",
                  "percent": null
                }
              ]
            }
            """;
        var s2 = MyFinderCacheParser.Parse(Encoding.UTF8.GetBytes(schema2Json), fileWrite, now);
        Check(s2.Status == PeripheralBatteryStatus.Fresh && s2.Devices.Count == 4,
            "schema 2 含嵌套字段的缓存应单遍完整解析");
        Check(s2.Devices[0].IsApproximate && TopBarModuleRules.FormatPeripheralPercent(s2.Devices[0].Percent, s2.Devices[0].IsApproximate) == "约65%",
            "approximate 标志应保留并支持格式化为约值");
        Check(s2.Devices[1].Kind == PeripheralDeviceKind.Gamepad && s2.Devices[1].Percent == 0,
            "controller 应映射为 Gamepad 且 0% 有效");
        Check(s2.Devices[2].Kind == PeripheralDeviceKind.Other && s2.Devices[2].Percent == 100,
            "未知 kind 应映射为 Other 且 100% 有效");
        Check(s2.Devices[3].Kind == PeripheralDeviceKind.Headset && s2.Devices[3].Percent == -1,
            "headphone 应映射为 Headset 且缺失电量保留为 -1");
        Check(s2.UpdatedAt == new DateTimeOffset(2026, 6, 6, 12, 18, 0, TimeSpan.Zero),
            "无独立时间戳的设备回退到顶层 checkedAtUtc 后应参与快照最新时间");
    }

    private static void TestMyFinderMalformedDevicesAndCapAndEmpty()
    {
        var now = new DateTimeOffset(2026, 6, 6, 12, 20, 0, TimeSpan.Zero);
        var fileWrite = now - TimeSpan.FromMinutes(1);

        // Malformed single device entries should be skipped without failing the whole file
        var mixedJson = """
            {
              "schema": 2,
              "devices": [
                null,
                42,
                "bad",
                [],
                {"name": "缺少ID", "percent": 50},
                {"id": "", "name": "空ID", "percent": 50},
                {"id": 123, "name": "数字ID", "percent": 50},
                {"id": "ok-1", "name": "正常鼠标", "kind": "mouse", "percent": 77, "confirmedAtUtc": "2026-06-06T12:15:00Z"},
                {"id": "ok-1", "name": "重复ID应忽略", "percent": 10},
                {"id": "ok-bounds", "name": 999, "kind": 123, "percent": 150, "approximate": "true", "confirmedAtUtc": "2026-06-06T12:15:00Z"},
                {"id": "ok-neg", "name": "负电量", "percent": -5, "confirmedAtUtc": "2026-06-06T12:15:00Z"}
              ]
            }
            """;
        var mixed = MyFinderCacheParser.Parse(Encoding.UTF8.GetBytes(mixedJson), fileWrite, now);
        Check(mixed.Status == PeripheralBatteryStatus.Fresh && mixed.Devices.Count == 3,
            "单个畸形设备条目应被跳过而不令整份缓存解析失败");
        Check(mixed.Devices[0].Key == "ok-1" && mixed.Devices[0].Percent == 77,
            "重复 id 应保留首个有效条目");
        Check(mixed.Devices[1].Name == "未命名设备" && mixed.Devices[1].Kind == PeripheralDeviceKind.Other
            && mixed.Devices[1].Percent == -1 && !mixed.Devices[1].IsApproximate,
            "超界电量与错误类型字段不得伪造有效值");
        Check(mixed.Devices[2].Percent == -1, "负数电量应归一化为未知 (-1)");

        // 64-device cap + trailing root property still parsed
        var sb = new StringBuilder();
        sb.Append("""{"devices":[""");
        for (var i = 0; i < 72; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($$"""{"id":"dev-{{i}}","name":"Dev {{i}}","kind":"mouse","percent":{{i % 101}},"confirmedAtUtc":"2026-06-06T12:15:00Z"}""");
        }
        sb.Append("""],"schema":2}""");
        var capped = MyFinderCacheParser.Parse(Encoding.UTF8.GetBytes(sb.ToString()), fileWrite, now);
        Check(capped.Devices.Count == MyFinderCacheParser.MaxDeviceCount
            && capped.Devices[0].Key == "dev-0"
            && capped.Devices[63].Key == "dev-63",
            "设备数量应严格限制为最多 64 台且不影响后续根字段解析");

        // Valid empty device list clears devices
        var empty = MyFinderCacheParser.Parse(
            Encoding.UTF8.GetBytes("""{"schema":2,"devices":[]}"""), fileWrite, now);
        Check(empty.Status == PeripheralBatteryStatus.Fresh && empty.Devices.Count == 0
            && empty.IsCachedSource && empty.UpdatedAt == fileWrite,
            "合法空设备列表应返回空集合而非报错");

        // Rejected invalid roots / schemas / errors / oversized payload
        foreach (var bad in new[]
        {
            "",
            "[]",
            "{}",
            """{"schema":3,"devices":[]}""",
            """{"schema":"2","devices":[]}""",
            """{"schema":2,"error":"worker_failed","devices":[]}""",
            """{"schema":2,"devices":null}""",
            """{"schema":2,"devices":["""
        })
        {
            try
            {
                MyFinderCacheParser.Parse(Encoding.UTF8.GetBytes(bad), fileWrite, now);
            }
            catch (JsonException)
            {
                continue;
            }
            throw new InvalidOperationException("非法 MyFinder 缓存应被拒绝：" + bad);
        }

        var oversized = new byte[MyFinderCacheParser.MaxCacheBytes + 1];
        oversized.AsSpan().Fill((byte)' ');
        try
        {
            MyFinderCacheParser.Parse(oversized, fileWrite, now);
            throw new InvalidOperationException("超过 128 KiB 的缓存应被拒绝");
        }
        catch (JsonException)
        {
        }
    }

    private static void TestMyFinderStalenessAndReevaluation()
    {
        var baseTime = new DateTimeOffset(2026, 6, 6, 12, 0, 0, TimeSpan.Zero);

        // 1) confirmedAtUtc older than 30m must be Stale EVEN IF fileLastWriteUtc is fresh!
        var oldConfirmedJson = """
            {
              "schema": 1,
              "devices": [
                {"id": "mouse-old", "name": "旧鼠标", "kind": "mouse", "percent": 50, "confirmedAtUtc": "2026-06-06T12:00:00Z"}
              ]
            }
            """;
        var now45 = baseTime + TimeSpan.FromMinutes(45);
        var freshFileWrite = now45 - TimeSpan.FromMinutes(1);
        var staleByConfirmed = MyFinderCacheParser.Parse(
            Encoding.UTF8.GetBytes(oldConfirmedJson), freshFileWrite, now45);
        Check(staleByConfirmed.Status == PeripheralBatteryStatus.Stale
            && staleByConfirmed.UpdatedAt == baseTime
            && staleByConfirmed.ErrorMessage == MyFinderCacheParser.StaleCacheErrorMessage
            && staleByConfirmed.Devices.Single().Asleep,
            "confirmedAtUtc 超过 30 分钟时即使文件写入时间较新也应判为过期");

        // 2) Fallback to fileLastWriteUtc (NEVER nowUtc) when timestamps are absent
        var noTsJson = """{"schema":1,"devices":[{"id":"kb-1","name":"键盘","kind":"keyboard","percent":90}]}""";
        var staleByFile = MyFinderCacheParser.Parse(
            Encoding.UTF8.GetBytes(noTsJson), baseTime, baseTime + TimeSpan.FromMinutes(31));
        Check(staleByFile.Status == PeripheralBatteryStatus.Stale
            && staleByFile.UpdatedAt == baseTime
            && staleByFile.ErrorMessage == MyFinderCacheParser.StaleCacheErrorMessage,
            "缺少 confirmedAtUtc 时应回退到 fileLastWriteUtc 判定过期，绝不能使用 nowUtc");

        var freshByFile = MyFinderCacheParser.Parse(
            Encoding.UTF8.GetBytes(noTsJson), baseTime, baseTime + TimeSpan.FromMinutes(30));
        Check(freshByFile.Status == PeripheralBatteryStatus.Fresh
            && freshByFile.UpdatedAt == baseTime
            && freshByFile.ErrorMessage is null,
            "恰好 30 分钟内应仍为有效新鲜快照");

        // 3) Fast-path cache re-evaluation transitions Fresh -> Stale as nowUtc advances without re-parsing
        var parsedCache = MyFinderCacheParser.ParseCache(
            Encoding.UTF8.GetBytes(oldConfirmedJson), baseTime);
        var at20 = parsedCache.ToSnapshot(baseTime + TimeSpan.FromMinutes(20));
        var at31 = parsedCache.ToSnapshot(baseTime + TimeSpan.FromMinutes(31));
        Check(at20.Status == PeripheralBatteryStatus.Fresh && TopBarModuleRules.ShownPeripherals(at20).Count == 1,
            "20 分钟内缓存重评应保持新鲜并可展示");
        Check(at31.Status == PeripheralBatteryStatus.Stale
            && at31.ErrorMessage == MyFinderCacheParser.StaleCacheErrorMessage
            && TopBarModuleRules.ShownPeripherals(at31).Count == 0,
            "超过 30 分钟后快速路径重评应转为过期并从顶栏隐藏");
    }

    private static void TestMyFinderShownPeripheralsAndBatteryHubRule()
    {
        var now = new DateTimeOffset(2026, 6, 6, 12, 30, 0, TimeSpan.Zero);

        // BatteryHub: strictly Connected-only (unchanged)
        var hubSnapshot = PeripheralBatteryService.Parse("""
            [
              {"key":"hub-on","name":"已连接鼠标","kind":"mouse","percent":80,"connected":true},
              {"key":"hub-off","name":"已断开键盘","kind":"keyboard","percent":70,"connected":false}
            ]
            """, now);
        var hubShown = TopBarModuleRules.ShownPeripherals(hubSnapshot);
        Check(hubShown.Count == 1 && hubShown[0].Key == "hub-on",
            "BatteryHub 来源必须严格保持仅展示 Connected 设备");
        Check(TopBarModuleRules.PeripheralConnectionLabel(hubSnapshot.Devices[1]) == "已断开",
            "BatteryHub 断开设备标签应保持已断开");

        // MyFinder cache: recent cached readings shown even with Connected=false, expired ones filtered out
        var myFinderJson = """
            {
              "schema": 2,
              "devices": [
                {"id":"mf-recent","name":"近期鼠标","kind":"mouse","percent":66,"online":false,"confirmedAtUtc":"2026-06-06T12:20:00Z"},
                {"id":"mf-old","name":"两天前耳机","kind":"headset","percent":40,"online":false,"confirmedAtUtc":"2026-06-04T12:00:00Z"}
              ]
            }
            """;
        var mfSnapshot = MyFinderCacheParser.Parse(Encoding.UTF8.GetBytes(myFinderJson), now, now);
        Check(mfSnapshot.Status == PeripheralBatteryStatus.Fresh && mfSnapshot.Devices.Count == 2,
            "含至少一台近期设备的 MyFinder 缓存应为新鲜快照");
        var mfShown = TopBarModuleRules.ShownPeripherals(mfSnapshot);
        Check(mfShown.Count == 1 && mfShown[0].Key == "mf-recent" && !mfShown[0].Connected && mfShown[0].IsCachedReading,
            "ShownPeripherals 应展示近期有效的 MyFinder 缓存读数并过滤单台过期读数");
        Check(TopBarModuleRules.PeripheralConnectionLabel(mfSnapshot.Devices[0]) == "缓存读数"
            && TopBarModuleRules.PeripheralConnectionLabel(mfSnapshot.Devices[1]) == "缓存已过期",
            "MyFinder 缓存设备应使用明确的缓存状态标签");
        var tooltip = TopBarModuleRules.FormatPeripheralBatteryTooltip(mfSnapshot);
        Check(tooltip.Contains("MyFinder 缓存") && tooltip.Contains("缓存读数") && tooltip.Contains("缓存已过期"),
            "MyFinder 缓存提示文本应清晰区分缓存状态");
    }

    private static async Task TestSnapshotServiceCadenceAndBackoff()
    {
        var time = new ManualTimeProvider();
        var baseTime = time.GetUtcNow();
        var calls = 0;
        PeripheralBatterySnapshot? next = new(
            PeripheralBatteryStatus.SourceUnavailable,
            Array.Empty<PeripheralDevice>(),
            null,
            ErrorMessage: "未找到 MyFinder 电量缓存文件，请确认 MyFinder 正在运行",
            IsCachedSource: true);

        var service = PeripheralBatteryService.Create(_ =>
        {
            calls++;
            return Task.FromResult<PeripheralBatterySnapshot?>(next);
        }, time);

        var unavailable = await service.RefreshAsync();
        Check(calls == 1 && unavailable.Status == PeripheralBatteryStatus.SourceUnavailable
            && unavailable.IsCachedSource && unavailable.ErrorMessage!.Contains("MyFinder"),
            "快照提供方返回 SourceUnavailable 时应保留错误提示并进入退避");
        time.Advance(TimeSpan.FromSeconds(14));
        await service.RefreshAsync();
        Check(calls == 1, "15 秒首次退避期内不应重复读取");
        time.Advance(TimeSpan.FromSeconds(1));

        var freshDevices = new[]
        {
            new PeripheralDevice("mf-1", "鼠标", PeripheralDeviceKind.Mouse, "2.4G", 88, false, false, false, IsCachedReading: true)
        };
        next = new PeripheralBatterySnapshot(
            PeripheralBatteryStatus.Fresh, freshDevices, baseTime, IsCachedSource: true);
        var fresh = await service.RefreshAsync();
        Check(calls == 2 && fresh.Status == PeripheralBatteryStatus.Fresh && fresh.Devices.Count == 1,
            "退避结束后恢复成功应发布新鲜快照");

        time.Advance(TimeSpan.FromSeconds(59));
        await service.RefreshAsync();
        Check(calls == 2, "快照服务应共享 60 秒刷新间隔");
        time.Advance(TimeSpan.FromSeconds(1));

        // Valid empty device list clears previous devices
        next = new PeripheralBatterySnapshot(
            PeripheralBatteryStatus.Fresh, Array.Empty<PeripheralDevice>(), time.GetUtcNow(), IsCachedSource: true);
        var cleared = await service.RefreshAsync();
        Check(calls == 3 && cleared.Status == PeripheralBatteryStatus.Fresh && cleared.Devices.Count == 0,
            "合法空列表快照应清空旧设备");

        // First-read JsonException / IOException on a cached source must preserve IsCachedSource=true
        // and never misreport as "BatteryHub 暂不可用".
        var failingCachedService = PeripheralBatteryService.Create(
            _ => Task.FromException<PeripheralBatterySnapshot?>(new JsonException("corrupt")),
            time,
            isCachedSource: true);
        var failedFirst = await failingCachedService.RefreshAsync();
        var failedTooltip = TopBarModuleRules.FormatPeripheralBatteryTooltip(failedFirst);
        Check(failedFirst.Status == PeripheralBatteryStatus.SourceUnavailable
            && failedFirst.IsCachedSource
            && !failedTooltip.Contains("BatteryHub", StringComparison.OrdinalIgnoreCase),
            $"MyFinder 首次读取异常应保留缓存来源身份且不得误报为 BatteryHub，实际：{failedTooltip}");
    }

    private static TaskCompletionSource<string?> NewOutput() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static async Task ExpectCanceled(Task task)
    {
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        throw new InvalidOperationException("外设电量请求应被取消");
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks = DateTimeOffset.UnixEpoch.UtcTicks;
        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        public void Advance(TimeSpan duration) => Interlocked.Add(ref _ticks, duration.Ticks);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("外设电量测试失败：" + message);
        }
    }
}
