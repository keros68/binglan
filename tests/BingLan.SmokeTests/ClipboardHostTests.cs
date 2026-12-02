using System.Text.Json;
using BingLan.Core.Models;
using BingLan.Core.Services;

namespace BingLan.SmokeTests;

/// <summary>Clipboard history (host build): dedupe, cap, search incl. file paths, settings clamp, card defaults, migration, persistence.</summary>
internal static class ClipboardHostTests
{
    internal static void RunAll()
    {
        TestClipboardDedupe();
        TestClipboardCap();
        TestClipboardPinnedOrdering();
        TestClipboardTrimSkipsPinned();
        TestClipboardPlainText();
        TestClipboardPinnedJsonCompat();
        TestClipboardSearch();
        TestClipboardFilesEntries();
        TestClipboardMaxEntriesClamp();
        TestWidgetDefaults();
        TestMigration76To77();
        TestClipboardHistoryFileRoundTrip();
        TestHotkeyDefault();
        TestCapturePrioritySelection();
        TestRichEntriesRoundTrip();
        TestCaptureSettingsDefaultsAndMigration79();
        TestClipboardFavoriteTrimProtection();
        TestClipboardRecopyKeepsProvenance();
        TestClipboardAnnotationFieldsRoundTrip();
        TestClipboardGroupRules();
        TestClipboardFilterPredicates();
        TestClipboardClickActionAndMigration80();
        TestZeroAlphaClassification();
        TestZeroAlphaFlatten();
        TestClipboardGap81Settings();
        TestClipboardDeleteProtection();
        TestClipboardClearProtection();
        TestClipboardFavoriteModeFilter();
        TestMigrationToCurrent();
        TestMigrationCompactCount();
        TestClipboardCategoryPartition();
    }

    private static ClipboardHistoryEntry TextEntry(string text) => new()
    {
        Kind = ClipboardHistoryEntryKind.Text,
        Text = text,
        Preview = ClipboardHistoryRules.PreviewForText(text),
        ContentHash = ClipboardHistoryRules.HashText(text)
    };

    private static ClipboardHistoryEntry FilesEntry(params string[] paths) => new()
    {
        Kind = ClipboardHistoryEntryKind.Files,
        FilePaths = [.. paths],
        Preview = ClipboardHistoryRules.PreviewForFiles(paths),
        ContentHash = ClipboardHistoryRules.HashFilePaths(paths)
    };

    private static void TestClipboardDedupe()
    {
        var history = new List<ClipboardHistoryEntry>();
        Check(ClipboardHistoryRules.Add(history, TextEntry("hello"), 50), "first add records the entry");
        Check(ClipboardHistoryRules.Add(history, TextEntry("world"), 50), "second add records the entry");
        Check(ClipboardHistoryRules.Add(history, TextEntry("hello"), 50), "re-copying the same text is accepted");
        Check(history.Count == 2, "the same text must not appear twice");
        Check(history[0].Text == "hello", "a repeated copy moves to the top");
        Check(history[1].Text == "world", "the older entry stays below");
    }

    private static void TestClipboardCap()
    {
        var history = new List<ClipboardHistoryEntry>();
        for (var i = 0; i < 60; i++)
        {
            ClipboardHistoryRules.Add(history, TextEntry($"item-{i}"), 50);
        }
        Check(history.Count == 50, "history is trimmed to the 50-entry cap");
        Check(history[0].Text == "item-59", "the newest entry stays on top after trimming");
        Check(history[^1].Text == "item-10", "the oldest entries are dropped first");
    }

    private static void TestClipboardPinnedOrdering()
    {
        var history = new List<ClipboardHistoryEntry>();
        ClipboardHistoryRules.Add(history, TextEntry("alpha"), 50);
        ClipboardHistoryRules.Add(history, TextEntry("beta"), 50);
        ClipboardHistoryRules.Add(history, TextEntry("gamma"), 50);
        // List is gamma, beta, alpha (newest first).
        var beta = history.Single(entry => entry.Text == "beta");
        Check(ClipboardHistoryRules.SetPinned(history, beta, true), "pinning changes the entry");
        Check(history[0].Text == "beta", "a pinned entry moves ahead of newer unpinned entries");
        Check(history[1].Text == "gamma" && history[2].Text == "alpha",
            "unpinned entries keep their newest-first order below the pin");
        Check(!ClipboardHistoryRules.SetPinned(history, beta, true), "re-pinning is a no-op");

        var alpha = history.Single(entry => entry.Text == "alpha");
        Check(ClipboardHistoryRules.SetPinned(history, alpha, true), "a second pin is accepted");
        Check(history[0].Text == "alpha" && history[1].Text == "beta",
            "the most recently pinned entry heads the pinned group");

        // Fresh captures land in their own group: unpinned below the
        // pins, pinned at the very top.
        ClipboardHistoryRules.Add(history, TextEntry("delta"), 50);
        Check(history[0].Text == "alpha" && history[2].Text == "delta",
            "a new unpinned capture goes below the pinned prefix");
        var pinnedCapture = TextEntry("pinned-capture");
        pinnedCapture.IsPinned = true;
        ClipboardHistoryRules.Add(history, pinnedCapture, 50);
        Check(history[0].Text == "pinned-capture", "a new pinned capture goes to the very top");

        // Unpinning drops the entry to the head of the unpinned group,
        // and search results keep the pinned-first display order.
        Check(ClipboardHistoryRules.SetPinned(history, alpha, false), "unpinning changes the entry");
        Check(history[0].Text == "pinned-capture" && history[1].Text == "beta",
            "the remaining pins stay on top after an unpin");
        Check(history[2].Text == "alpha", "an unpinned entry heads the unpinned group");
        var all = ClipboardHistoryRules.Search(history, null);
        Check(all[0].IsPinned && all[1].IsPinned && !all[2].IsPinned,
            "search results keep the pinned-first display order");

        // Re-copying pinned content keeps the pin and the top spot.
        var history2 = new List<ClipboardHistoryEntry>();
        ClipboardHistoryRules.Add(history2, TextEntry("keep"), 50);
        ClipboardHistoryRules.SetPinned(history2, history2[0], true);
        ClipboardHistoryRules.Add(history2, TextEntry("other"), 50);
        ClipboardHistoryRules.Add(history2, TextEntry("keep"), 50);
        Check(history2.Count == 2 && history2[0].Text == "keep" && history2[0].IsPinned,
            "re-copying pinned content keeps its pin and moves it back on top");
    }

