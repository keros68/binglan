#include <windows.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Media.Control.h>

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstdint>
#include <cstring>
#include <deque>
#include <memory>
#include <mutex>
#include <thread>

namespace
{
    using winrt::Windows::Foundation::AsyncStatus;
    using winrt::Windows::Foundation::DateTime;
    using winrt::Windows::Foundation::TimeSpan;
    using winrt::Windows::Media::Control::GlobalSystemMediaTransportControlsSession;
    using winrt::Windows::Media::Control::GlobalSystemMediaTransportControlsSessionManager;
    using winrt::Windows::Media::Control::GlobalSystemMediaTransportControlsSessionPlaybackStatus;

    constexpr size_t kTextBufferChars = 256;
    constexpr int64_t kFileTimeUnixEpochTicks = 116444736000000000LL;
    constexpr int64_t kTicksPerMillisecond = 10000LL;

    constexpr int32_t kCommandTogglePlayPause = 1;
    constexpr int32_t kCommandNext = 2;
    constexpr int32_t kCommandPrevious = 3;

    constexpr uint32_t kRefreshSessionBit = 1u << 0;
    constexpr uint32_t kRefreshMediaPropsBit = 1u << 1;
    constexpr uint32_t kRefreshPlaybackBit = 1u << 2;
    constexpr uint32_t kRefreshTimelineBit = 1u << 3;

    constexpr size_t kMaxQueuedCommands = 16;

    using BingLanSmtcChangedCallback = void(__stdcall*)(void* context);

    struct BingLanSmtcSnapshot
    {
        uint32_t structSize;
        int32_t hasSession;
        int32_t playbackStatus;
        int32_t reserved;
        int64_t positionMs;
        int64_t durationMs;
        int64_t timelineUpdatedUtcMs;
        wchar_t title[kTextBufferChars];
        wchar_t artist[kTextBufferChars];
        wchar_t album[kTextBufferChars];
        wchar_t appId[kTextBufferChars];
    };

    static_assert(sizeof(BingLanSmtcSnapshot) == 2088, "Unexpected BingLanSmtcSnapshot ABI size.");

    struct MtaApartmentGuard
    {
        bool initialized = false;

        MtaApartmentGuard() noexcept
        {
            try
            {
                winrt::init_apartment(winrt::apartment_type::multi_threaded);
                initialized = true;
            }
            catch (...)
            {
                initialized = false;
            }
        }

        ~MtaApartmentGuard() noexcept
        {
            if (initialized)
            {
                winrt::uninit_apartment();
            }
        }

        MtaApartmentGuard(MtaApartmentGuard const&) = delete;
        MtaApartmentGuard& operator=(MtaApartmentGuard const&) = delete;
    };

    std::mutex g_lifecycleMutex;
    std::mutex g_snapshotMutex;
    std::mutex g_queueMutex;
    std::condition_variable g_queueCv;

    std::thread g_workerThread;
    std::atomic<bool> g_running{ false };
    std::atomic<bool> g_stopRequested{ false };
    std::atomic<uint64_t> g_activeGeneration{ 0 };

    uint32_t g_pendingRefreshBits = 0;
    std::deque<int32_t> g_pendingCommands;

    BingLanSmtcChangedCallback g_callback = nullptr;
    void* g_callbackContext = nullptr;
    BingLanSmtcSnapshot g_snapshot{};

    BingLanSmtcSnapshot MakeEmptySnapshot() noexcept
    {
        BingLanSmtcSnapshot empty{};
        empty.structSize = sizeof(BingLanSmtcSnapshot);
        return empty;
    }

    int64_t NowUtcMilliseconds() noexcept
    {
        FILETIME ft{};
        GetSystemTimeAsFileTime(&ft);
        const uint64_t raw = (static_cast<uint64_t>(ft.dwHighDateTime) << 32) | static_cast<uint64_t>(ft.dwLowDateTime);
        const int64_t ticks = static_cast<int64_t>(raw);
        return ticks > kFileTimeUnixEpochTicks ? (ticks - kFileTimeUnixEpochTicks) / kTicksPerMillisecond : 0;
    }

