using System.Text;
using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;
using BingLan.Core.Themes;
using BingLan.Core.TopBar;

/// <summary>Peripheral battery service cadence, cancellation and stale data, classification and the Windows source.</summary>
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
        TestCadenceAndForce().GetAwaiter().GetResult();
        TestFailureBackoffAndStaleData().GetAwaiter().GetResult();
        TestSingleFlightAndCompletionCadence().GetAwaiter().GetResult();
        TestCancellationDoesNotPublish().GetAwaiter().GetResult();
        TestWaiterCancellationIsIndependent().GetAwaiter().GetResult();
        TestModuleDefaultsAndFormatting();
        TestClassificationRulesBugFixesAndKinds();
        TestBluetoothAddressContextAndGrouping();
        TestDualModeMouse();
        TestNameCleaningTruncationConnectionAndGrouping();
        TestPeripheralBatteryFitScaleAndComponentDefaults();
        TestOctans();
        TestWindowsNativeSourceAndServiceBehavior().GetAwaiter().GetResult();
    }

    private static void TestDualModeMouse()
    {
        const string key = "bt:112233445566";
        const string gatt = @"BTHLEDEVICE\{0000180f}_DEV_112233445566\1";
        const string radio = @"BTHLE\DEV_112233445566\1";
        const string hid = @"HID\DEV_112233445566\1";
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var cached = new PeripheralBatteryNodeSample(key, gatt, "MCHOSE G3 V2", 34, false, now.AddDays(-10));
        var fresh = cached with { UpdatedUtc = now.AddMinutes(-1) };
        PeripheralBatterySnapshot Read(PeripheralBatteryNodeSample sample, bool? connected, params List<string> nodes)
        {
            var devices = PeripheralBatteryClassificationRules.BuildDevices(
                [sample], new Dictionary<string, List<string>>(),
                new Dictionary<string, string> { [sample.ContainerKey] = "Mouse" },
                new Dictionary<string, List<string>> { [sample.ContainerKey] = nodes }, [],
                bluetoothConnections: connected is null ? null : new Dictionary<string, bool?> { [sample.ContainerKey] = connected },
                nowUtc: now);
            return new PeripheralBatterySnapshot(PeripheralBatteryStatus.Fresh, devices, now);
        }
        static PeripheralBatterySnapshot WithReceiver(PeripheralBatterySnapshot windows, long uptime = 707050) =>
            OctansBattery.Merge(windows,
                """{"api_version":3,"count":1,"devices":[{"name":"MCHOSE G3 V2","kind":"mouse","conn":"2.4g","power_state":"discharging","battery_percent":54,"updated_ms":707046}]}"""u8,
                uptime);
        var windows = Read(cached, null, radio, gatt);
        Check(!PeripheralBatteryClassificationRules.IsConnected(key, cached.Name, [radio, gatt, hid], []),
            "没有连接状态和时间信息时，蓝牙服务和 HID 节点不足以证明在线");
        Check(WithReceiver(windows).Devices is [{ Percent: 54, Via: "2.4G" }],
            "切换接收器后，残留的蓝牙节点和 34% 缓存不得盖过 Octans 的 54%");
        Check(windows.Devices.Count == 0, "仅有残留节点的蓝牙鼠标不应显示");
        Check(Read(fresh, false, radio, gatt, hid).Devices.Count == 0,
            "明确断开时即使刚刚上报过电量且仍有 HID 节点也不能显示");
        Check(Read(cached, true, gatt).Devices is [{ Percent: 34, ConnectionInferred: false }]
            && WithReceiver(Read(cached, true, gatt)).Devices is [{ Via: "蓝牙", Percent: 34 }],
            "重新连上后保留明确在线、上报缓慢的蓝牙电量");
        Check(Read(fresh, null, gatt).Devices.Count == 0
            && Read(cached, null, hid).Devices.Count == 0
            && Read(cached with { UpdatedUtc = null }, null, radio).Devices.Count == 0
            && Read(cached with { UpdatedUtc = now.AddHours(1) }, null, radio).Devices.Count == 0,
            "连接状态未知时，孤立的 GATT 节点、陈旧或无效时间戳都不能确认在线");
        var inferred = Read(fresh, null, radio, gatt);
        Check(TopBarModuleRules.FormatPeripheralBatteryTooltip(inferred).Contains("连接未确认")
            && !TopBarModuleRules.FormatPeripheralBatteryTooltip(inferred).Contains("已连接"),
            "只有近期活动的设备不能在详情中声称已连接");
        Check(inferred.Devices is [{ ConnectionInferred: true }]
            && WithReceiver(inferred).Devices is [{ Via: "2.4G", Percent: 54 }]
            && WithReceiver(inferred, 1007047).Devices is [{ Via: "蓝牙", Percent: 34 }],
            "近期活动推断的蓝牙连接让位于有效接收器读数，过期的 Octans 数据不参与合并");
        Check(Read(cached with { ContainerKey = "container:nomac", InstanceId = @"BTHLE\PAIRING\1" },
                null, @"BTHLE\PAIRING\1").Devices.Count == 0,
            "缺少蓝牙地址的配对节点不能当作有线设备");
        Check(Read(cached with { ContainerKey = "container:wired", InstanceId = @"USB\VID_1234\1" },
                null, @"USB\VID_1234\1").Devices is [{ Via: "USB", ConnectionInferred: false }],
            "有线设备仍按即插即用状态显示");
    }

    private static void TestOctans()
    {
        const string sample = """
            {"api_version":3,"count":1,"devices":[{"name":"MCHOSE G3 V2","brand":"MCHOSE","kind":"mouse","conn":"2.4g","power_state":"discharging","battery_percent":54,"voltage_mv":0,"is_low_battery":false,"is_estimated":false,"updated_ms":707046}]}
            """;
        var native = new PeripheralDevice("kbd", "Keyboard", PeripheralDeviceKind.Keyboard, "蓝牙", 71, false, false, true);
        var windows = new PeripheralBatterySnapshot(PeripheralBatteryStatus.Fresh, [native], DateTimeOffset.UtcNow);
        PeripheralBatterySnapshot Read(string data, long now = 707050) =>
            OctansBattery.Merge(windows, Encoding.UTF8.GetBytes(data), now);
        var result = Read("\uFEFF" + sample);
        Check(result.Devices is [_, { Name: "MCHOSE G3 V2", Percent: 54, Kind: PeripheralDeviceKind.Mouse, Connected: true }]
            && result.Devices[0] == native, "Octans v3 的迈从鼠标与 Windows 键盘应同时显示");
        var charging = sample.Replace("discharging", "charging").Replace(":54,", ":0,");
        Check(Read(sample + "\r\n" + charging + "\n{\"api_ver").Devices is [_, { Percent: 0, Charging: true }],
            "持续追加时应忽略正在写入的一行，保留真实零电量");
        Check(Read(sample + "\n\n" + charging[..^2]).Devices is [_, { Percent: 54 }],
            "写到内部对象右花括号时仍使用上一条完整快照");
        Check(Read(sample + "\n{!}").Devices.Count == 1, "已损坏的记录不能恢复旧电量");
        Check(Read(sample + "\n" + """{"api_version":3,"count":0,"devices":[]}""").Devices.Count == 1,
            "空快照不得恢复旧设备");
        Check(Read(sample, 707045).Devices.Count == 1 && Read(sample, 1007047).Devices.Count == 1
            && Read(sample, 1007046).Devices.Count == 2, "只采纳最近五分钟内的采样");
        foreach (var bad in new[] { "", "{}", "[]", "{?", "{!}", sample.Replace(":3,", ":4,"),
            sample.Replace(":1,", ":2,"), sample.Replace(":54,", ":101,"), sample.Replace(":54,", ":-1,"),
            sample.Replace("2.4g", "bluetooth"), sample.Replace("discharging", "offline") })
            Check(Read(bad).Devices.SequenceEqual(windows.Devices), "无效或离线数据不影响 Windows 设备");
        var same = windows with { Devices = [result.Devices[1] with { Key = "native", Percent = 79 }] };
        Check(OctansBattery.Merge(same, Encoding.UTF8.GetBytes(sample), 707050).Devices is [{ Percent: 79 }],
            "同名同类设备保留系统明确上报的电量");
        var unknown = same with { Devices = [same.Devices[0] with { Percent = -1 }] };
        Check(OctansBattery.Merge(unknown, Encoding.UTF8.GetBytes(sample), 707050).Devices is [{ Percent: 54 }],
            "系统电量未知时补充 Octans 读数");
        Check(OctansBattery.Merge(same with { Status = PeripheralBatteryStatus.Stale }, Encoding.UTF8.GetBytes(sample), 707050)
            .Devices is [{ Percent: 54 }], "系统快照失效时使用有效的 Octans 读数");
        var twoNative = same with { Devices = [same.Devices[0], same.Devices[0] with { Key = "second" }] };
        Check(OctansBattery.Merge(twoNative, Encoding.UTF8.GetBytes(sample), 707050).Devices.Count == 3,
            "两台同名的系统设备不能按名称吞掉接收器");
        var receivers = """
            {"api_version":3,"count":2,"devices":[
            {"id":"a","name":"MCHOSE G3 V2","kind":"mouse","conn":"2.4g","power_state":"sleeping","battery_percent":50,"updated_ms":707046},
            {"id":"b","name":"MCHOSE G3 V2","kind":"mouse","conn":"2.4g","power_state":"charging","battery_percent":80,"updated_ms":707046}]}
            """.ReplaceLineEndings("");
        var pair = OctansBattery.Merge(same, Encoding.UTF8.GetBytes(receivers), 707050);
        Check(pair.Devices is [_, { Key: "octans:a", Asleep: true }, { Key: "octans:b", Charging: true }],
            "同名的两台接收器设备各自保留身份和电量");
        var withoutIds = receivers.Replace("\"id\":\"a\",", "").Replace("\"id\":\"b\",", "");
        Check(OctansBattery.Merge(same, Encoding.UTF8.GetBytes(withoutIds), 707050).Devices.Count == 3,
            "没有设备标识的两条同名记录也不能被合并为一台");
    }

    private static async Task TestCadenceAndForce()
    {
        var time = new ManualTimeProvider();
        var calls = 0;
        var service = JsonService(_ =>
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
        var service = JsonService(_ =>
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

        var throwing = JsonService(_ => throw new IOException("读取失败"), time);
        Check((await throwing.RefreshAsync()).Status == PeripheralBatteryStatus.SourceUnavailable,
            "来源抛出异常应安静降级");
    }

    private static async Task TestSingleFlightAndCompletionCadence()
    {
        var time = new ManualTimeProvider();
        var output = NewOutput();
        var calls = 0;
        var service = JsonService(_ =>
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
            var service = JsonService(_ =>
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
        var canceledService = JsonService(_ =>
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
        var service = JsonService(_ => output.Task);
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
        var snapshot = TestParse(SampleJson, DateTimeOffset.UnixEpoch);
        Check(TopBarModuleRules.ShownPeripherals(snapshot)
            .Select(device => TopBarModuleRules.FormatPeripheralPercent(device.Percent)).SequenceEqual(["85%", "60%"]),
            "顶栏应显示各已连接设备的电量");
        Check(TopBarModuleRules.FormatPeripheralBatteryTooltip(snapshot).Contains("休眠"),
            "详情应保留来源的休眠状态");
        var unknown = TestParse(
            """[{"key":"unknown","name":"未知电量","connected":true}]""", DateTimeOffset.UnixEpoch);
        Check(TopBarModuleRules.FormatPeripheralPercent(TopBarModuleRules.ShownPeripherals(unknown).Single().Percent) == "—",
            "已连接但电量未知的设备应保留并显示 —");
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
        static bool Headset(string name, string[] endpoints, bool? connected = null, DateTimeOffset? updated = null)
        {
            const string key = "bt:aabbccddeeff";
            const string instance = @"BTHENUM\DEV_AABBCCDDEEFF\1";
            return PeripheralBatteryClassificationRules.BuildDevices(
                [new PeripheralBatteryNodeSample(key, instance, name, 60, false, updated)],
                new Dictionary<string, List<string>>(), new Dictionary<string, string>(),
                new Dictionary<string, List<string>> { [key] = [instance] }, endpoints,
                bluetoothConnections: new Dictionary<string, bool?> { [key] = connected }).Count == 1;
        }
        Check(!Headset("WH-1000XM5", []),
            "仅剩 BTHENUM 且无活跃音频端点的离线蓝牙耳机应过滤");
        Check(Headset("WH-1000XM5", ["WH-1000XM5 Stereo"])
            && Headset("WH-1000XM5", ["耳机 (WH-1000XM5)"]),
            "具备匹配活跃音频端点的蓝牙耳机应判定已连接");
        Check(Headset("WH-1000XM5", [], true) && !Headset("WH-1000XM5", ["WH-1000XM5 Stereo"], false),
            "耳机休眠或音频端点残留时优先按系统连接状态判断");
        var oldLevel = DateTimeOffset.UtcNow.AddHours(-2);
        Check(Headset("WH-1000XM5", ["耳机 (WH-1000XM5)"], updated: oldLevel)
            && !Headset("WH-1000XM5", [], updated: oldLevel)
            && !Headset("WH-1000XM5", ["耳机 (WH-1000XM5)"], false, oldLevel),
            "连接状态未知时，活跃音频端点可独立佐证耳机在线，旧电量本身不能证明在线或推翻明确断开的状态");
        Check(!Headset("AB", ["AB Stereo"]) && !Headset("WH-1000", ["WH-1000XM5 Stereo"]),
            "过短设备名或同系型号子串不应误匹配");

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
            StringComparer.Ordinal,
            nowUtc: t2);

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
            loaded.TopBar.OctansBatteryPath = @"D:\private\octans-private.json";
            var theme = ThemeRules.Export(loaded, "PeripheralTest", new ThemeArea(0, 0, 1920, 1080), new Version(0, 9, 14));
            Check(!JsonSerializer.Serialize(theme).Contains("octans-private"), "主题不得含有外部电量路径");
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
        Check(!topBar.Modules.PeripheralBattery && topBar.OctansBatteryPath is null, "顶栏外设电量模块和 Octans 默认关闭");

        // A configuration from before the Windows-only source still loads. Its source and
        // BatteryHub path are no longer read; like any unknown setting they are kept as they
        // were, so going back to an older version finds them unchanged.
        var tempDir = Path.Combine(Path.GetTempPath(), "BingLan-PeripheralSource-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            var store = new LocalStateStore(tempDir);
            var current = new AppState();
            current.TopBar.OctansBatteryPath = @"D:\test\octans.json";
            store.Save(current);
            Check(store.Load().TopBar.OctansBatteryPath == current.TopBar.OctansBatteryPath, "应保存本机选择的文件");
            var path = Path.Combine(tempDir, "widgets.json");
            var json = File.ReadAllText(path).Replace(
                "\"TopBar\": {",
                "\"TopBar\": {\n    \"PeripheralBatterySource\": 1,\n    \"BatteryHubExecutablePath\": \"C:\\\\Tools\\\\BatteryHub.exe\",",
                StringComparison.Ordinal);
            Check(json.Contains("BatteryHubExecutablePath", StringComparison.Ordinal), "测试应写入旧版外设电量字段");
            File.WriteAllText(path, json.Replace($"\"SchemaVersion\": {AppState.CurrentSchemaVersion}", "\"SchemaVersion\": 88"));
            var reloaded = store.Load();
            Check(reloaded.TopBar.OctansBatteryPath == null, "升级旧配置时不得自动读取外部电量文件");
            Check(reloaded.TopBar.ExtensionData?.ContainsKey("PeripheralBatterySource") == true
                && !reloaded.TopBar.Modules.PeripheralBattery,
                "旧版外设电量字段应正常加载并原样保留，不影响其他设置");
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

        // A source that reports itself unavailable keeps its message and backs off.
        var unavailableReads = 0;
        var unavailableService = PeripheralBatteryService.Create(_ =>
        {
            unavailableReads++;
            return Task.FromResult<PeripheralBatterySnapshot?>(new PeripheralBatterySnapshot(
                PeripheralBatteryStatus.SourceUnavailable, Array.Empty<PeripheralDevice>(), null, "系统设备列表暂时读不到"));
        }, time);
        var unavailable = await unavailableService.RefreshAsync();
        Check(unavailable.Status == PeripheralBatteryStatus.SourceUnavailable
            && TopBarModuleRules.FormatPeripheralBatteryTooltip(unavailable) == "外设电量：系统设备列表暂时读不到",
            "来源报告不可用时应保留其提示");
        time.Advance(TimeSpan.FromSeconds(14));
        await unavailableService.RefreshAsync();
        Check(unavailableReads == 1, "来源不可用后应进入退避");
    }

    // The service reads snapshots; these tests describe the source as JSON for brevity.
    private static PeripheralBatteryService JsonService(
        Func<CancellationToken, Task<string?>> read,
        TimeProvider? time = null)
    {
        var clock = time ?? TimeProvider.System;
        return PeripheralBatteryService.Create(async token =>
        {
            var json = await read(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new JsonException("No output.");
            }
            return TestParse(json, clock.GetUtcNow());
        }, clock);
    }

    private static PeripheralBatterySnapshot TestParse(string json, DateTimeOffset updatedAt)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Expected an array.");
        }
        var devices = document.RootElement.EnumerateArray().Select(element => new PeripheralDevice(
            element.GetProperty("key").GetString()!,
            element.TryGetProperty("name", out var name) ? name.GetString()! : "未命名设备",
            PeripheralDeviceKind.Other,
            element.TryGetProperty("via", out var via) ? via.GetString()! : string.Empty,
            element.TryGetProperty("percent", out var percent) ? percent.GetInt32() : -1,
            element.TryGetProperty("charging", out var charging) && charging.GetBoolean(),
            element.TryGetProperty("asleep", out var asleep) && asleep.GetBoolean(),
            element.TryGetProperty("connected", out var connected) && connected.GetBoolean())).ToList();
        return new PeripheralBatterySnapshot(PeripheralBatteryStatus.Fresh, devices.AsReadOnly(), updatedAt);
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