    private static void TestClipboardTrimSkipsPinned()
    {
        var history = new List<ClipboardHistoryEntry>();
        for (var i = 0; i < 10; i++)
        {
            ClipboardHistoryRules.Add(history, TextEntry($"item-{i}"), 10);
        }
        var oldest = history.Single(entry => entry.Text == "item-0");
        ClipboardHistoryRules.SetPinned(history, oldest, true);
        for (var i = 10; i < 15; i++)
        {
            ClipboardHistoryRules.Add(history, TextEntry($"item-{i}"), 10);
        }
        Check(history.Count == 10, "the cap still applies with a pinned entry present");
        Check(history.Any(entry => entry.Text == "item-0" && entry.IsPinned),
            "eviction skips the pinned entry even though it is the oldest");
        Check(!history.Any(entry => entry.Text == "item-1"),
            "the oldest unpinned entry is evicted instead");

        // When everything is pinned, a new unpinned capture never
        // displaces a pin: the capture itself is the eviction victim.
        foreach (var entry in history.ToList())
        {
            ClipboardHistoryRules.SetPinned(history, entry, true);
        }
        ClipboardHistoryRules.Add(history, TextEntry("overflow"), 10);
        Check(history.Count == 10, "an all-pinned history still trims to the cap");
        Check(!history.Any(entry => entry.Text == "overflow"),
            "a new unpinned capture yields to a full all-pinned history");
        Check(history.Any(entry => entry.Text == "item-0" && entry.IsPinned),
            "no pinned entry is displaced by the new capture");

        // An over-cap list that is entirely pinned (the load/save trim
        // path, e.g. after the cap was lowered) evicts its oldest pins.
        var loaded = new List<ClipboardHistoryEntry>();
        for (var i = 0; i < 12; i++)
        {
            var entry = TextEntry($"pin-{i}");
            entry.IsPinned = true;
            loaded.Add(entry);
        }
        ClipboardHistoryRules.Trim(loaded, 10);
        Check(loaded.Count == 10, "an all-pinned persisted list trims to the cap");
        Check(loaded.Any(entry => entry.Text == "pin-0"),
            "the newest pinned entry survives the all-pinned trim");
        Check(!loaded.Any(entry => entry.Text == "pin-11"),
            "the oldest pinned entry is evicted when everything is pinned");
    }