    int64_t DateTimeToUtcMilliseconds(DateTime value) noexcept
    {
        const int64_t ticks = value.time_since_epoch().count();
        if (ticks <= kFileTimeUnixEpochTicks)
        {
            return NowUtcMilliseconds();
        }
        return (ticks - kFileTimeUnixEpochTicks) / kTicksPerMillisecond;
    }

    int64_t TimeSpanToMilliseconds(TimeSpan value) noexcept
    {
        const int64_t ms = value.count() / kTicksPerMillisecond;
        return ms < 0 ? 0 : ms;
    }

    void CopyWideString(wchar_t (&dest)[kTextBufferChars], winrt::hstring const& source) noexcept
    {
        std::memset(dest, 0, sizeof(dest));
        if (source.empty())
        {
            return;
        }

        const size_t sourceLen = static_cast<size_t>(source.size());
        size_t count = sourceLen < (kTextBufferChars - 1) ? sourceLen : (kTextBufferChars - 1);
        if (count > 0 && IS_HIGH_SURROGATE(source.c_str()[count - 1]))
        {
            --count;
        }
        if (count > 0)
        {
            std::wmemcpy(dest, source.c_str(), count);
        }
        dest[count] = L'\0';
    }

    template <typename TAsync>
    bool WaitAsyncWithStop(TAsync const& operation, int maxWaitMs = 2000) noexcept
    {
        constexpr int kSliceMs = 50;
        try
        {
            // An operation's Completed handler may be assigned only once (wait_for assigns
            // one on every call), so a single handler signals an event and the loop waits on
            // that event in slices while it watches the stop flag. The event is shared with
            // the handler, which can still run after this function has given up.
            auto done = std::make_shared<winrt::handle>(
                winrt::check_pointer(::CreateEventW(nullptr, TRUE, FALSE, nullptr)));
            operation.Completed([done](auto&&, AsyncStatus) noexcept { ::SetEvent(done->get()); });
            for (int elapsed = 0; elapsed < maxWaitMs; elapsed += kSliceMs)
            {
                if (g_stopRequested.load(std::memory_order_acquire))
                {
                    break;
                }
                if (::WaitForSingleObject(done->get(), static_cast<DWORD>(kSliceMs)) == WAIT_OBJECT_0)
                {
                    return operation.Status() == AsyncStatus::Completed;
                }
            }
        }
        catch (...)
        {
            return false;
        }

        try { operation.Cancel(); } catch (...) {}
        return false;
    }

    void SignalRefreshFromEvent(uint64_t generation, uint32_t refreshBit) noexcept
    {
        if (g_stopRequested.load(std::memory_order_acquire)
            || g_activeGeneration.load(std::memory_order_acquire) != generation)
        {
            return;
        }

        {
            std::lock_guard<std::mutex> lock(g_queueMutex);
            if (g_stopRequested.load(std::memory_order_acquire)
                || g_activeGeneration.load(std::memory_order_acquire) != generation)
            {
                return;
            }
            g_pendingRefreshBits |= refreshBit;
        }
        g_queueCv.notify_one();
    }

    void PublishSnapshot(BingLanSmtcSnapshot const& next, BingLanSmtcChangedCallback callback, void* context) noexcept
    {
        bool changed = false;
        {
            std::lock_guard<std::mutex> lock(g_snapshotMutex);
            if (std::memcmp(&g_snapshot, &next, sizeof(BingLanSmtcSnapshot)) != 0)
            {
                g_snapshot = next;
                changed = true;
            }
        }

        if (changed && callback != nullptr && !g_stopRequested.load(std::memory_order_acquire))
        {
            try
            {
                callback(context);
            }
            catch (...)
            {
            }
        }
    }

    void ReadPlaybackAndTimeline(GlobalSystemMediaTransportControlsSession const& session, BingLanSmtcSnapshot& snapshot) noexcept
    {
        try
        {
            if (auto playback = session.GetPlaybackInfo())
            {
                snapshot.playbackStatus = static_cast<int32_t>(playback.PlaybackStatus());
            }
        }
        catch (...)
        {
        }

        try
        {
            if (auto timeline = session.GetTimelineProperties())
            {
                snapshot.positionMs = TimeSpanToMilliseconds(timeline.Position());
                snapshot.durationMs = TimeSpanToMilliseconds(timeline.EndTime());
                snapshot.timelineUpdatedUtcMs = DateTimeToUtcMilliseconds(timeline.LastUpdatedTime());
            }
        }
        catch (...)
        {
        }
    }

