using System.Text;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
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
        TestClassificationRulesBugFixesAndKinds();
        TestBluetoothAddressContextAndGrouping();
        TestNameCleaningTruncationConnectionAndGrouping();
        TestPeripheralBatteryFitScaleAndComponentDefaults();
        TestWindowsNativeSourceAndServiceBehavior().GetAwaiter().GetResult();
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

    private static void TestClassificationRulesBugFixesAndKinds()
    {
        // Bug (a): "microphone" / "speakerphone" / "megaphone" contain "phone" substring -> MUST NOT be Phone.
        foreach (var micName in new[]
        {
            "Blue Yeti USB Microphone",
            "Wireless Microphone",
            "Rode NT-USB Microphone",
            "Jabra Speak Speakerphone",
            "Conference Megaphone"
        })
        {
            var kind = PeripheralBatteryClassificationRules.ClassifyKind(micName, "AudioEndpoint");
            Check(kind == PeripheralDeviceKind.Other,
                $"麦克风/免提音箱不能被 phone 子串误判为手机：{micName} => {kind}");
        }

        // Valid phone names still match Phone cleanly.
        foreach (var phoneName in new[]
        {
            "My Phone",
            "Pixel Phone 9",
            "iPhone 16 Pro",
            "Galaxy Smartphone",
            "华为手机"
        })
        {
            var kind = PeripheralBatteryClassificationRules.ClassifyKind(phoneName, "Bluetooth");
            Check(kind == PeripheralDeviceKind.Phone,
                $"真实手机设备应识别为 Phone：{phoneName} => {kind}");
        }

        // Bug (b): Generic "audio" MUST NOT classify USB DACs / soundcards as Headset.
        foreach (var audioName in new[]
        {
            "Focusrite Scarlett 2i2 USB Audio",
            "FiiO K7 USB Audio DAC",
            "Realtek USB Audio",
            "USB Audio Device",
            "High Definition Audio"
        })
        {
            var kind = PeripheralBatteryClassificationRules.ClassifyKind(audioName, "MEDIA");
            Check(kind == PeripheralDeviceKind.Other,
                $"通用 Audio/USB DAC 不应被误判为耳机：{audioName} => {kind}");
        }

        // Real headsets/earbuds (including headset+microphone combos) match Headset.
        foreach (var headsetName in new[]
        {
            "Sony WH-1000XM5 Headphones",
            "AirPods Pro",
            "Redmi AirDots 3",
            "Huawei FreeBuds 5",
            "Samsung Galaxy Buds2",
            "HyperX Cloud II Headset Microphone",
            "降噪耳机",
            "蓝牙耳塞",
            "游戏耳麦"
        })
        {
            var kind = PeripheralBatteryClassificationRules.ClassifyKind(headsetName, "AudioEndpoint");
            Check(kind == PeripheralDeviceKind.Headset,
                $"真实耳机/耳塞应识别为 Headset：{headsetName} => {kind}");
        }

        Check(PeripheralBatteryClassificationRules.ClassifyKind("HID-compliant mouse", "HIDClass") == PeripheralDeviceKind.Mouse,
            "HID 鼠标应识别为 Mouse");
        Check(PeripheralBatteryClassificationRules.ClassifyKind("BT_Mouse_01", null) == PeripheralDeviceKind.Mouse,
            "下划线分隔的鼠标名称应识别为 Mouse");
        Check(PeripheralBatteryClassificationRules.ClassifyKind("罗技无线鼠标", null) == PeripheralDeviceKind.Mouse,
            "中文鼠标名应识别为 Mouse");
        Check(PeripheralBatteryClassificationRules.ClassifyKind("Keychron K2 Keyboard", null) == PeripheralDeviceKind.Keyboard,
            "英文键盘名应识别为 Keyboard");
        Check(PeripheralBatteryClassificationRules.ClassifyKind("机械键盘", null) == PeripheralDeviceKind.Keyboard,
            "中文键盘名应识别为 Keyboard");
        Check(PeripheralBatteryClassificationRules.ClassifyKind("Xbox Wireless Controller", null) == PeripheralDeviceKind.Gamepad,
            "手柄控制器应识别为 Gamepad");
        Check(PeripheralBatteryClassificationRules.ClassifyKind("DualSense Gamepad", null) == PeripheralDeviceKind.Gamepad,
            "Gamepad 应识别为 Gamepad");
        Check(PeripheralBatteryClassificationRules.ClassifyKind("无线手柄", null) == PeripheralDeviceKind.Gamepad,
            "中文手柄应识别为 Gamepad");
    }

    private static void TestBluetoothAddressContextAndGrouping()
    {
        // Bug (c): 12-hex USB serial numbers and non-BT paths must NEVER be extracted as Bluetooth MACs.
        foreach (var nonBtId in new[]
        {
            @"USB\VID_046D&PID_C539\001122334455",
            @"USB\VID_1234&PID_5678\DEV_AABBCCDDEEFF",
            @"HID\VID_046D&PID_C539\7&001122334455&0&0000",
            @"HID\VID_046D&PID_C539&MI_01\8&112233445566&0&0000",
            @"PCI\VEN_8086&DEV_AABBCCDDEEFF\3&1234&0",
            @"SWD\MMDEVAPI\{0.0.0.00000000}.{AABBCCDDEEFF}",
            @"BTHLE\DEV_000000000000\7&1234&0&000000000000"
        })
        {
            Check(PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(nonBtId) is null,
                $"非蓝牙设备或全零地址不应提取蓝牙 MAC：{nonBtId}");
        }

        // Valid Bluetooth device instance IDs & Bluetooth HID registry hardware IDs extract lowercase 12-hex MAC.
        Check(PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(
                @"BTHENUM\DEV_AABBCCDDEEFF\8&1234&0&BLUETOOTHDEVICE_AABBCCDDEEFF") == "aabbccddeeff",
            "BTHENUM\\DEV_ 应提取蓝牙 MAC");
        Check(PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(
                @"BTHENUM\{0000111e-0000-1000-8000-00805f9b34fb}_VID&000205ac_PID&200e\7&1234&0&112233445566_C00000000") == "112233445566",
            "BTHENUM 服务节点应提取设备 MAC 且不误匹配 GUID 尾部");
        Check(PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(
                @"BTHLE\DEV_A1B2C3D4E5F6\7&1234&0&A1B2C3D4E5F6") == "a1b2c3d4e5f6",
            "BTHLE 节点应提取蓝牙 MAC");
        Check(PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(
                @"BTHLEDEVICE\{0000180f-0000-1000-8000-00805f9b34fb}_DEV_VID&02046d_PID&b023_REV&0012_DEADBEEFCAFE\8&1234&0&0010") == "deadbeefcafe",
            "BTHLEDEVICE 节点应提取蓝牙 MAC");
        Check(PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(
                @"HID\{00001812-0000-1000-8000-00805f9b34fb}_DEV_VID&02046d_PID&b023_REV&0012_DEADBEEFCAFE&Col01\9&1234&0&0000") == "deadbeefcafe",
            "蓝牙 HID 集合（带 _DEV_ 上下文）应提取蓝牙 MAC");
        Check(PeripheralBatteryClassificationRules.TryExtractBluetoothAddress(
                "{00001812-0000-1000-8000-00805f9b34fb}_DEV_VID&02046d_PID&b023_REV&0012_CAFEBABE1234") == "cafebabe1234",
            "注册表蓝牙 HID 硬件 ID 应提取蓝牙 MAC");

        // USB 12-hex serial falls back to container GUID or node prefix, never bt:.
        var usbContainer = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var usbKey = PeripheralBatteryClassificationRules.ResolveGroupKey(
            @"USB\VID_046D&PID_C539\001122334455", usbContainer);
        Check(usbKey == "container:11111111222233334444555555555555",
            $"USB 12 位十六进制序列号应按容器 GUID 分组而非 bt:，实际：{usbKey}");

        var baseContainer = Guid.Parse("00000000-0000-0000-ffff-ffffffffffff");
        var usbNodeFallback = PeripheralBatteryClassificationRules.ResolveGroupKey(
            @"USB\VID_046D&PID_C539\001122334455", baseContainer);
        Check(usbNodeFallback == @"node:USB\VID_046D&PID_C539" && !usbNodeFallback.StartsWith("bt:", StringComparison.Ordinal),
            $"USB 无有效容器 GUID 时应回退 node: 分组，实际：{usbNodeFallback}");

        // Host battery exclusion & candidate enumerator prefix filtering.
        Check(PeripheralBatteryClassificationRules.IsHostBattery(@"BATTERY\PNP0C0A\0".AsSpan())
            && PeripheralBatteryClassificationRules.IsHostBattery(@"COMPOSITE_BATTERY\0000".AsSpan())
            && !PeripheralBatteryClassificationRules.IsCandidateInstance(@"BATTERY\PNP0C0A\0".AsSpan()),
            "本机电池节点必须被排除在候选外设之外");
        Check(!PeripheralBatteryClassificationRules.IsCandidateInstance(@"PCI\VEN_8086&DEV_1234\0".AsSpan())
            && !PeripheralBatteryClassificationRules.IsCandidateInstance(@"SWD\PRINTENUM\Printer1".AsSpan())
            && PeripheralBatteryClassificationRules.IsCandidateInstance(@"SWD\MMDEVAPI\{0.0.0.00000000}.{1234}".AsSpan())
            && PeripheralBatteryClassificationRules.IsCandidateInstance(@"BTHLEDEVICE\{0000180f}\0".AsSpan()),
            "仅允许外设相关总线与音频端点进入候选集合");
    }

    private static void TestNameCleaningTruncationConnectionAndGrouping()
    {
        Check(PeripheralBatteryClassificationRules.CleanDeviceName("Sony WH-1000XM5 Hands-Free AG Audio") == "Sony WH-1000XM5",
            "应清理 Hands-Free AG Audio 后缀");
        Check(PeripheralBatteryClassificationRules.CleanDeviceName("AirPods Pro Stereo Audio") == "AirPods Pro",
            "应循环清理叠加的 Stereo + Audio 后缀");
        Check(PeripheralBatteryClassificationRules.CleanDeviceName("蓝牙耳机 Avrcp 传输") == "蓝牙耳机",
            "应清理 Avrcp 传输后缀");
        Check(PeripheralBatteryClassificationRules.CleanDeviceName("小爱耳机 免提 服务") == "小爱耳机",
            "应清理中文免提与服务后缀");

        Check(PeripheralBatteryClassificationRules.IsGenericNodeName("Microsoft Bluetooth Hands-Free Profile")
            && PeripheralBatteryClassificationRules.IsGenericNodeName("蓝牙免提音频服务")
            && !PeripheralBatteryClassificationRules.IsGenericNodeName("MX Master 3S"),
            "通用服务/配置文件节点名应与真实设备名区分");
        Check(PeripheralBatteryClassificationRules.SelectDisplayName(
                "Bluetooth GATT Service",
                ["Generic Attribute Profile", "MX Master 3S Stereo"]) == "MX Master 3S",
            "自身为通用节点名时应回退到同容器真实设备名并清理后缀");
        Check(PeripheralBatteryClassificationRules.SelectDisplayName("Bluetooth Service", []) == "Bluetooth Service",
            "无更佳候选名时保留清理后的原名");
        Check(PeripheralBatteryClassificationRules.SelectDisplayName("   ", []) == "未命名设备",
            "空白名称应回退为未命名设备");

        Check(PeripheralBatteryClassificationRules.ParseRegistryDeviceDescription(
                "@msmouse.inf,%hid.mousedevice%;HID-compliant mouse") == "HID-compliant mouse",
            "INF 注册表 DeviceDesc 应提取分号后的可读尾部");
        Check(PeripheralBatteryClassificationRules.ParseRegistryDeviceDescription("@oem1.inf,%desc%") is null,
            "未解析的资源引用应返回 null");

        // Truncation (including surrogate-pair safety).
        Check(PeripheralBatteryClassificationRules.TruncateDisplayName("MX", 3) == "MX",
            "短于阈值名称不截断");
        Check(PeripheralBatteryClassificationRules.TruncateDisplayName("罗技鼠", 3) == "罗技鼠",
            "恰好 3 个字符不截断");
        Check(PeripheralBatteryClassificationRules.TruncateDisplayName("MX Master 3S", 3) == "MX …",
            "超长名称保留前 3 个字符并加省略号");
        var emojiTruncated = PeripheralBatteryClassificationRules.TruncateDisplayName("🎧耳机测试", 3);
        Check(emojiTruncated == "🎧耳机…" && !char.IsHighSurrogate(emojiTruncated[^2]),
            $"含代理对字符的名称截断不得撕裂 UTF-16 代理对，实际：{emojiTruncated}");

        // Connection filtering.
        Check(PeripheralBatteryClassificationRules.IsConnected("container:abc", "USB 鼠标", null, null),
            "非蓝牙有线/接收器设备存在即视为已连接");
        Check(!PeripheralBatteryClassificationRules.IsConnected(
                "bt:aabbccddeeff", "WH-1000XM5", [@"BTHENUM\DEV_AABBCCDDEEFF\1"], []),
            "仅剩 BTHENUM 且无活跃音频端点的离线蓝牙耳机应过滤");
        Check(PeripheralBatteryClassificationRules.IsConnected(
                "bt:aabbccddeeff", "WH-1000XM5", [@"BTHENUM\DEV_AABBCCDDEEFF\1"], ["WH-1000XM5 Stereo"]),
            "具备匹配活跃音频端点的蓝牙耳机应判定已连接");
        Check(!PeripheralBatteryClassificationRules.IsConnected(
                "bt:aabbccddeeff", "AB", [@"BTHENUM\DEV_AABBCCDDEEFF\1"], ["AB Stereo"]),
            "过短设备名（<3 字符）不凭端点子串误判在线");
        Check(PeripheralBatteryClassificationRules.IsConnected(
                "bt:112233445566", "MX Master 3S", [@"BTHLEDEVICE\{0000180f}_DEV_112233445566\1"], []),
            "具备 BTHLEDEVICE 活跃节点的 BLE 设备应判定已连接");

        // Full grouping & filtering pipeline.
        var t1 = new DateTimeOffset(2026, 12, 7, 10, 0, 0, TimeSpan.Zero);
        var t2 = t1.AddMinutes(5);
        var samples = new[]
        {
            // BLE mouse with two nodes: older 70% charging=true, newer 82% charging=false -> 82% & charging=true
            new PeripheralBatteryNodeSample("bt:deadbeefcafe", @"BTHLEDEVICE\{0000180f}_DEV_DEADBEEFCAFE\1", "Bluetooth GATT Service", 70, true, t1),
            new PeripheralBatteryNodeSample("bt:deadbeefcafe", @"BTHLE\DEV_DEADBEEFCAFE\1", "MX Master 3S", 82, false, t2),
            // Disconnected classic headset (only BTHENUM, no live endpoint) -> filtered out
            new PeripheralBatteryNodeSample("bt:111122223333", @"BTHENUM\DEV_111122223333\1", "Offline Headset", 55, false, t2),
            // Connected classic headset (BTHENUM + matching live endpoint) -> included
            new PeripheralBatteryNodeSample("bt:444455556666", @"BTHENUM\DEV_444455556666\1", "WH-1000XM5 Hands-Free AG Audio", 90, false, t2),
            // Wired USB microphone with 12-hex serial (container key, NOT bt:, NOT Phone!) -> included as Other
            new PeripheralBatteryNodeSample("container:usbmic1", @"USB\VID_046D&PID_0A01\001122334455", "Blue Yeti USB Microphone", 100, true, t2)
        };
        var names = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["bt:deadbeefcafe"] = ["Bluetooth GATT Service", "MX Master 3S", "HID-compliant mouse"],
            ["bt:111122223333"] = ["Offline Headset"],
            ["bt:444455556666"] = ["WH-1000XM5 Headphones", "WH-1000XM5 Hands-Free AG Audio"],
            ["container:usbmic1"] = ["Blue Yeti USB Microphone"]
        };
        var classes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["bt:deadbeefcafe"] = "Bluetooth",
            ["bt:444455556666"] = "AudioEndpoint",
            ["container:usbmic1"] = "AudioEndpoint"
        };
        var nodes = new Dictionary<string, List<string>>(StringComparer.Ordinal)
        {
            ["bt:deadbeefcafe"] = [@"BTHLE\DEV_DEADBEEFCAFE\1", @"BTHLEDEVICE\{0000180f}_DEV_DEADBEEFCAFE\1"],
            ["bt:111122223333"] = [@"BTHENUM\DEV_111122223333\1"],
            ["bt:444455556666"] = [@"BTHENUM\DEV_444455556666\1"],
            ["container:usbmic1"] = [@"USB\VID_046D&PID_0A01\001122334455"]
        };
        var remembered = new Dictionary<string, PeripheralDeviceKind>(StringComparer.Ordinal);
        var built = PeripheralBatteryClassificationRules.BuildDevices(
            samples,
            names,
            classes,
            nodes,
            ["WH-1000XM5 Stereo"],
            (key, kind) =>
            {
                if (kind != PeripheralDeviceKind.Other)
                {
                    remembered[key] = kind;
                    return kind;
                }
                return remembered.TryGetValue(key, out var prev) ? prev : kind;
            },
            StringComparer.Ordinal);

        Check(built.Count == 3, $"应过滤离线蓝牙设备并输出 3 台在线设备，实际：{built.Count}");
        var mic = built.Single(d => d.Key == "container:usbmic1");
        Check(mic.Kind == PeripheralDeviceKind.Other && mic.Via == "USB" && mic.Percent == 100 && mic.Charging,
            "USB 麦克风应保留 USB 传输且分类为 Other");
        var mouse = built.Single(d => d.Key == "bt:deadbeefcafe");
        Check(mouse.Name == "MX Master 3S" && mouse.Kind == PeripheralDeviceKind.Mouse
            && mouse.Via == "蓝牙" && mouse.Percent == 82 && mouse.Charging,
            "BLE 鼠标应按最新时间戳取 82%、聚合充电状态并识别为 Mouse");
        var headset = built.Single(d => d.Key == "bt:444455556666");
        Check(headset.Name == "WH-1000XM5" && headset.Kind == PeripheralDeviceKind.Headset && headset.Percent == 90,
            "在线蓝牙耳机应清理后缀名称并保留 90% 电量");
    }

    private static void TestPeripheralBatteryFitScaleAndComponentDefaults()
    {
        // Both width and height govern CalculatePeripheralBatteryFitScale via DesktopExperienceRules.CalculateFitScale.
        var wide3 = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            hostWidth: 328d, hostHeight: 128d, headerHeight: 21d,
            density: DesktopInformationDensity.Standard, deviceCount: 3);
        var expectedWide3 = DesktopExperienceRules.CalculateFitScale(
            328d - 4d - 8d, 50d, 128d - 4d - 12d - 21d - 2d, 44d + 15d, 0.85d, 3.4d);
        Check(Math.Abs(wide3 - expectedWide3) < 1e-9 && wide3 > 1.4d && wide3 < 1.6d,
            $"宽卡 3 设备应按高度与宽度共同计算且免翻页，实际：{wide3:0.###}");

        // Tall narrow card with 3 devices reserves 2 * 16 DIP paging arrows so one cell never clips horizontally.
        var tallNarrow3 = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            hostWidth: 180d, hostHeight: 250d, headerHeight: 21d,
            density: DesktopInformationDensity.Standard, deviceCount: 3);
        var expectedTallNarrow3 = DesktopExperienceRules.CalculateFitScale(
            180d - 4d - 8d - 32d, 50d, 250d - 4d - 12d - 21d - 2d, 44d + 15d, 0.85d, 3.4d);
        Check(Math.Abs(tallNarrow3 - expectedTallNarrow3) < 1e-9
            && ((50d * tallNarrow3) + 32d) <= (180d - 12d + 1e-6),
            $"窄高卡多设备必须为翻页箭头留宽且单格不溢出，实际：{tallNarrow3:0.###}");

        // Tall narrow single-device card is bounded by width rather than blowing up to 3.4x.
        var tallNarrow1 = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            hostWidth: 80d, hostHeight: 250d, headerHeight: 0d,
            density: DesktopInformationDensity.Standard, deviceCount: 1);
        Check(Math.Abs(tallNarrow1 - ((80d - 12d) / 50d)) < 1e-9,
            $"窄高卡单设备应受宽度约束，实际：{tallNarrow1:0.###}");

        // Clamping bounds [0.85, 3.4] and invalid dimension fallback.
        var huge = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            400d, 400d, 0d, DesktopInformationDensity.Standard, 1);
        var tiny = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            50d, 60d, 0d, DesktopInformationDensity.Standard, 1);
        var invalid = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            double.NaN, 128d, 0d, DesktopInformationDensity.Standard, 1);
        Check(Math.Abs(huge - 3.4d) < 1e-9 && Math.Abs(tiny - 0.85d) < 1e-9 && Math.Abs(invalid - 1d) < 1e-9,
            $"缩放上下界与非法尺寸回退不正确：huge={huge}, tiny={tiny}, invalid={invalid}");

        // Tight single-device width snapping converges immediately with zero oscillation.
        var fit200 = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            200d, 200d, 0d, DesktopInformationDensity.Standard, 1);
        var snappedWidth = Math.Ceiling((50d * fit200) + 4d + 8d + 1d);
        var fitAfterSnap = DesktopExperienceRules.CalculatePeripheralBatteryFitScale(
            snappedWidth, 200d, 0d, DesktopInformationDensity.Standard, 1);
        Check(Math.Abs(fitAfterSnap - fit200) < 1e-9,
            $"单设备收紧宽度后缩放系数应一步收敛：before={fit200:0.####}, after={fitAfterSnap:0.####}");

        // Min height formula responds to header toggle and density.
        var minWithHeader = DesktopExperienceRules.CalculatePeripheralBatteryMinHeight(1d, DesktopInformationDensity.Standard, showHeader: true);
        var minWithoutHeader = DesktopExperienceRules.CalculatePeripheralBatteryMinHeight(1d, DesktopInformationDensity.Standard, showHeader: false);
        var minCompact = DesktopExperienceRules.CalculatePeripheralBatteryMinHeight(1d, DesktopInformationDensity.Compact, showHeader: false);
        Check(minWithHeader > minWithoutHeader && minWithoutHeader > minCompact && minCompact >= 72d,
            $"外设电量最小高度应随标题栏与密度变化：{minWithHeader} > {minWithoutHeader} > {minCompact}");

        // Default OFF & never auto-created for legacy configs or desktop mode switches.
        var defaults = DesktopExperienceRules.CreateDefault();
        var defaultCard = defaults.GetComponent(DesktopComponentKind.PeripheralBattery);
        Check(!defaultCard.IsVisible && defaultCard.ShowPeripheralBatteryHeader,
            "外设电量桌面卡片默认必须关闭且标题栏默认开启");

        foreach (var mode in Enum.GetValues<DesktopMode>())
        {
            var exp = DesktopExperienceRules.CreateDefault();
            DesktopModeRules.Apply(mode, new DockState(), new TaskbarState(), new TopBarState(), exp);
            Check(!exp.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible,
                $"切换桌面模式 {mode} 不得自动开启外设电量卡片");
        }

        var modules = new TopBarModuleSwitches { PeripheralBattery = false };
        Check(!DesktopModeRules.TopBarDuplicatesCard(modules, DesktopComponentKind.PeripheralBattery),
            "顶栏外设模块关闭时不应判定重复卡片");
        modules.PeripheralBattery = true;
        Check(DesktopModeRules.TopBarDuplicatesCard(modules, DesktopComponentKind.PeripheralBattery),
            "顶栏外设模块开启时应判定重复外设电量卡片");

        // Legacy config load keeps PeripheralBattery hidden.
        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-PeripheralTests-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var statePath = Path.Combine(tempDir, "widgets.json");
            File.WriteAllText(statePath, """
                {
                  "SchemaVersion": 70,
                  "DesktopExperience": {
                    "ActivePreset": 0,
                    "Components": [
                      { "Kind": 0, "IsVisible": true },
                      { "Kind": 2, "IsVisible": true }
                    ]
                  }
                }
                """);
            var store = new LocalStateStore(tempDir);
            var loaded = store.Load();
            Check(!loaded.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).IsVisible,
                "旧版配置加载后外设电量卡片必须保持隐藏，不得自动创建");

            // Theme export preserves ShowPeripheralBatteryHeader and excludes machine-local source/path.
            loaded.DesktopExperience.GetComponent(DesktopComponentKind.PeripheralBattery).ShowPeripheralBatteryHeader = false;
            loaded.TopBar.PeripheralBatterySource = PeripheralBatterySource.WindowsNative;
            loaded.TopBar.BatteryHubExecutablePath = @"C:\Tools\BatteryHub.exe";
            var theme = ThemeRules.Export(loaded, "PeripheralTest", new ThemeArea(0, 0, 1920, 1080), new Version(0, 9, 14));
            var themeJson = JsonSerializer.Serialize(theme);
            Check(!themeJson.Contains("WindowsNative", StringComparison.Ordinal)
                && !themeJson.Contains("BatteryHub.exe", StringComparison.Ordinal),
                "主题导出不得包含本机外设电量来源或路径");
            var imported = DesktopExperienceRules.CreateDefault();
            ThemeRules.ApplyVisuals(theme, imported, new ThemeArea(0, 0, 1920, 1080));
            Check(!imported.GetComponent(DesktopComponentKind.PeripheralBattery).ShowPeripheralBatteryHeader,
                "主题导入应还原外设电量卡片的标题栏开关");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static async Task TestWindowsNativeSourceAndServiceBehavior()
    {
        var topBar = new TopBarState();
        Check(!topBar.Modules.PeripheralBattery && topBar.PeripheralBatterySource == PeripheralBatterySource.BatteryHub,
            "顶栏外设电量模块默认关闭且默认来源保持 BatteryHub");

        topBar.PeripheralBatterySource = PeripheralBatterySource.WindowsNative;
        TopBarRules.Normalize(topBar);
        Check(topBar.PeripheralBatterySource == PeripheralBatterySource.WindowsNative,
            "TopBarRules.Normalize 应保留合法的 WindowsNative 来源");

        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-PeripheralSource-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var store = new LocalStateStore(tempDir);
            var state = new AppState();
            state.TopBar.PeripheralBatterySource = PeripheralBatterySource.WindowsNative;
            store.Save(state);
            var reloaded = store.Load();
            Check(reloaded.TopBar.PeripheralBatterySource == PeripheralBatterySource.WindowsNative,
                "WindowsNative 外设电量来源应持久化保存与还原");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }

        // Service created for a native snapshot provider honors 60s cadence + force refresh (e.g. WM_DEVICECHANGE).
        var time = new ManualTimeProvider();
        var reads = 0;
        var currentPercent = 88;
        var service = PeripheralBatteryService.Create(_ =>
        {
            reads++;
            var dev = new PeripheralDevice("bt:aabbccddeeff", "MX Master 3S", PeripheralDeviceKind.Mouse, "蓝牙", currentPercent, false, false, true);
            return Task.FromResult<PeripheralBatterySnapshot?>(
                new PeripheralBatterySnapshot(PeripheralBatteryStatus.Fresh, [dev], time.GetUtcNow()));
        }, time);

        var first = await service.RefreshAsync();
        Check(reads == 1 && first.Devices.Count == 1 && first.Devices[0].Percent == 88,
            "首次刷新应调用本机读取器并返回设备");

        time.Advance(TimeSpan.FromSeconds(30));
        currentPercent = 84;
        var cached = await service.RefreshAsync(force: false);
        Check(reads == 1 && cached.Devices[0].Percent == 88,
            "60 秒间隔内非强制刷新应复用缓存快照");

        var forced = await service.RefreshAsync(force: true);
        Check(reads == 2 && forced.Devices[0].Percent == 84,
            "热插拔/手动触发的强制刷新应立即读取最新电量");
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