    private static void TestClipboardPlainText()
    {
        Check(ClipboardHistoryRules.PlainTextFor(TextEntry("纯文本内容")) == "纯文本内容",
            "a text entry's plain-text form is its own text");
        var files = FilesEntry(@"C:\Temp\a.txt", @"D:\Work\b.docx");
        Check(ClipboardHistoryRules.PlainTextFor(files)
                == string.Join(Environment.NewLine, [@"C:\Temp\a.txt", @"D:\Work\b.docx"]),
            "a file entry's plain-text form joins its paths with newlines");
        var image = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Image,
            Preview = ClipboardHistoryRules.PreviewForImage(10, 10),
            ThumbnailBase64 = "AAAA",
            ContentHash = ClipboardHistoryRules.HashText("img")
        };
        Check(ClipboardHistoryRules.PlainTextFor(image) is null,
            "an image entry has no plain-text form");
        var emptyFiles = new ClipboardHistoryEntry { Kind = ClipboardHistoryEntryKind.Files };
        Check(ClipboardHistoryRules.PlainTextFor(emptyFiles) is null,
            "a file entry without paths has no plain-text form");
    }

    private static void TestClipboardPinnedJsonCompat()
    {
        // History files written before pinning existed carry no IsPinned
        // member; they must read back unpinned, and pinned entries must
        // round-trip through the history file format.
        var legacy = JsonSerializer.Deserialize<ClipboardHistoryEntry>(
            """{"Kind":0,"Text":"old","Preview":"old","ContentHash":"ABC"}""");
        Check(legacy is not null && !legacy.IsPinned,
            "a legacy entry without IsPinned reads back unpinned");
        var pinned = TextEntry("pinned");
        pinned.IsPinned = true;
        var roundTrip = JsonSerializer.Deserialize<ClipboardHistoryEntry>(JsonSerializer.Serialize(pinned));
        Check(roundTrip is not null && roundTrip.IsPinned, "the pin survives a JSON round-trip");
    }

    private static void TestClipboardSearch()
    {
        var history = new List<ClipboardHistoryEntry>();
        ClipboardHistoryRules.Add(history, TextEntry("买牛奶和面包"), 50);
        ClipboardHistoryRules.Add(history, TextEntry("会议纪要：周五上线"), 50);
        ClipboardHistoryRules.Add(history, TextEntry("牛奶过敏，改买豆奶"), 50);
        ClipboardHistoryRules.Add(history, FilesEntry(@"D:\Work\牛奶营养成分表.xlsx", @"D:\Work\照片.jpg"), 50);
        var found = ClipboardHistoryRules.Search(history, "牛奶");
        Check(found.Count == 3, "search finds both text entries and the file entry mentioning 牛奶");
        var byFileName = ClipboardHistoryRules.Search(history, "营养成分");
        Check(byFileName.Count == 1 && byFileName[0].Kind == ClipboardHistoryEntryKind.Files,
            "search matches a file entry by its file name");
        var byFolder = ClipboardHistoryRules.Search(history, @"d:\work");
        Check(byFolder.Count == 1, "search matches file paths case-insensitively");
        var all = ClipboardHistoryRules.Search(history, "  ");
        Check(all.Count == 4, "an empty query returns the whole list");
        var none = ClipboardHistoryRules.Search(history, "不存在的词");
        Check(none.Count == 0, "a query with no match returns nothing");
    }

    private static void TestClipboardFilesEntries()
    {
        var history = new List<ClipboardHistoryEntry>();
        var entry = FilesEntry(@"C:\Temp\report.docx");
        Check(ClipboardHistoryRules.Add(history, entry, 50), "a file entry with paths is recorded");
        Check(entry.Preview == "report.docx", "a single file previews as its file name");
        var multi = FilesEntry(@"C:\Temp\a.txt", @"C:\Temp\b.txt");
        Check(multi.Preview == "a.txt 等 2 个文件", "multiple files preview with a count suffix");
        Check(ClipboardHistoryRules.Add(history, multi, 50), "a multi-file entry is recorded");
        Check(ClipboardHistoryRules.Add(history, FilesEntry(@"C:\Temp\report.docx"), 50),
            "re-copying the same files is accepted");
        Check(history.Count == 2 && history[0].Kind == ClipboardHistoryEntryKind.Files,
            "the same file set is not duplicated and moves to the top");
        var empty = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Files,
            ContentHash = ClipboardHistoryRules.HashFilePaths([])
        };
        Check(!ClipboardHistoryRules.Add(history, empty, 50), "a file entry without paths is rejected");
        Check(history.Count == 2, "the rejected entry leaves the list untouched");
    }

    private static void TestClipboardMaxEntriesClamp()
    {
        Check(ClipboardHistoryRules.ClampMaxEntries(5) == 10, "below the floor clamps to 10");
        Check(ClipboardHistoryRules.ClampMaxEntries(5000) == 1000, "above the ceiling clamps to 1000");
        Check(ClipboardHistoryRules.ClampMaxEntries(500) == 500, "a value inside the range is kept");
        Check(ClipboardHistorySettings.DefaultMaxEntries == 1000, "the host default cap is 1000");
        var settings = new ClipboardHistorySettings { MaxEntries = 5000 };
        ClipboardHistoryRules.NormalizeSettings(settings);
        Check(settings.MaxEntries == 1000, "normalizing settings clamps the cap");
        var fresh = new ClipboardHistorySettings();
        Check(fresh.Enabled && fresh.PersistHistory, "host defaults: recording on, persistence on");
    }

    private static void TestWidgetDefaults()
    {
        var card = ClipboardWidgetService.CreateDefaultWidget();
        Check(card.Title == "剪贴板历史", "the clipboard card has its default title");
        Check(card.AutoHideMinutes == 0, "the clipboard card does not auto-hide by default");
        Check(card.Placement.Left == 664 && card.Placement.Top == 16
            && card.Placement.Width == 340 && card.Placement.Height == 300,
            "the default placement sits right of the audio card's slot");
        var state = new AppState();
        Check(ClipboardWidgetService.EnsureDefaultCard(state) == 1, "an empty state gains one card");
        Check(ClipboardWidgetService.EnsureDefaultCard(state) == 0, "a state with a card gains no second one");

        var roundTrip = JsonSerializer.Deserialize<AppState>(JsonSerializer.Serialize(LocalStateStore.CreateDefault()));
        Check(roundTrip is not null && roundTrip.ClipboardWidgets.Count == 1,
            "a fresh default state carries exactly one clipboard card");
        Check(roundTrip!.ClipboardHistory.PersistHistory, "a fresh default state persists the history");
    }

    private static void TestMigration76To77()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-clipboard-migrate-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"TodoWidgets":[],"NoteWidgets":[],"FileBoxes":[]}""");
            var migrated = store.Load();
            Check(migrated.SchemaVersion == AppState.CurrentSchemaVersion,
                "a 76 state file migrates to the current schema");
            Check(AppState.CurrentSchemaVersion == 77, "the schema version is the clipboard step");
            Check(migrated.ClipboardWidgets.Count == 1, "migration adds exactly one clipboard card");
            Check(migrated.ClipboardHistory.Enabled, "clipboard history defaults to enabled");
            Check(migrated.ClipboardHistory.MaxEntries == 1000, "the entry cap defaults to 1000");
            Check(migrated.ClipboardHistory.PersistHistory, "persistence defaults to on");

            // A hand-edited cap above the ceiling is clamped on load.
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"ClipboardHistory":{"Enabled":true,"MaxEntries":5000,"PersistHistory":true}}""");
            var clamped = store.Load();
            Check(clamped.ClipboardHistory.MaxEntries == 1000, "a cap above 1000 is clamped to 1000 on load");
            Check(clamped.ClipboardWidgets.Count == 1, "migration still adds the clipboard card");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestClipboardHistoryFileRoundTrip()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-clipboard-file-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalStateStore(directory);
            var settings = new ClipboardHistorySettings { Enabled = true, MaxEntries = 10, PersistHistory = true };
            var image = new ClipboardHistoryEntry
            {
                Kind = ClipboardHistoryEntryKind.Image,
                Preview = ClipboardHistoryRules.PreviewForImage(800, 600),
                ThumbnailBase64 = "AAAA",
                ImageFileName = "0123456789abcdef0123456789abcdef.png",
                ContentHash = ClipboardHistoryRules.HashText("image")
            };
            var entries = new List<ClipboardHistoryEntry>
            {
                FilesEntry(@"D:\Work\notes.txt"),
                image,
                TextEntry("first"),
                TextEntry("second"),
                TextEntry("first")
            };
            for (var i = 0; i < 7; i++)
            {
                entries.Add(TextEntry($"filler-{i}"));
            }
            store.SaveClipboardHistory(entries, settings);
            Check(File.Exists(store.ClipboardHistoryPath), "persisted history is written to clipboard-history.json");
            var loaded = store.LoadClipboardHistory(settings);
            Check(loaded.Count == 9,
                "persisted history is trimmed to the cap (10) and then de-duplicated (one repeat drops it to 9)");
            Check(loaded[0].Kind == ClipboardHistoryEntryKind.Files
                && loaded[0].FilePaths.SequenceEqual([@"D:\Work\notes.txt"]),
                "the file entry keeps its paths through the round-trip");
            Check(loaded[1].Kind == ClipboardHistoryEntryKind.Image
                && loaded[1].ImageFileName == "0123456789abcdef0123456789abcdef.png",
                "the image entry keeps its on-disk original file name");
            Check(loaded.Count(entry => entry.Text == "first") == 1,
                "persisted entries are de-duplicated on load");

            // Session-only mode never reads the file back, and normalizing
            // a persisted list with persistence off clears it outright.
            var sessionOnly = new ClipboardHistorySettings { PersistHistory = false };
            Check(store.LoadClipboardHistory(sessionOnly).Count == 0,
                "with persistence off the history file is ignored");
            var lingering = new List<ClipboardHistoryEntry> { TextEntry("x") };
            ClipboardHistoryRules.NormalizePersisted(sessionOnly, lingering);
            Check(lingering.Count == 0, "session-only normalization clears a persisted list");
            Check(store.DeleteClipboardHistory(), "the persisted file can be deleted");
            Check(!File.Exists(store.ClipboardHistoryPath), "deleting removes clipboard-history.json");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestHotkeyDefault()
    {
        var hotkeys = new GlobalHotkeysState();
        Check(hotkeys.ClipboardHistory == "Alt+C", "the clipboard-history hotkey defaults to Alt+C");
        Check(GlobalHotkeyRules.DisplayName(GlobalHotkeyKind.ClipboardHistory) == "打开剪贴板历史",
            "the hotkey has its display name");
        var conflicted = new GlobalHotkeysState
        {
            Launcher = "Ctrl+Shift+V",
            ClipboardHistory = "Ctrl+Shift+V"
        };
        Check(GlobalHotkeyRules.FindInternalConflict(conflicted, GlobalHotkeyKind.ClipboardHistory, "Ctrl+Shift+V")
                == GlobalHotkeyKind.Launcher,
            "a hotkey shared with the launcher is reported as a conflict");
        GlobalHotkeyRules.Normalize(conflicted);
        Check(string.IsNullOrEmpty(conflicted.ClipboardHistory),
            "normalizing clears the later slot when two hotkeys collide");
    }

    // ------------------------------------------------------------------
    // EcoPaste-round coverage: capture priority + size caps (pure
    // rules), rich HTML/RTF entries and source fields through the
    // persisted file, legacy JSON compatibility, and the pre-77
    // settings defaults / migration.

    private static void TestCapturePrioritySelection()
    {
        const long mb = 1024 * 1024;
        var all = new Dictionary<ClipboardHistoryEntryKind, long>
        {
            [ClipboardHistoryEntryKind.Html] = 1200,
            [ClipboardHistoryEntryKind.Rtf] = 900,
            [ClipboardHistoryEntryKind.Text] = 300,
            [ClipboardHistoryEntryKind.Image] = 5000,
            [ClipboardHistoryEntryKind.Files] = 0
        };

        var settings = new ClipboardHistorySettings();
        Check(ClipboardHistoryRules.PickCaptureFormat(settings, all) == ClipboardHistoryEntryKind.Files,
            "with every format present the default priority stores files first");
        settings.CaptureFiles = false;
        Check(ClipboardHistoryRules.PickCaptureFormat(settings, all) == ClipboardHistoryEntryKind.Image,
            "with file capture off the pick falls to the image");
        settings.CaptureImages = false;
        Check(ClipboardHistoryRules.PickCaptureFormat(settings, all) == ClipboardHistoryEntryKind.Html,
            "with files and images off the pick falls to HTML");
        settings.CaptureHtml = false;
        Check(ClipboardHistoryRules.PickCaptureFormat(settings, all) == ClipboardHistoryEntryKind.Rtf,
            "with HTML capture off the pick falls to RTF");
        settings.CaptureRtf = false;
        Check(ClipboardHistoryRules.PickCaptureFormat(settings, all) == ClipboardHistoryEntryKind.Text,
            "with both rich kinds off the pick falls to plain text");

        var filesFirst = new ClipboardHistorySettings
        {
            FormatPriority =
            [
                ClipboardHistoryEntryKind.Files, ClipboardHistoryEntryKind.Image,
                ClipboardHistoryEntryKind.Text, ClipboardHistoryEntryKind.Html,
                ClipboardHistoryEntryKind.Rtf
            ]
        };
        Check(ClipboardHistoryRules.PickCaptureFormat(filesFirst, all) == ClipboardHistoryEntryKind.Files,
            "a reordered priority is honoured (files first wins over everything)");

        // Size caps: an over-cap format counts as unavailable and the
        // walk continues down the priority list.
        var bigText = new Dictionary<ClipboardHistoryEntryKind, long>
        {
            [ClipboardHistoryEntryKind.Html] = 5 * mb,
            [ClipboardHistoryEntryKind.Text] = 5 * mb,
            [ClipboardHistoryEntryKind.Image] = 100
        };
        Check(ClipboardHistoryRules.PickCaptureFormat(new ClipboardHistorySettings(), bigText)
                == ClipboardHistoryEntryKind.Image,
            "text-family formats over the 4 MB cap are skipped for the image");
        var unlimitedText = new ClipboardHistorySettings { MaxTextSizeMB = 0 };
        Check(ClipboardHistoryRules.PickCaptureFormat(unlimitedText,
                new Dictionary<ClipboardHistoryEntryKind, long>
                {
                    [ClipboardHistoryEntryKind.Html] = 5 * mb,
                    [ClipboardHistoryEntryKind.Text] = 5 * mb
                }) == ClipboardHistoryEntryKind.Html,
            "a 0 MB text cap means unlimited");

        var bigImage = new Dictionary<ClipboardHistoryEntryKind, long>
        {
            [ClipboardHistoryEntryKind.Image] = 101 * mb,
            [ClipboardHistoryEntryKind.Files] = 0
        };
        Check(ClipboardHistoryRules.PickCaptureFormat(new ClipboardHistorySettings(), bigImage)
                == ClipboardHistoryEntryKind.Files,
            "an image over the 100 MB cap falls through to the file drop");
        var unlimitedImage = new ClipboardHistorySettings { MaxImageSizeMB = 0 };
        Check(ClipboardHistoryRules.PickCaptureFormat(unlimitedImage,
                new Dictionary<ClipboardHistoryEntryKind, long>
                {
                    [ClipboardHistoryEntryKind.Image] = 101 * mb
                }) == ClipboardHistoryEntryKind.Image,
            "a 0 MB image cap means unlimited");
        Check(!ClipboardHistoryRules.ExceedsSizeLimit(new ClipboardHistorySettings(),
                ClipboardHistoryEntryKind.Files, 500 * mb),
            "file drops are never size-capped");

        Check(ClipboardHistoryRules.PickCaptureFormat(new ClipboardHistorySettings(),
                new Dictionary<ClipboardHistoryEntryKind, long>()) is null,
            "an empty clipboard picks nothing");
        var textOff = new ClipboardHistorySettings { CaptureText = false };
        Check(ClipboardHistoryRules.PickCaptureFormat(textOff,
                new Dictionary<ClipboardHistoryEntryKind, long> { [ClipboardHistoryEntryKind.Text] = 10 }) is null,
            "the only present format being switched off picks nothing");
    }

    private static ClipboardHistoryEntry RichEntry(ClipboardHistoryEntryKind kind, string rich, string plain) => new()
    {
        Kind = kind,
        RichContent = rich,
        Text = plain,
        Preview = ClipboardHistoryRules.PreviewForText(plain),
        ContentHash = ClipboardHistoryRules.HashText(rich),
        SourceName = "测试应用",
        SourceIconBase64 = "aWNvbg=="
    };

    private static void TestRichEntriesRoundTrip()
    {
        var html = RichEntry(ClipboardHistoryEntryKind.Html, "<b>富文本</b>", "富文本");
        var rtf = RichEntry(ClipboardHistoryEntryKind.Rtf, @"{\rtf1 文档}", "文档");
        Check(ClipboardHistoryRules.PlainTextFor(html) == "富文本",
            "an HTML entry pastes as its plain text when asked for plain text");
        Check(ClipboardHistoryRules.PlainTextFor(rtf) == "文档",
            "an RTF entry pastes as its plain text when asked for plain text");
        Check(ClipboardHistoryRules.IsUrlText("https://example.com/a?b=1"),
            "a lone URL is recognised for the 链接 label");
        Check(!ClipboardHistoryRules.IsUrlText("看这个 https://example.com 好用"),
            "text merely containing a URL is not a link entry");

        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-clipboard-rich-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalStateStore(directory);
            var settings = new ClipboardHistorySettings { Enabled = true, MaxEntries = 10, PersistHistory = true };
            store.SaveClipboardHistory([html, rtf], settings);
            var loaded = store.LoadClipboardHistory(settings);
            Check(loaded.Count == 2, "rich entries survive the persisted round-trip");
            var loadedHtml = loaded.Single(entry => entry.Kind == ClipboardHistoryEntryKind.Html);
            Check(loadedHtml.RichContent == "<b>富文本</b>" && loadedHtml.Text == "富文本",
                "the HTML entry keeps both its rich payload and its plain text");
            Check(loadedHtml.SourceName == "测试应用" && loadedHtml.SourceIconBase64 == "aWNvbg==",
                "the source name and icon survive the round-trip");
            Check(loaded.Single(entry => entry.Kind == ClipboardHistoryEntryKind.Rtf).RichContent == @"{\rtf1 文档}",
                "the RTF entry keeps its rich payload");

            // A history file written before the rich kinds existed
            // (only Kind 0/1/2, no rich/source fields) still loads.
            File.WriteAllText(store.ClipboardHistoryPath,
                """[{"Kind":0,"Text":"旧文本","Preview":"旧文本","ContentHash":"h1"},{"Kind":2,"FilePaths":["D:\\a.txt"],"Preview":"a.txt","ContentHash":"h2"}]""");
            var legacy = store.LoadClipboardHistory(settings);
            Check(legacy.Count == 2 && legacy[0].Kind == ClipboardHistoryEntryKind.Text
                && legacy[1].Kind == ClipboardHistoryEntryKind.Files,
                "a pre-79 history file with only the old kinds loads unchanged");
            Check(legacy[0].RichContent is null && legacy[0].SourceName is null,
                "legacy entries simply have no rich payload or source");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestCaptureSettingsDefaultsAndMigration79()
    {
        var fresh = new ClipboardHistorySettings();
        Check(fresh.CaptureText && fresh.CaptureHtml && fresh.CaptureRtf && fresh.CaptureImages && fresh.CaptureFiles,
            "every content kind is captured by default");
        Check(fresh.MaxTextSizeMB == 4 && fresh.MaxImageSizeMB == 100,
            "the size caps default to 4 MB of text and 100 MB of image");
        Check(fresh.ShowDesktopCard, "the desktop card shows by default");
        Check(!fresh.TakeOverWinV, "the Win+V takeover is off by default");
        Check(fresh.CloseAfterPaste, "the panel closes after a paste by default");
        var keepOpen = new ClipboardHistorySettings { CloseAfterPaste = false };
        ClipboardHistoryRules.NormalizeSettings(keepOpen);
        Check(!keepOpen.CloseAfterPaste, "a stored close-after-paste choice survives normalization");
        Check(fresh.FormatPriority.SequenceEqual(
            [
                ClipboardHistoryEntryKind.Files, ClipboardHistoryEntryKind.Image,
                ClipboardHistoryEntryKind.Html, ClipboardHistoryEntryKind.Rtf,
                ClipboardHistoryEntryKind.Text
            ]),
            "the default capture priority is files, image, HTML, RTF, text (EcoPaste's order)");

        // A hand-mangled priority (duplicates, a missing kind) is
        // repaired by normalization: every kind exactly once.
        var mangled = new ClipboardHistorySettings
        {
            FormatPriority = [ClipboardHistoryEntryKind.Text, ClipboardHistoryEntryKind.Text, ClipboardHistoryEntryKind.Image]
        };
        ClipboardHistoryRules.NormalizeSettings(mangled);
        Check(mangled.FormatPriority.Count == 5
            && mangled.FormatPriority.Distinct().Count() == 5
            && mangled.FormatPriority[0] == ClipboardHistoryEntryKind.Text,
            "normalization keeps the owner's order and completes the missing kinds once each");

        // A pre-77 state file (no capture fields at all) loads with
        // the new settings at their defaults and the current schema.
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-clipboard-migrate77-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"ClipboardHistory":{"Enabled":true,"MaxEntries":250,"PersistHistory":true}}""");
            var migrated = store.Load();
            Check(migrated.SchemaVersion == AppState.CurrentSchemaVersion, "a pre-77 state file migrates to the current schema");
            Check(migrated.ClipboardHistory.MaxEntries == 250, "migration keeps the owner's stored values");
            Check(migrated.ClipboardHistory.CaptureHtml && migrated.ClipboardHistory.ShowDesktopCard
                && !migrated.ClipboardHistory.TakeOverWinV && migrated.ClipboardHistory.MaxTextSizeMB == 4,
                "fields the old file never had arrive at their defaults");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestClipboardFavoriteTrimProtection()
    {
        var history = new List<ClipboardHistoryEntry>();
        for (var i = 0; i < 10; i++)
        {
            ClipboardHistoryRules.Add(history, TextEntry($"fav-{i}"), 10);
        }
        history.Single(entry => entry.Text == "fav-0").IsFavorite = true;
        for (var i = 10; i < 15; i++)
        {
            ClipboardHistoryRules.Add(history, TextEntry($"fav-{i}"), 10);
        }
        Check(history.Count == 10, "the cap still applies with a favourited entry present");
        Check(history.Any(entry => entry.Text == "fav-0" && entry.IsFavorite),
            "eviction skips the favourited entry even though it is the oldest");
        Check(!history.Any(entry => entry.Text == "fav-1"),
            "the oldest unprotected entry is evicted instead");

        // Pins and favourites protect together: when every entry is
        // protected one way or the other, a new capture yields.
        foreach (var entry in history)
        {
            entry.IsFavorite = true;
        }
        ClipboardHistoryRules.Add(history, TextEntry("overflow"), 10);
        Check(history.Count == 10 && !history.Any(entry => entry.Text == "overflow"),
            "a new unprotected capture yields to a full all-protected history");
    }

    private static void TestClipboardRecopyKeepsProvenance()
    {
        // Defect 10's second line of defence: even if a re-copy of
        // known content reaches the rules (the service's own-write
        // claim is the first), merging may move the entry but must
        // never rewrite where it came from, when, or its marks.
        var history = new List<ClipboardHistoryEntry>();
        var capturedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        var original = TextEntry("from-wechat");
        original.SourceName = "Weixin";
        original.SourceIconBase64 = "aWNvbg==";
        original.CapturedAtUtc = capturedAt;
        original.IsFavorite = true;
        original.Note = "keep me";
        original.GroupName = "工作";
        ClipboardHistoryRules.Add(history, original, 50);
        ClipboardHistoryRules.Add(history, TextEntry("other"), 50);

        var fresh = TextEntry("from-wechat");
        fresh.SourceName = "BingLan";
        fresh.CapturedAtUtc = capturedAt.AddHours(3);
        ClipboardHistoryRules.Add(history, fresh, 50);

        Check(history.Count == 2, "a re-copy merges instead of duplicating");
        var merged = history[0];
        Check(merged.Text == "from-wechat", "the merged entry moves to the top");
        Check(merged.SourceName == "Weixin", "the merge keeps the original source app");
        Check(merged.SourceIconBase64 == "aWNvbg==", "the merge keeps the original source icon");
        Check(merged.CapturedAtUtc == capturedAt, "the merge keeps the original capture time");
        Check(merged.IsFavorite && merged.Note == "keep me" && merged.GroupName == "工作",
            "the merge keeps the entry's favourite mark, note and group");
    }

    private static void TestClipboardAnnotationFieldsRoundTrip()
    {
        var entry = TextEntry("annotated");
        entry.IsFavorite = true;
        entry.Note = "多行\n备注";
        entry.GroupName = "资料";
        var json = JsonSerializer.Serialize(new List<ClipboardHistoryEntry> { entry });
        var back = JsonSerializer.Deserialize<List<ClipboardHistoryEntry>>(json)!;
        Check(back.Count == 1 && back[0].IsFavorite
            && back[0].Note == "多行\n备注" && back[0].GroupName == "资料",
            "favourite, note and group survive a JSON round trip");

        var legacy = JsonSerializer.Deserialize<List<ClipboardHistoryEntry>>(
            """[{"Kind":0,"Text":"x","Preview":"x","ContentHash":"h"}]""")!;
        Check(legacy.Count == 1 && !legacy[0].IsFavorite
            && legacy[0].Note is null && legacy[0].GroupName is null,
            "a history file written before annotations existed reads them back as unset");
    }

    private static void TestClipboardGroupRules()
    {
        var settings = new ClipboardHistorySettings();
        Check(ClipboardHistoryRules.AddGroup(settings, " 工作 "), "adding a group works");
        Check(settings.Groups.SequenceEqual(new[] { "工作" }), "the roster stores the trimmed name");
        Check(!ClipboardHistoryRules.AddGroup(settings, "工作"), "a duplicate group is refused");
        Check(!ClipboardHistoryRules.AddGroup(settings, "   "), "a blank group name is refused");
        Check(ClipboardHistoryRules.AddGroup(settings, "资料"), "a second group can be added");

        var history = new List<ClipboardHistoryEntry>();
        var grouped = TextEntry("grouped");
        grouped.GroupName = "工作";
        ClipboardHistoryRules.Add(history, grouped, 50);
        ClipboardHistoryRules.Add(history, TextEntry("plain"), 50);

        Check(ClipboardHistoryRules.RenameGroup(settings, history, "工作", "项目"), "renaming a group works");
        Check(settings.Groups.Contains("项目") && !settings.Groups.Contains("工作"),
            "the roster follows the rename");
        Check(history.Single(entry => entry.Text == "grouped").GroupName == "项目",
            "entries follow the rename");
        Check(!ClipboardHistoryRules.RenameGroup(settings, history, "项目", "资料"),
            "renaming onto an existing group is refused");

        Check(ClipboardHistoryRules.RemoveGroup(settings, history, "项目"), "deleting a group works");
        Check(!settings.Groups.Contains("项目"), "the deleted group leaves the roster");
        Check(history.Count == 2
            && history.Single(entry => entry.Text == "grouped").GroupName is null,
            "deleting a group unassigns its entries but never deletes them");
    }

    private static void TestClipboardFilterPredicates()
    {
        var favourite = TextEntry("invoice text");
        favourite.IsFavorite = true;
        favourite.Note = "发票号码";
        favourite.GroupName = "工作";
        var plain = TextEntry("plain text");
        var image = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Image,
            Preview = "图片",
            ContentHash = "image-hash"
        };
        var history = new List<ClipboardHistoryEntry> { favourite, plain, image };

        Check(ClipboardHistoryRules.MatchesKindFilter(favourite, ClipboardKindFilter.Favorite),
            "the favourite chip matches favourited entries");
        Check(!ClipboardHistoryRules.MatchesKindFilter(plain, ClipboardKindFilter.Favorite),
            "the favourite chip rejects plain entries");
        Check(ClipboardHistoryRules.MatchesGroupFilter(favourite, "工作"),
            "a group filter matches its own group");
        Check(!ClipboardHistoryRules.MatchesGroupFilter(favourite, string.Empty),
            "the ungrouped filter rejects grouped entries");
        Check(ClipboardHistoryRules.MatchesGroupFilter(plain, string.Empty),
            "the ungrouped filter matches ungrouped entries");
        Check(ClipboardHistoryRules.MatchesGroupFilter(image, null),
            "the all-groups filter matches everything");

        var favourites = ClipboardHistoryRules.Filter(history, null, ClipboardKindFilter.Favorite, null);
        Check(favourites.Count == 1 && favourites[0].Text == "invoice text",
            "the filter pipeline isolates the favourites");
        var grouped = ClipboardHistoryRules.Filter(history, null, ClipboardKindFilter.All, "工作");
        Check(grouped.Count == 1 && grouped[0].Text == "invoice text",
            "the filter pipeline isolates one group");
        Check(ClipboardHistoryRules.Search(history, "发票").Count == 1,
            "search matches note text");
        Check(ClipboardHistoryRules.Search(history, "工作").Count == 1,
            "search matches group names");
    }

    private static void TestClipboardClickActionAndMigration80()
    {
        Check(new ClipboardHistorySettings().ClickAction == ClipboardClickAction.DoubleClickPaste,
            "the click action defaults to double-click paste");
        var settings = new ClipboardHistorySettings { ClickAction = (ClipboardClickAction)99 };
        ClipboardHistoryRules.NormalizeSettings(settings);
        Check(settings.ClickAction == ClipboardClickAction.DoubleClickPaste,
            "an out-of-range click action normalizes back to double-click paste");

        // A pre-77 state file (group roster and click action both
        // absent or unnormalized) migrates to the current schema: the
        // roster is normalized, the click action arrives at the new default.
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-clipboard-migrate77-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"ClipboardHistory":{"Enabled":true,"PersistHistory":true,"Groups":[" 工作 ","工作",""]}}""");
            var migrated = store.Load();
            Check(migrated.SchemaVersion == AppState.CurrentSchemaVersion,
                "a pre-77 state file migrates to the current schema");
            Check(migrated.ClipboardHistory.Groups.SequenceEqual(new[] { "工作" }),
                "migration normalizes the group roster");
            Check(migrated.ClipboardHistory.ClickAction == ClipboardClickAction.DoubleClickPaste,
                "migration defaults the click action to double-click paste");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestZeroAlphaClassification()
    {
        // Builds a BGRA buffer; fill receives (index, b, g, r, a) per pixel.
        static byte[] Buffer(int width, int height, int stride, Func<int, (byte B, byte G, byte R, byte A)> fill)
        {
            var pixels = new byte[stride * height];
            for (var i = 0; i < width * height; i++)
            {
                var (b, g, r, a) = fill(i);
                var offset = i / width * stride + i % width * 4;
                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = a;
            }
            return pixels;
        }

        // Fully opaque picture: normal.
        var opaque = Buffer(8, 8, 32, _ => (10, 20, 30, (byte)255));
        Check(ClipboardImageRules.ClassifyBgra32(opaque, 8, 8, 32) == BgraAlphaClass.Normal,
            "全不透明图应判 Normal");

        // Honest transparency (one translucent pixel among zero-alpha
        // ones, RGB present): still normal — never to be flattened.
        var honest = Buffer(8, 8, 32, i => i == 5 ? ((byte)10, (byte)20, (byte)30, (byte)128) : ((byte)10, (byte)20, (byte)30, (byte)0));
        Check(ClipboardImageRules.ClassifyBgra32(honest, 8, 8, 32) == BgraAlphaClass.Normal,
            "带真实透明度的图应判 Normal");

        // The broken form: alpha all zero, RGB carries a picture.
        var broken = Buffer(8, 8, 32, _ => (10, 20, 30, (byte)0));
        Check(ClipboardImageRules.ClassifyBgra32(broken, 8, 8, 32) == BgraAlphaClass.ZeroAlphaWithContent,
            "Alpha 全零且 RGB 有内容应判 ZeroAlphaWithContent");

        // Alpha all zero and RGB all zero: genuinely blank.
        var blank = Buffer(8, 8, 32, _ => (0, 0, 0, (byte)0));
        Check(ClipboardImageRules.ClassifyBgra32(blank, 8, 8, 32) == BgraAlphaClass.ZeroAlphaBlank,
            "Alpha 与 RGB 全零应判 ZeroAlphaBlank");

        // A single non-zero alpha hiding past the sampled pixels (the
        // last pixel of a large image) must still classify Normal:
        // flattening is only allowed after the full scan confirms.
        var needle = Buffer(200, 200, 800, i => i == 200 * 200 - 1 ? ((byte)10, (byte)20, (byte)30, (byte)255) : ((byte)10, (byte)20, (byte)30, (byte)0));
        Check(ClipboardImageRules.ClassifyBgra32(needle, 200, 200, 800) == BgraAlphaClass.Normal,
            "仅最后一像素带 Alpha 也应判 Normal（全量确认）");

        // Row padding is not pixels: garbage in the pad bytes must not
        // count as content or alpha.
        var padded = Buffer(3, 4, 16, _ => (0, 0, 0, (byte)0));
        for (var y = 0; y < 4; y++)
        {
            for (var p = 12; p < 16; p++)
            {
                padded[y * 16 + p] = 0xFF;
            }
        }
        Check(ClipboardImageRules.ClassifyBgra32(padded, 3, 4, 16) == BgraAlphaClass.ZeroAlphaBlank,
            "行填充字节不应影响判定");

        // Unverifiable geometry classifies Normal, never "broken".
        Check(ClipboardImageRules.ClassifyBgra32(broken, 8, 8, 16) == BgraAlphaClass.Normal,
            "stride 小于行宽应判 Normal");
        Check(ClipboardImageRules.ClassifyBgra32(new byte[10], 8, 8, 32) == BgraAlphaClass.Normal,
            "缓冲区不足应判 Normal");
        Check(ClipboardImageRules.ClassifyBgra32(broken, 0, 8, 32) == BgraAlphaClass.Normal,
            "零宽应判 Normal");
    }

    private static void TestZeroAlphaFlatten()
    {
        // Same buffer builder as the classification test.
        static byte[] Buffer(int width, int height, int stride, Func<int, (byte B, byte G, byte R, byte A)> fill)
        {
            var pixels = new byte[stride * height];
            for (var i = 0; i < width * height; i++)
            {
                var (b, g, r, a) = fill(i);
                var offset = i / width * stride + i % width * 4;
                pixels[offset] = b;
                pixels[offset + 1] = g;
                pixels[offset + 2] = r;
                pixels[offset + 3] = a;
            }
            return pixels;
        }

        // The broken form is repaired in place: returns true, every
        // alpha forced opaque, RGB untouched, and the repaired buffer
        // reclassifies as a normal image.
        var broken = Buffer(8, 8, 32, _ => (10, 20, 30, (byte)0));
        Check(ClipboardImageRules.TryFlattenZeroAlpha(broken, 8, 8, 32),
            "坏形图应被修复并返回 true");
        var repairedOk = true;
        for (var i = 0; i < 64; i++)
        {
            var offset = i * 4;
            repairedOk &= broken[offset] == 10 && broken[offset + 1] == 20
                && broken[offset + 2] == 30 && broken[offset + 3] == 255;
        }
        Check(repairedOk, "修复后 RGB 应原样保留、Alpha 应全为 255");
        Check(ClipboardImageRules.ClassifyBgra32(broken, 8, 8, 32) == BgraAlphaClass.Normal,
            "修复后的图应重判为 Normal");

        // Everything else is left byte-for-byte untouched, with false
        // as the "nothing to rewrite" signal.
        var opaque = Buffer(8, 8, 32, _ => (10, 20, 30, (byte)255));
        var opaqueBefore = (byte[])opaque.Clone();
        Check(!ClipboardImageRules.TryFlattenZeroAlpha(opaque, 8, 8, 32)
            && opaque.AsSpan().SequenceEqual(opaqueBefore),
            "全不透明图不应被改动");

        var honest = Buffer(8, 8, 32, i => i == 5 ? ((byte)10, (byte)20, (byte)30, (byte)128) : ((byte)10, (byte)20, (byte)30, (byte)0));
        var honestBefore = (byte[])honest.Clone();
        Check(!ClipboardImageRules.TryFlattenZeroAlpha(honest, 8, 8, 32)
            && honest.AsSpan().SequenceEqual(honestBefore),
            "带真实透明度的图不应被改动");

        var blank = Buffer(8, 8, 32, _ => (0, 0, 0, (byte)0));
        var blankBefore = (byte[])blank.Clone();
        Check(!ClipboardImageRules.TryFlattenZeroAlpha(blank, 8, 8, 32)
            && blank.AsSpan().SequenceEqual(blankBefore),
            "真空白图不应被改动");

        // Row padding is not pixels: padding bytes survive a repair.
        var padded = Buffer(3, 4, 16, _ => (10, 20, 30, (byte)0));
        for (var y = 0; y < 4; y++)
        {
            for (var p = 12; p < 16; p++)
            {
                padded[y * 16 + p] = 0xFF;
            }
        }
        Check(ClipboardImageRules.TryFlattenZeroAlpha(padded, 3, 4, 16),
            "带行填充的坏形图应被修复");
        var paddedOk = true;
        for (var y = 0; y < 4; y++)
        {
            for (var p = 12; p < 16; p++)
            {
                paddedOk &= padded[y * 16 + p] == 0xFF;
            }
            for (var x = 0; x < 3; x++)
            {
                paddedOk &= padded[y * 16 + x * 4 + 3] == 255;
            }
        }
        Check(paddedOk, "修复不应触碰行填充字节、像素 Alpha 应全为 255");

        // Unverifiable geometry: no repair, no writes.
        var narrow = Buffer(8, 8, 32, _ => (10, 20, 30, (byte)0));
        var narrowBefore = (byte[])narrow.Clone();
        Check(!ClipboardImageRules.TryFlattenZeroAlpha(narrow, 8, 8, 16)
            && narrow.AsSpan().SequenceEqual(narrowBefore),
            "几何不可验证时不应改动缓冲区");
    }

    private static void TestClipboardGap81Settings()
    {
        var fresh = new ClipboardHistorySettings();
        Check(fresh.ImageMaxHeightPx == 64, "the image band cap defaults to 64 px (EcoPaste's image_max_height)");
        Check(fresh.ConfirmDelete, "delete confirmation defaults to on");
        Check(!fresh.AllowDeleteFavorites && !fresh.AllowDeletePinned,
            "favourites and pins are protected from manual deletion by default");

        var low = new ClipboardHistorySettings { ImageMaxHeightPx = 1 };
        ClipboardHistoryRules.NormalizeSettings(low);
        Check(low.ImageMaxHeightPx == ClipboardHistorySettings.MinImageMaxHeightPx,
            "a band cap below the floor clamps up");
        var high = new ClipboardHistorySettings { ImageMaxHeightPx = 9999 };
        ClipboardHistoryRules.NormalizeSettings(high);
        Check(high.ImageMaxHeightPx == ClipboardHistorySettings.MaxImageMaxHeightPx,
            "a band cap above the ceiling clamps down");
    }

    private static void TestClipboardDeleteProtection()
    {
        var plain = TextEntry("plain");
        var favourite = TextEntry("favourite");
        favourite.IsFavorite = true;
        var pinned = TextEntry("pinned");
        pinned.IsPinned = true;
        var both = TextEntry("both");
        both.IsFavorite = true;
        both.IsPinned = true;

        var settings = new ClipboardHistorySettings();
        Check(ClipboardHistoryRules.CanDelete(plain, settings), "an ordinary entry is deletable");
        Check(!ClipboardHistoryRules.CanDelete(favourite, settings),
            "a favourite is protected until the owner allows deleting favourites");
        Check(!ClipboardHistoryRules.CanDelete(pinned, settings),
            "a pin is protected until the owner allows deleting pins");

        settings.AllowDeleteFavorites = true;
        Check(ClipboardHistoryRules.CanDelete(favourite, settings),
            "allowing favourite deletion unprotects a favourite");
        Check(!ClipboardHistoryRules.CanDelete(both, settings),
            "an entry that is both still needs the pin allowance too");
        settings.AllowDeletePinned = true;
        Check(ClipboardHistoryRules.CanDelete(both, settings),
            "with both allowances on, a favourite pin is deletable");
        Check(ClipboardHistoryRules.CanDelete(pinned, settings),
            "allowing pin deletion unprotects a pin");
    }

    private static void TestClipboardClearProtection()
    {
        List<ClipboardHistoryEntry> Build()
        {
            var plain = TextEntry("plain");
            var favourite = TextEntry("favourite");
            favourite.IsFavorite = true;
            var pinned = TextEntry("pinned");
            pinned.IsPinned = true;
            var both = TextEntry("both");
            both.IsFavorite = true;
            both.IsPinned = true;
            return [plain, favourite, pinned, both];
        }

        var kept = Build();
        var removed = ClipboardHistoryRules.ClearEntries(kept, includeFavorites: false, includePinned: false);
        Check(removed == 1 && kept.Count == 3 && kept[0].Text == "favourite",
            "a default clear removes only the ordinary entries");

        kept = Build();
        removed = ClipboardHistoryRules.ClearEntries(kept, includeFavorites: true, includePinned: false);
        Check(removed == 2 && kept.Count == 2 && kept.All(entry => entry.IsPinned),
            "opting into favourites still spares the pins");

        kept = Build();
        removed = ClipboardHistoryRules.ClearEntries(kept, includeFavorites: true, includePinned: true);
        Check(removed == 4 && kept.Count == 0, "opting into both clears everything");
    }

    private static void TestClipboardFavoriteModeFilter()
    {
        var favouriteImage = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Image,
            Preview = "图片",
            ContentHash = "fav-image",
            IsFavorite = true
        };
        var plainImage = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Image,
            Preview = "图片",
            ContentHash = "plain-image"
        };
        var favouriteText = TextEntry("favourite text");
        favouriteText.IsFavorite = true;
        var history = new List<ClipboardHistoryEntry> { favouriteImage, plainImage, favouriteText };

        // 收藏 is a mode of the one filter, not a range stacked on
        // top: the mode alone decides, across every kind.
        var favourites = ClipboardHistoryRules.Filter(
            history, null, ClipboardKindFilter.Favorite, null);
        Check(favourites.Count == 2 && favourites.All(entry => entry.IsFavorite),
            "the favourites mode holds favourite entries only, of every kind");
        // Selecting a kind replaces the mode instead of narrowing
        // it: under 图片 the plain image is back and the favourite
        // text is gone — one value is in force, never two.
        var allImages = ClipboardHistoryRules.Filter(
            history, null, ClipboardKindFilter.Image, null);
        Check(allImages.Count == 2 && allImages.All(entry => entry.Kind == ClipboardHistoryEntryKind.Image),
            "the image mode holds every image, favourite or not");
    }

    private static void TestMigrationToCurrent()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-clipboard-migrate77-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"ClipboardHistory":{"Enabled":true,"PersistHistory":true}}""");
            var migrated = store.Load();
            Check(migrated.SchemaVersion == AppState.CurrentSchemaVersion, "a pre-77 state file migrates to the current schema");
            Check(migrated.ClipboardHistory.ImageMaxHeightPx == 64,
                "migration defaults the image band cap to 64 px");
            Check(migrated.ClipboardHistory.ConfirmDelete
                && !migrated.ClipboardHistory.AllowDeleteFavorites
                && !migrated.ClipboardHistory.AllowDeletePinned,
                "migration defaults the delete protection (confirm on, keepsakes protected)");
            Check(migrated.ClipboardHistory.FormatPriority[0] == ClipboardHistoryEntryKind.Files,
                "a state file without a stored priority reads back with files first");

            // A priority the owner rearranged before the migration is
            // stored in the file and must survive it untouched.
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"ClipboardHistory":{"FormatPriority":[3,4,0,2,1]}}""");
            var rearranged = store.Load();
            Check(rearranged.ClipboardHistory.FormatPriority[0] == ClipboardHistoryEntryKind.Html,
                "an owner-rearranged priority survives the migration (only the default changed)");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestMigrationCompactCount()
    {
        Check(new ClipboardHistorySettings().CompactDisplayCount == 3,
            "the compact display count defaults to 3 (the count the card face has always shown)");
        var settings = new ClipboardHistorySettings { CompactDisplayCount = 99 };
        ClipboardHistoryRules.NormalizeSettings(settings);
        Check(settings.CompactDisplayCount == ClipboardHistorySettings.MaxCompactDisplayCount,
            "an over-range compact count clamps to the maximum");
        settings.CompactDisplayCount = 0;
        ClipboardHistoryRules.NormalizeSettings(settings);
        Check(settings.CompactDisplayCount == ClipboardHistorySettings.MinCompactDisplayCount,
            "an under-range compact count clamps to the minimum");

        var directory = Path.Combine(Path.GetTempPath(), $"BingLan-clipboard-migrate77-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(directory);
            var store = new LocalStateStore(directory);
            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"ClipboardHistory":{"Enabled":true,"PersistHistory":true}}""");
            var migrated = store.Load();
            Check(migrated.SchemaVersion == 77, "a 76 state file migrates to schema 77");
            Check(migrated.ClipboardHistory.CompactDisplayCount == 3,
                "migration defaults the compact display count to 3");

            File.WriteAllText(store.StatePath,
                """{"SchemaVersion":76,"ClipboardHistory":{"CompactDisplayCount":7}}""");
            var stored = store.Load();
            Check(stored.ClipboardHistory.CompactDisplayCount == 7,
                "a stored compact display count survives the migration");
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    private static void TestClipboardCategoryPartition()
    {
        var plain = TextEntry("一段普通文字");
        var link = TextEntry("https://example.com/docs?page=1");
        var htmlLink = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Html,
            Text = "https://example.org/spec",
            Preview = "https://example.org/spec",
            ContentHash = "html-link"
        };
        var favImage = new ClipboardHistoryEntry
        {
            Kind = ClipboardHistoryEntryKind.Image,
            Preview = "图片",
            ContentHash = "fav-image",
            IsFavorite = true
        };
        var pinnedText = TextEntry("钉住的文字");
        pinnedText.IsPinned = true;
        var history = new List<ClipboardHistoryEntry> { plain, link, htmlLink, favImage, pinnedText };

        // The partition: a link entry answers to 链接 alone, never
        // to 文本 — and a text-family entry is always in exactly one
        // of the two.
        Check(ClipboardHistoryRules.IsLinkEntry(link) && ClipboardHistoryRules.IsLinkEntry(htmlLink),
            "URL-bodied text entries (plain and HTML alike) are link entries");
        Check(!ClipboardHistoryRules.IsLinkEntry(plain) && !ClipboardHistoryRules.IsLinkEntry(favImage),
            "plain text and images are not link entries");
        var texts = ClipboardHistoryRules.Filter(history, null, ClipboardKindFilter.Text, null);
        Check(texts.Count == 2 && texts.All(entry => !ClipboardHistoryRules.IsLinkEntry(entry)),
            "the 文本 category holds non-link text only");
        var links = ClipboardHistoryRules.Filter(history, null, ClipboardKindFilter.Links, null);
        Check(links.Count == 2 && links.All(ClipboardHistoryRules.IsLinkEntry),
            "the 链接 category holds link entries only");

        // 收藏 and 置顶 are modes of the same single filter value:
        // each holds exactly its own marked entries — the pinned
        // text does not leak into 收藏， the favourite image does
        // not leak into 置顶 — because only one value is in force.
        var favourites = ClipboardHistoryRules.Filter(history, null, ClipboardKindFilter.Favorite, null);
        Check(favourites.Count == 1 && favourites.All(entry => entry.IsFavorite),
            "the 收藏 mode holds favourite entries only");
        var pinned = ClipboardHistoryRules.Filter(history, null, ClipboardKindFilter.Pinned, null);
        Check(pinned.Count == 1 && pinned.All(entry => entry.IsPinned),
            "the 置顶 mode holds pinned entries only");
        // And a kind mode replaces a mark mode outright: under 图片
        // the favourite image shows by kind, not by its star.
        var images = ClipboardHistoryRules.Filter(history, null, ClipboardKindFilter.Image, null);
        Check(images.Count == 1 && images[0].ContentHash == "fav-image",
            "the 图片 mode holds images regardless of their marks");

        // The empty-state decision: no narrowing at all is the only
        // "truly empty" case; any dimension counts as a filter.
        Check(!ClipboardHistoryRules.IsFilterActive(null, ClipboardKindFilter.All, null),
            "no dimension set means no filter is active");
        Check(ClipboardHistoryRules.IsFilterActive(null, ClipboardKindFilter.Links, null)
            && ClipboardHistoryRules.IsFilterActive(null, ClipboardKindFilter.Favorite, null)
            && ClipboardHistoryRules.IsFilterActive("x", ClipboardKindFilter.All, null)
            && ClipboardHistoryRules.IsFilterActive(null, ClipboardKindFilter.All, ""),
            "a filter value, a query or a group each count as an active filter");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("ClipboardHost check failed: " + message);
        }
    }
}