    void ReadMediaProperties(GlobalSystemMediaTransportControlsSession const& session, BingLanSmtcSnapshot& snapshot) noexcept
    {
        try
        {
            auto op = session.TryGetMediaPropertiesAsync();
            if (!WaitAsyncWithStop(op, 2000))
            {
                return;
            }

            if (auto props = op.GetResults())
            {
                // Intentionally omit props.Thumbnail() to avoid allocating album-art streams.
                CopyWideString(snapshot.title, props.Title());
                CopyWideString(snapshot.artist, props.Artist());
                CopyWideString(snapshot.album, props.AlbumTitle());
            }
        }
        catch (...)
        {
        }
    }

    void ExecuteMediaCommand(GlobalSystemMediaTransportControlsSession const& session, int32_t command) noexcept
    {
        if (!session)
        {
            return;
        }

        try
        {
            switch (command)
            {
            case kCommandTogglePlayPause:
            {
                auto op = session.TryTogglePlayPauseAsync();
                bool handled = false;
                if (WaitAsyncWithStop(op, 1500))
                {
                    handled = op.GetResults();
                }

                if (!handled && !g_stopRequested.load(std::memory_order_acquire))
                {
                    const auto playback = session.GetPlaybackInfo();
                    const bool isPlaying = playback != nullptr
                        && playback.PlaybackStatus() == GlobalSystemMediaTransportControlsSessionPlaybackStatus::Playing;
                    auto fallbackOp = isPlaying ? session.TryPauseAsync() : session.TryPlayAsync();
                    (void)WaitAsyncWithStop(fallbackOp, 1500);
                }
                break;
            }
            case kCommandNext:
            {
                auto op = session.TrySkipNextAsync();
                (void)WaitAsyncWithStop(op, 1500);
                break;
            }
            case kCommandPrevious:
            {
                auto op = session.TrySkipPreviousAsync();
                (void)WaitAsyncWithStop(op, 1500);
                break;
            }
            default:
                break;
            }
        }
        catch (...)
        {
        }
    }

    void WorkerLoop(uint64_t generation, BingLanSmtcChangedCallback callback, void* context) noexcept
    {
        MtaApartmentGuard apartment;
        if (!apartment.initialized)
        {
            return;
        }

        GlobalSystemMediaTransportControlsSessionManager manager{ nullptr };
        winrt::event_token currentSessionToken{};
        bool hasCurrentSessionToken = false;

        GlobalSystemMediaTransportControlsSession currentSession{ nullptr };
        winrt::event_token mediaPropsToken{};
        winrt::event_token playbackToken{};
        winrt::event_token timelineToken{};
        bool hasMediaPropsToken = false;
        bool hasPlaybackToken = false;
        bool hasTimelineToken = false;

        auto detachSession = [&]() noexcept
        {
            if (currentSession)
            {
                if (hasMediaPropsToken)
                {
                    try { currentSession.MediaPropertiesChanged(mediaPropsToken); } catch (...) {}
                    hasMediaPropsToken = false;
                }
                if (hasPlaybackToken)
                {
                    try { currentSession.PlaybackInfoChanged(playbackToken); } catch (...) {}
                    hasPlaybackToken = false;
                }
                if (hasTimelineToken)
                {
                    try { currentSession.TimelinePropertiesChanged(timelineToken); } catch (...) {}
                    hasTimelineToken = false;
                }
                currentSession = nullptr;
            }
        };

        auto detachAll = [&]() noexcept
        {
            detachSession();
            if (manager)
            {
                if (hasCurrentSessionToken)
                {
                    try { manager.CurrentSessionChanged(currentSessionToken); } catch (...) {}
                    hasCurrentSessionToken = false;
                }
                manager = nullptr;
            }
        };

        BingLanSmtcSnapshot localSnapshot = MakeEmptySnapshot();

        auto attachCurrentSession = [&]() noexcept
        {
            detachSession();
            localSnapshot = MakeEmptySnapshot();

            if (!manager || g_stopRequested.load(std::memory_order_acquire))
            {
                PublishSnapshot(localSnapshot, callback, context);
                return;
            }

            try
            {
                currentSession = manager.GetCurrentSession();
            }
            catch (...)
            {
                currentSession = nullptr;
            }

            if (!currentSession)
            {
                PublishSnapshot(localSnapshot, callback, context);
                return;
            }

            try
            {
                mediaPropsToken = currentSession.MediaPropertiesChanged(
                    [generation](auto const&, auto const&) noexcept
                    {
                        SignalRefreshFromEvent(generation, kRefreshMediaPropsBit);
                    });
                hasMediaPropsToken = true;

                playbackToken = currentSession.PlaybackInfoChanged(
                    [generation](auto const&, auto const&) noexcept
                    {
                        SignalRefreshFromEvent(generation, kRefreshPlaybackBit);
                    });
                hasPlaybackToken = true;

                timelineToken = currentSession.TimelinePropertiesChanged(
                    [generation](auto const&, auto const&) noexcept
                    {
                        SignalRefreshFromEvent(generation, kRefreshTimelineBit);
                    });
                hasTimelineToken = true;
            }
            catch (...)
            {
                detachSession();
                localSnapshot = MakeEmptySnapshot();
                PublishSnapshot(localSnapshot, callback, context);
                return;
            }

            localSnapshot.hasSession = 1;
            try
            {
                CopyWideString(localSnapshot.appId, currentSession.SourceAppUserModelId());
            }
            catch (...)
            {
            }

            ReadPlaybackAndTimeline(currentSession, localSnapshot);
            ReadMediaProperties(currentSession, localSnapshot);
            PublishSnapshot(localSnapshot, callback, context);
        };

        try
        {
            auto requestOp = GlobalSystemMediaTransportControlsSessionManager::RequestAsync();
            if (WaitAsyncWithStop(requestOp, 4000))
            {
                manager = requestOp.GetResults();
            }
        }
        catch (...)
        {
            manager = nullptr;
        }

        if (manager && !g_stopRequested.load(std::memory_order_acquire))
        {
            try
            {
                currentSessionToken = manager.CurrentSessionChanged(
                    [generation](auto const&, auto const&) noexcept
                    {
                        SignalRefreshFromEvent(generation, kRefreshSessionBit);
                    });
                hasCurrentSessionToken = true;
            }
            catch (...)
            {
                hasCurrentSessionToken = false;
            }

            attachCurrentSession();
        }

        while (!g_stopRequested.load(std::memory_order_acquire))
        {
            uint32_t refreshBits = 0;
            std::deque<int32_t> commands;

            {
                std::unique_lock<std::mutex> lock(g_queueMutex);
                g_queueCv.wait(lock, []() noexcept
                {
                    return g_stopRequested.load(std::memory_order_acquire)
                        || g_pendingRefreshBits != 0
                        || !g_pendingCommands.empty();
                });

                if (g_stopRequested.load(std::memory_order_acquire))
                {
                    break;
                }

                refreshBits = g_pendingRefreshBits;
                g_pendingRefreshBits = 0;
                commands.swap(g_pendingCommands);
            }

            for (const int32_t command : commands)
            {
                if (g_stopRequested.load(std::memory_order_acquire))
                {
                    break;
                }
                ExecuteMediaCommand(currentSession, command);
            }

            if (g_stopRequested.load(std::memory_order_acquire))
            {
                break;
            }

            if ((refreshBits & kRefreshSessionBit) != 0)
            {
                attachCurrentSession();
            }
            else if (currentSession && refreshBits != 0)
            {
                if ((refreshBits & kRefreshMediaPropsBit) != 0)
                {
                    ReadMediaProperties(currentSession, localSnapshot);
                    ReadPlaybackAndTimeline(currentSession, localSnapshot);
                }
                else if ((refreshBits & (kRefreshPlaybackBit | kRefreshTimelineBit)) != 0)
                {
                    ReadPlaybackAndTimeline(currentSession, localSnapshot);
                }

                PublishSnapshot(localSnapshot, callback, context);
            }
        }

        detachAll();
    }

    void ShutdownLocked() noexcept
    {
        if (!g_running.load(std::memory_order_acquire) && !g_workerThread.joinable())
        {
            return;
        }

        g_activeGeneration.fetch_add(1, std::memory_order_acq_rel);
        g_stopRequested.store(true, std::memory_order_release);

        {
            std::lock_guard<std::mutex> lock(g_queueMutex);
            g_pendingRefreshBits = 0;
            g_pendingCommands.clear();
        }
        g_queueCv.notify_all();

        if (g_workerThread.joinable())
        {
            if (g_workerThread.get_id() != std::this_thread::get_id())
            {
                g_workerThread.join();
            }
            else
            {
                g_workerThread.detach();
            }
        }

        g_running.store(false, std::memory_order_release);
        g_callback = nullptr;
        g_callbackContext = nullptr;

        {
            std::lock_guard<std::mutex> lock(g_snapshotMutex);
            g_snapshot = MakeEmptySnapshot();
        }
    }
}

extern "C" __declspec(dllexport) HRESULT __stdcall BingLanSmtc_Start(
    BingLanSmtcChangedCallback callback,
    void* context) noexcept
{
    std::lock_guard<std::mutex> lifecycleLock(g_lifecycleMutex);

    if (g_running.load(std::memory_order_acquire) || g_workerThread.joinable())
    {
        ShutdownLocked();
    }

    {
        std::lock_guard<std::mutex> snapshotLock(g_snapshotMutex);
        g_snapshot = MakeEmptySnapshot();
    }
    {
        std::lock_guard<std::mutex> queueLock(g_queueMutex);
        g_pendingRefreshBits = 0;
        g_pendingCommands.clear();
    }

    g_callback = callback;
    g_callbackContext = context;
    g_stopRequested.store(false, std::memory_order_release);
    const uint64_t generation = g_activeGeneration.fetch_add(1, std::memory_order_acq_rel) + 1;

    try
    {
        g_workerThread = std::thread(WorkerLoop, generation, callback, context);
        g_running.store(true, std::memory_order_release);
        return S_OK;
    }
    catch (...)
    {
        g_stopRequested.store(true, std::memory_order_release);
        g_running.store(false, std::memory_order_release);
        g_callback = nullptr;
        g_callbackContext = nullptr;
        return E_FAIL;
    }
}

extern "C" __declspec(dllexport) HRESULT __stdcall BingLanSmtc_GetSnapshot(
    BingLanSmtcSnapshot* outSnapshot) noexcept
{
    if (outSnapshot == nullptr)
    {
        return E_POINTER;
    }

    if (outSnapshot->structSize != 0 && outSnapshot->structSize != sizeof(BingLanSmtcSnapshot))
    {
        return E_INVALIDARG;
    }

    std::lock_guard<std::mutex> lock(g_snapshotMutex);
    *outSnapshot = g_snapshot;
    outSnapshot->structSize = sizeof(BingLanSmtcSnapshot);
    return S_OK;
}

extern "C" __declspec(dllexport) HRESULT __stdcall BingLanSmtc_SendCommand(int32_t command) noexcept
{
    if (command != kCommandTogglePlayPause
        && command != kCommandNext
        && command != kCommandPrevious)
    {
        return E_INVALIDARG;
    }

    if (!g_running.load(std::memory_order_acquire) || g_stopRequested.load(std::memory_order_acquire))
    {
        return S_FALSE;
    }

    {
        std::lock_guard<std::mutex> lock(g_queueMutex);
        if (g_stopRequested.load(std::memory_order_acquire))
        {
            return S_FALSE;
        }
        if (g_pendingCommands.size() >= kMaxQueuedCommands)
        {
            g_pendingCommands.pop_front();
        }
        g_pendingCommands.push_back(command);
    }
    g_queueCv.notify_one();
    return S_OK;
}

extern "C" __declspec(dllexport) void __stdcall BingLanSmtc_Shutdown() noexcept
{
    std::lock_guard<std::mutex> lifecycleLock(g_lifecycleMutex);
    ShutdownLocked();
}
