#include <windows.h>
#include <ocidl.h>
#include <xamlom.h>
#undef GetCurrentTime
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Core.h>
#include <winrt/Windows.UI.Xaml.h>
#include <winrt/Windows.UI.Xaml.Media.h>
#include <winrt/Windows.UI.Xaml.Shapes.h>
#include <memory>
#include <mutex>
#include <string>
#include <unordered_map>
#include <utility>
#include <vector>

using namespace winrt;
using namespace Windows::UI::Xaml;

namespace
{
    constexpr GUID TapClass = { 0x561329cb, 0x595c, 0x4cd3, { 0xa8, 0x4f, 0x22, 0xa7, 0xe2, 0x91, 0x44, 0x81 } };
    constexpr LONG Protocol = 0x424c0001;
    constexpr LONG BlurProtocol = 0x424c0002;
    // Expected template or ownership changes are not a crash of the shared component.
    constexpr HRESULT BlurUnavailable = MAKE_HRESULT(SEVERITY_ERROR, FACILITY_ITF, 0x201);
    constexpr LONG ResidentProtocol = 0x424c5202;
    constexpr ULONGLONG LeaseMilliseconds = 5000;
    constexpr ULONGLONG RestoreWaitTimeoutMilliseconds = 3000;
    constexpr DWORD LeasePollMilliseconds = 250;
    constexpr wchar_t SessionPrefix[] = L"Local\\BingLan.Taskbar.Xaml.";
    constexpr size_t SessionNameCapacity = 100;

    constexpr LONG ResidentStarting = 0;
    constexpr LONG ResidentReady = 1;
    constexpr LONG ResidentBound = 2;
    constexpr LONG ResidentFailed = 3;

    ULONGLONG UnbiasedNowMilliseconds() noexcept
    {
        ULONGLONG unbiasedTime = 0;
        if (QueryUnbiasedInterruptTime(&unbiasedTime))
        {
            return unbiasedTime / 10000ULL;
        }
        return GetTickCount64();
    }

    // Fixed ABI shared with TaskbarXamlSession. No paths or executable commands cross it.
    struct alignas(8) State
    {
        LONG protocol;
        DWORD owner;
        volatile LONG requested;
        volatile LONG activeTargets;
        volatile LONG stopped;
        volatile LONG error;
        volatile LONG64 heartbeat;
    };
    static_assert(sizeof(State) == 32);

    // Fixed ABI shared with TaskbarXamlResident. A host hands over the name of its next
    // session mapping here; nothing else crosses it.
    struct alignas(8) Resident
    {
        LONG protocol;
        DWORD explorer;
        volatile LONG state;
        volatile LONG requestSeq;
        volatile LONG acceptedSeq;
        volatile LONG bindResult;
        wchar_t sessionName[SessionNameCapacity];
    };
    static_assert(sizeof(Resident) == 224);

    struct Session
    {
        HANDLE mapping = nullptr;
        HANDLE owner = nullptr;
        State* state = nullptr;
        bool blur = false;

        ~Session()
        {
            if (owner) CloseHandle(owner);
            if (state) UnmapViewOfFile(state);
            if (mapping) CloseHandle(mapping);
        }

        static std::shared_ptr<Session> Open(const std::wstring& name, HRESULT& result)
        {
            // The name stays inside this component's own corner of the object namespace.
            if (!name.starts_with(SessionPrefix) || name.size() >= SessionNameCapacity
                || name.find(L'\\', ARRAYSIZE(SessionPrefix) - 1) != std::wstring::npos)
            {
                result = E_INVALIDARG;
                return nullptr;
            }
            auto session = std::make_shared<Session>();
            session->mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name.c_str());
            if (!session->mapping)
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                return nullptr;
            }
            session->state = static_cast<State*>(MapViewOfFile(session->mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(State)));
            if (!session->state)
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                return nullptr;
            }
            const auto protocol = session->state->protocol;
            if (protocol != Protocol && protocol != BlurProtocol)
            {
                result = E_INVALIDARG;
                return nullptr;
            }
            session->blur = protocol == BlurProtocol;
            session->owner = OpenProcess(SYNCHRONIZE, FALSE, session->state->owner);
            if (!session->IsRequested())
            {
                // Nothing was armed for this session, so there is nothing to give back: a
                // host that already stopped gets its confirmation at once, and one that is
                // still waiting is told instead of being left to time out.
                if (InterlockedCompareExchange(&session->state->requested, 0, 0) != 0)
                {
                    session->Fail(HRESULT_FROM_WIN32(ERROR_CANCELLED));
                }
                InterlockedCompareExchange(&session->state->stopped, 1, 0);
                result = HRESULT_FROM_WIN32(ERROR_CANCELLED);
                return nullptr;
            }
            result = S_OK;
            return session;
        }

        bool IsRequested() const noexcept
        {
            if (!state || !owner || WaitForSingleObject(owner, 0) != WAIT_TIMEOUT) return false;
            const auto beat = static_cast<ULONGLONG>(InterlockedCompareExchange64(&state->heartbeat, 0, 0));
            const auto now = UnbiasedNowMilliseconds();
            const auto delta = now >= beat ? now - beat : beat - now;
            return InterlockedCompareExchange(&state->requested, 0, 0) == 1
                && delta < LeaseMilliseconds;
        }

        void Fail(HRESULT result) noexcept
        {
            if (state)
            {
                InterlockedCompareExchange(&state->error, result, S_OK);
                InterlockedExchange(&state->requested, 0);
            }
        }
    };

    // The rendezvous a later host uses to take over this Explorer's component without a
    // second InitializeXamlDiagnosticsEx call. It lives as long as Explorer does.
    struct ResidentChannel
    {
        HANDLE mapping = nullptr;
        HANDLE wake = nullptr;
        Resident* view = nullptr;

        ~ResidentChannel()
        {
            if (wake) CloseHandle(wake);
            if (view) UnmapViewOfFile(view);
            if (mapping) CloseHandle(mapping);
        }

        static std::shared_ptr<ResidentChannel> Create(HRESULT& result)
        {
            const auto explorer = GetCurrentProcessId();
            const auto name = std::wstring(SessionPrefix) + L"Resident." + std::to_wstring(explorer);
            auto channel = std::make_shared<ResidentChannel>();
            channel->mapping = CreateFileMappingW(INVALID_HANDLE_VALUE, nullptr, PAGE_READWRITE, 0, sizeof(Resident), name.c_str());
            const auto mappingError = GetLastError();
            if (!channel->mapping)
            {
                result = HRESULT_FROM_WIN32(mappingError);
                return nullptr;
            }
            // Another component already serves this Explorer; a second one must not subscribe.
            if (mappingError == ERROR_ALREADY_EXISTS)
            {
                result = HRESULT_FROM_WIN32(ERROR_ALREADY_EXISTS);
                return nullptr;
            }
            channel->view = static_cast<Resident*>(MapViewOfFile(channel->mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, sizeof(Resident)));
            if (!channel->view)
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                return nullptr;
            }
            channel->wake = CreateEventW(nullptr, FALSE, FALSE, (name + L".Wake").c_str());
            if (!channel->wake)
            {
                result = HRESULT_FROM_WIN32(GetLastError());
                return nullptr;
            }
            channel->view->explorer = explorer;
            InterlockedExchange(&channel->view->state, ResidentStarting);
            // Published last: a reader that sees the protocol sees the rest.
            InterlockedExchange(&channel->view->protocol, ResidentProtocol);
            result = S_OK;
            return channel;
        }

        void SetState(LONG state) noexcept { InterlockedExchange(&view->state, state); }

        // A request is pending while the host's sequence number is ahead of the answered one.
        bool TryReadRequest(LONG& sequence) const noexcept
        {
            sequence = InterlockedCompareExchange(&view->requestSeq, 0, 0);
            return sequence != InterlockedCompareExchange(&view->acceptedSeq, 0, 0);
        }

        // The host completes the name before it advances the sequence number. Reading the
        // number on both sides of the copy keeps a name and a number from different requests
        // from being paired.
        void ReadRequest(LONG& sequence, wchar_t (&name)[SessionNameCapacity]) const noexcept
        {
            do
            {
                sequence = InterlockedCompareExchange(&view->requestSeq, 0, 0);
                memcpy(name, view->sessionName, sizeof(name));
                name[SessionNameCapacity - 1] = L'\0';
            } while (sequence != InterlockedCompareExchange(&view->requestSeq, 0, 0));
        }

        void Answer(LONG sequence, HRESULT result) noexcept
        {
            InterlockedExchange(&view->bindResult, result);
            InterlockedExchange(&view->acceptedSeq, sequence);
        }
    };

    // Whether the element sits under a taskbar frame: the test for taking it on, and for
    // counting it as still part of a taskbar later.
    bool BelongsToTaskbar(const FrameworkElement& background)
    {
        auto parent = Media::VisualTreeHelper::GetParent(background);
        for (int i = 0; parent && i < 3; ++i)
        {
            if (get_class_name(parent) == L"Taskbar.TaskbarFrame") return true;
            parent = Media::VisualTreeHelper::GetParent(parent);
        }
        return false;
    }

    Shapes::Rectangle BackgroundFill(const DependencyObject& parent, int depth = 3)
    {
        const auto count = Media::VisualTreeHelper::GetChildrenCount(parent);
        for (int i = 0; i < count; ++i)
        {
            auto child = Media::VisualTreeHelper::GetChild(parent, i);
            auto rect = child.try_as<Shapes::Rectangle>();
            if (rect && rect.Name() == L"BackgroundFill") return rect;
            if (depth > 1)
            {
                if (auto nested = BackgroundFill(child, depth - 1)) return nested;
            }
        }
        return nullptr;
    }

    // One taskbar background element. Created, armed, restored and released on the XAML
    // thread that owns the element; other threads only reach it through that thread.
    struct Target : std::enable_shared_from_this<Target>
    {
        // Between leases only a weak reference is kept, so a taskbar that Explorer tore
        // down without a removal notice is not kept alive.
        weak_ref<FrameworkElement> known;
        FrameworkElement element{ nullptr };
        std::shared_ptr<Session> session;
        Windows::Foundation::IInspectable original{ nullptr };
        Shapes::Rectangle fill{ nullptr };
        Media::AcrylicBrush glass{ nullptr };
        ElementTheme glassTheme = ElementTheme::Default;
        DispatcherTimer timer{ nullptr };
        event_token tick{};
        bool wasUnset = false;
        bool applied = false;
        bool counted = false;
        bool finished = true;
        bool unrestored = false;
        int restoreAttempts = 0;
        volatile LONG removed = 0;

        void UpdateGlassTheme()
        {
            const auto theme = element.ActualTheme();
            if (theme == glassTheme) return;
            const auto tint = theme == ElementTheme::Dark ? Windows::UI::Colors::Black() : Windows::UI::Colors::White();
            glass.TintColor(tint);
            glass.FallbackColor(tint);
            glassTheme = theme;
        }

        void GiveBack(const FrameworkElement& live)
        {
            // Never overwrite a brush or opacity supplied later by the shell.
            if (glass)
            {
                if (fill.Fill() == glass)
                {
                    if (wasUnset) fill.ClearValue(Shapes::Shape::FillProperty());
                    else fill.SetValue(Shapes::Shape::FillProperty(), original);
                }
                fill = nullptr;
                glass = nullptr;
            }
            else if (live.Opacity() == 0)
            {
                if (wasUnset) live.ClearValue(UIElement::OpacityProperty());
                else live.SetValue(UIElement::OpacityProperty(), original);
            }
        }

        void Restore() noexcept
        {
            if (finished) return;
            try
            {
                if (applied) GiveBack(element);
                Finish();
            }
            catch (...)
            {
                session->Fail(to_hresult());
                // A disconnected/invalid XAML object must not cause an endless UI retry.
                if (++restoreAttempts >= 3)
                {
                    InterlockedExchange(&session->state->stopped, 2);
                    // Keep ownership information until the next successful restore.
                    unrestored = true;
                    Finish();
                }
            }
        }

        // Gives back a value an earlier lease could not restore. False while it still cannot.
        bool SettleUnrestored(const FrameworkElement& live) noexcept
        {
            if (!unrestored) return true;
            try
            {
                GiveBack(live);
                unrestored = false;
                original = nullptr;
                return true;
            }
            catch (...) { return false; }
        }

        void Finish() noexcept
        {
            finished = true;
            try
            {
                if (timer)
                {
                    timer.Stop();
                    timer.Tick(tick);
                }
            }
            catch (...)
            {
                session->Fail(to_hresult());
                InterlockedExchange(&session->state->stopped, 2);
            }
            timer = nullptr;
            applied = false;
            if (counted)
            {
                counted = false;
                InterlockedDecrement(&session->state->activeTargets);
            }
            if (!unrestored)
            {
                original = nullptr;
                fill = nullptr;
                glass = nullptr;
            }
            element = nullptr;
            session.reset();
        }

        // The element left the tree: its value is given back now.
        void Leave() noexcept
        {
            InterlockedExchange(&removed, 1);
            Restore();
            if (!unrestored) return;
            try
            {
                if (auto live = known.get()) SettleUnrestored(live);
            }
            catch (...) { }
        }

        // Brings the record in line with where the element is now, whatever notices arrived
        // and in whatever order: out of the tree it gives its value back, in the tree it
        // first gives back what an earlier lease still holds and then serves the current
        // lease. False once the element is gone and nothing is left to give back.
        bool Reconcile(const std::shared_ptr<Session>& lease) noexcept
        {
            FrameworkElement live{ nullptr };
            bool inTree = false;
            try
            {
                live = known.get();
                inTree = live && BelongsToTaskbar(live);
            }
            catch (...) { inTree = false; }
            if (!inTree)
            {
                InterlockedExchange(&removed, 1);
                Restore();
                if (live) SettleUnrestored(live);
                else if (finished)
                {
                    // The object is gone; what it could not be given back is gone with it.
                    unrestored = false;
                    original = nullptr;
                    fill = nullptr;
                    glass = nullptr;
                }
                return live || !finished;
            }
            if (InterlockedCompareExchange(&removed, 0, 0))
            {
                Restore();
                if (!finished || !SettleUnrestored(live)) return true;
                InterlockedExchange(&removed, 0);
            }
            else if (finished && !SettleUnrestored(live)) return true;
            if (lease && lease->IsRequested()) Arm(lease);
            return true;
        }

        // Takes the element for a lease. A lease that is still held is given back first,
        // so the value saved for restoring is never one this component wrote.
        void Arm(const std::shared_ptr<Session>& lease) noexcept
        {
            if (!finished)
            {
                if (session == lease) return;
                Restore();
                if (!finished) return;
            }
            if (InterlockedCompareExchange(&removed, 0, 0)) return;
            // An element that is gone, with or without a removal notice, only drops out; it
            // does not fail the lease the other taskbars are served under.
            FrameworkElement live{ nullptr };
            try
            {
                live = known.get();
                if (live && !BelongsToTaskbar(live)) live = nullptr;
            }
            catch (...) { live = nullptr; }
            if (!live)
            {
                InterlockedExchange(&removed, 1);
                return;
            }
            if (!SettleUnrestored(live)) return;
            try
            {
                element = live;
                session = lease;
                finished = false;
                restoreAttempts = 0;
                if (lease->blur)
                {
                    fill = BackgroundFill(element);
                    if (!fill || element.Opacity() == 0) throw hresult_error(BlurUnavailable);
                    original = fill.ReadLocalValue(Shapes::Shape::FillProperty());
                    wasUnset = original == DependencyProperty::UnsetValue();
                    if (!wasUnset && original && !original.try_as<Media::Brush>()) throw hresult_error(BlurUnavailable);
                    glass = Media::AcrylicBrush();
                    glass.BackgroundSource(Media::AcrylicBackgroundSource::Backdrop);
                    glassTheme = ElementTheme::Default;
                    UpdateGlassTheme();
                    glass.TintOpacity(0.12);
                    glass.TintLuminosityOpacity(0.10);
                }
                else
                {
                    original = element.ReadLocalValue(UIElement::OpacityProperty());
                    wasUnset = original == DependencyProperty::UnsetValue();
                }
                timer = DispatcherTimer();
                timer.Interval(std::chrono::milliseconds(500));
                auto self = shared_from_this();
                tick = timer.Tick([self](auto const&, auto const&) noexcept {
                    if (!self->session || !self->session->IsRequested() || InterlockedCompareExchange(&self->removed, 0, 0))
                    {
                        self->Restore();
                        return;
                    }
                    try
                    {
                        if (self->glass)
                        {
                            if (self->fill.Fill() != self->glass || self->element.Opacity() == 0
                                || !self->fill.IsLoaded()) throw hresult_error(BlurUnavailable);
                            self->UpdateGlassTheme();
                        }
                        else if (self->element.Opacity() != 0) self->element.Opacity(0);
                    }
                    catch (...) { self->session->Fail(to_hresult()); self->Restore(); }
                });
                // Establish rollback before the first write.
                timer.Start();
                applied = true;
                if (glass)
                {
                    fill.Fill(glass);
                    if (fill.Fill() != glass) throw hresult_error(BlurUnavailable);
                }
                else element.Opacity(0);
                counted = true;
                InterlockedIncrement(&session->state->activeTargets);
            }
            catch (...)
            {
                lease->Fail(to_hresult());
                // A failed write can still need asynchronous rollback. EndLease must
                // wait for it even though this target never reported a usable brush.
                if (applied && !counted)
                {
                    counted = true;
                    InterlockedIncrement(&lease->state->activeTargets);
                }
                Restore();
            }
        }
    };

    struct Registration
    {
        std::shared_ptr<Target> target;
        Windows::UI::Core::CoreDispatcher dispatcher{ nullptr };
    };

    struct Tap : implements<Tap, IObjectWithSite, IVisualTreeServiceCallback2>
    {
        com_ptr<IXamlDiagnostics> diagnostics;
        com_ptr<IVisualTreeService> tree;
        std::shared_ptr<Session> session;
        std::shared_ptr<ResidentChannel> resident;
        std::mutex siteMutex;
        std::mutex targetsMutex;
        std::unordered_map<InstanceHandle, Registration> targets;
        bool sited = false;

        HRESULT __stdcall SetSite(IUnknown* site) noexcept override
        {
            std::scoped_lock siteLock(siteMutex);
            try
            {
                if (!site)
                {
                    if (session && session->state) InterlockedExchange(&session->state->requested, 0);
                    return S_OK;
                }
                if (sited) return E_UNEXPECTED;
                sited = true;
                BSTR data = nullptr;
                com_ptr<IXamlDiagnostics> connection;
                check_hresult(site->QueryInterface(connection.put()));
                check_hresult(connection->GetInitializationData(&data));
                const std::wstring name = data ? data : L"";
                SysFreeString(data);
                if (!name.starts_with(SessionPrefix)) return E_INVALIDARG;

                // Diagnostics may retain the DLL after detaching. Pin one small image per
                // application version for Explorer's lifetime, avoiding unload races with
                // COM callbacks.
                HMODULE pinned = nullptr;
                if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                    reinterpret_cast<LPCWSTR>(&TapClass), &pinned)) return HRESULT_FROM_WIN32(GetLastError());
                HRESULT created = E_FAIL;
                resident = ResidentChannel::Create(created);
                if (!resident) return created;
                // Never released: for the rest of Explorer's lifetime a host can tell that
                // this process already holds a component, whatever becomes of it.
                static std::shared_ptr<ResidentChannel> everLoaded;
                everLoaded = resident;
                diagnostics = std::move(connection);
                tree = diagnostics.as<IVisualTreeService>();
                // The host may have given up while Explorer was loading the component. The
                // component still settles in, so the next host does not need a second load.
                HRESULT opened = E_FAIL;
                session = Session::Open(name, opened);
                auto self = new com_ptr<Tap>(get_strong());
                HANDLE thread = CreateThread(nullptr, 0, [](void* context) -> DWORD {
                    std::unique_ptr<com_ptr<Tap>> holder(static_cast<com_ptr<Tap>*>(context));
                    auto tap = std::move(*holder);
                    holder.reset();
                    tap->Serve();
                    return 0;
                }, self, 0, nullptr);
                if (!thread)
                {
                    const auto error = HRESULT_FROM_WIN32(GetLastError());
                    delete self;
                    resident->SetState(ResidentFailed);
                    if (session) session->Fail(error);
                    session.reset();
                    diagnostics = nullptr;
                    tree = nullptr;
                    return error;
                }
                CloseHandle(thread);
                return S_OK;
            }
            catch (...)
            {
                if (resident) resident->SetState(ResidentFailed);
                if (session) session->Fail(to_hresult());
                return to_hresult();
            }
        }

        HRESULT __stdcall GetSite(REFIID iid, void** object) noexcept override
        {
            std::scoped_lock siteLock(siteMutex);
            if (!object) return E_POINTER;
            *object = nullptr;
            return diagnostics ? diagnostics->QueryInterface(iid, object) : E_FAIL;
        }

        HRESULT __stdcall OnVisualTreeChange(ParentChildRelation, VisualElement element, VisualMutationType mutation) noexcept override
        {
            if (mutation == Remove)
            {
                try
                {
                    Registration entry;
                    {
                        std::scoped_lock lock(targetsMutex);
                        const auto found = targets.find(element.Handle);
                        if (found == targets.end()) return S_OK;
                        // The record stays: an element that returns to the tree meets this
                        // same record and the value it saved.
                        entry = found->second;
                    }
                    // Only the element's own thread touches it. Reached from another thread,
                    // the record is brought in line there; without a dispatcher its timer
                    // gives the value back on the next tick.
                    if (!entry.dispatcher) InterlockedExchange(&entry.target->removed, 1);
                    else if (entry.dispatcher.HasThreadAccess())
                    {
                        entry.target->Leave();
                        // With its value given back there is nothing left to keep the record for.
                        if (entry.target->finished && !entry.target->unrestored)
                        {
                            std::scoped_lock lock(targetsMutex);
                            const auto found = targets.find(element.Handle);
                            if (found != targets.end() && found->second.target == entry.target) targets.erase(found);
                        }
                    }
                    else Post(entry.dispatcher, element.Handle);
                }
                catch (...) { }
                return S_OK;
            }
            // Checked before any lock: this runs for every visual tree change in Explorer,
            // also while no host holds a lease.
            if (!element.Type || !element.Name
                || std::wstring_view(element.Type) != L"Taskbar.TaskbarBackground"
                || std::wstring_view(element.Name) != L"BackgroundControl") return S_OK;
            std::scoped_lock siteLock(siteMutex);
            if (!diagnostics) return S_OK;
            try
            {
                com_ptr<::IInspectable> object;
                check_hresult(diagnostics->GetIInspectableFromHandle(element.Handle, object.put()));
                auto background = object.try_as<FrameworkElement>();
                if (!background) return S_OK;
                if (!BelongsToTaskbar(background)) return S_OK;
                // Without a dispatcher the element still serves the current lease; a later
                // host cannot reach it and sees the shortfall in the count of armed elements.
                Windows::UI::Core::CoreDispatcher dispatcher{ nullptr };
                try { dispatcher = background.Dispatcher(); }
                catch (...) { }
                std::shared_ptr<Target> target;
                {
                    std::scoped_lock lock(targetsMutex);
                    const auto found = targets.find(element.Handle);
                    if (found != targets.end())
                    {
                        // The same element keeps its record and with it any value still to be
                        // given back. A handle that now names another element gets a record
                        // of its own; the old one gives back on its own thread.
                        if (found->second.target->known.get() == background)
                        {
                            target = found->second.target;
                            if (!found->second.dispatcher) found->second.dispatcher = dispatcher;
                            else dispatcher = found->second.dispatcher;
                        }
                        else InterlockedExchange(&found->second.target->removed, 1);
                    }
                    if (!target)
                    {
                        target = std::make_shared<Target>();
                        target->known = make_weak(background);
                        // Known while no host holds a lease, so a later host finds it without
                        // another subscription.
                        targets[element.Handle] = Registration{ target, dispatcher };
                    }
                }
                if (dispatcher && !dispatcher.HasThreadAccess()) Post(dispatcher, element.Handle);
                else target->Reconcile(session);
            }
            catch (...) { if (session) session->Fail(to_hresult()); }
            return S_OK;
        }

        HRESULT __stdcall OnElementStateChanged(InstanceHandle, VisualElementState, LPCWSTR) noexcept override { return S_OK; }

    private:
        // Runs on the element's XAML thread.
        void ReconcileRegistered(InstanceHandle handle) noexcept
        {
            try
            {
                std::scoped_lock siteLock(siteMutex);
                std::shared_ptr<Target> target;
                {
                    std::scoped_lock lock(targetsMutex);
                    const auto found = targets.find(handle);
                    if (found != targets.end()) target = found->second.target;
                }
                if (!target || target->Reconcile(session)) return;
                // The element is gone and holds nothing more: its record is dropped.
                std::scoped_lock lock(targetsMutex);
                const auto found = targets.find(handle);
                if (found != targets.end() && found->second.target == target) targets.erase(found);
            }
            catch (...) { }
        }

        // A dispatcher whose thread is gone is skipped; the host counts the elements that
        // answered and treats a shortfall as a failed start.
        void Post(const Windows::UI::Core::CoreDispatcher& dispatcher, InstanceHandle handle) noexcept
        {
            try
            {
                auto self = get_strong();
                dispatcher.RunAsync(Windows::UI::Core::CoreDispatcherPriority::Normal,
                    [self, handle]() noexcept { self->ReconcileRegistered(handle); });
            }
            catch (...) { }
        }

        static void WaitForTargets(const std::shared_ptr<Session>& lease, ULONGLONG timeoutMs) noexcept
        {
            const auto start = UnbiasedNowMilliseconds();
            while (InterlockedCompareExchange(&lease->state->activeTargets, 0, 0) > 0
                && UnbiasedNowMilliseconds() - start < timeoutMs)
            {
                Sleep(100);
            }
        }

        // Each XAML thread restores its own objects. Bound the wait so a destroyed monitor
        // island cannot keep the worker from reporting.
        void EndLease(const std::shared_ptr<Session>& lease) noexcept
        {
            InterlockedExchange(&lease->state->requested, 0);
            // Passing the site lock lets an element that was just being armed finish and be
            // counted, and keeps later callbacks from arming for this lease.
            {
                std::scoped_lock siteLock(siteMutex);
                if (session == lease) session.reset();
            }
            WaitForTargets(lease, RestoreWaitTimeoutMilliseconds);
            const bool restored = InterlockedCompareExchange(&lease->state->activeTargets, 0, 0) == 0;
            if (!restored) lease->Fail(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
            InterlockedCompareExchange(&lease->state->stopped, restored ? 1 : 2, 0);
        }

        HRESULT Bind(const wchar_t* name, std::shared_ptr<Session>& lease) noexcept
        {
            try
            {
                HRESULT opened = E_FAIL;
                auto next = Session::Open(name, opened);
                if (!next) return opened;
                std::vector<std::pair<InstanceHandle, Windows::UI::Core::CoreDispatcher>> known;
                {
                    std::scoped_lock siteLock(siteMutex);
                    std::scoped_lock lock(targetsMutex);
                    known.reserve(targets.size());
                    for (const auto& [handle, registration] : targets)
                    {
                        if (registration.dispatcher) known.emplace_back(handle, registration.dispatcher);
                    }
                    session = next;
                }
                lease = std::move(next);
                for (const auto& [handle, dispatcher] : known) Post(dispatcher, handle);
                return S_OK;
            }
            catch (...) { return to_hresult(); }
        }

        // The component's only worker. It subscribes once and stays for Explorer's lifetime:
        // serving a lease, then waiting for the next host.
        void Serve() noexcept
        {
            std::shared_ptr<Session> lease;
            {
                std::scoped_lock siteLock(siteMutex);
                lease = session;
            }
            const auto apartment = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            HRESULT subscribed = apartment;
            if (SUCCEEDED(subscribed))
            {
                try { subscribed = tree->AdviseVisualTreeChange(get_strong().as<IVisualTreeServiceCallback2>().get()); }
                catch (...) { subscribed = to_hresult(); }
            }
            if (FAILED(subscribed))
            {
                // Nothing was subscribed, so nothing can be handed to a later host.
                resident->SetState(ResidentFailed);
                if (lease)
                {
                    lease->Fail(subscribed);
                    EndLease(lease);
                }
                {
                    std::scoped_lock siteLock(siteMutex);
                    diagnostics = nullptr;
                    tree = nullptr;
                }
                if (SUCCEEDED(apartment)) CoUninitialize();
                return;
            }
            for (;;)
            {
                if (lease)
                {
                    resident->SetState(ResidentBound);
                    while (lease->IsRequested())
                    {
                        LONG sequence = 0;
                        // A request that arrives as the lease ends stays pending and is
                        // served right after the lease is given back.
                        if (WaitForSingleObject(resident->wake, LeasePollMilliseconds) == WAIT_OBJECT_0
                            && lease->IsRequested()
                            && resident->TryReadRequest(sequence))
                        {
                            resident->Answer(sequence, HRESULT_FROM_WIN32(ERROR_BUSY));
                        }
                    }
                    EndLease(lease);
                    lease.reset();
                }
                resident->SetState(ResidentReady);
                while (!lease)
                {
                    LONG sequence = 0;
                    if (!resident->TryReadRequest(sequence))
                    {
                        WaitForSingleObject(resident->wake, INFINITE);
                        continue;
                    }
                    wchar_t name[SessionNameCapacity];
                    resident->ReadRequest(sequence, name);
                    resident->Answer(sequence, Bind(name, lease));
                }
            }
        }
    };

    struct Factory : implements<Factory, IClassFactory>
    {
        HRESULT __stdcall CreateInstance(IUnknown* outer, REFIID iid, void** object) noexcept override
        {
            if (!object) return E_POINTER;
            *object = nullptr;
            if (outer) return CLASS_E_NOAGGREGATION;
            try { return make_self<Tap>()->QueryInterface(iid, object); }
            catch (...) { return to_hresult(); }
        }
        HRESULT __stdcall LockServer(BOOL) noexcept override { return S_OK; }
    };
}

HRESULT __stdcall DllGetClassObject(REFCLSID clsid, REFIID iid, void** object)
{
    if (!object) return E_POINTER;
    *object = nullptr;
    if (clsid != TapClass) return CLASS_E_CLASSNOTAVAILABLE;
    try { return make_self<Factory>()->QueryInterface(iid, object); }
    catch (...) { return to_hresult(); }
}

HRESULT __stdcall DllCanUnloadNow() { return get_module_lock() ? S_FALSE : S_OK; }

// Loads the component into the Explorer process the host decided on, and into no other: the
// host's records and its per-process gate are all keyed to that one process.
extern "C" __declspec(dllexport) HRESULT __stdcall BingLanConnect(LPCWSTR mappingName, DWORD expectedExplorer) noexcept
{
    try
    {
        if (!mappingName || !expectedExplorer) return E_INVALIDARG;
        auto taskbar = FindWindowW(L"Shell_TrayWnd", nullptr);
        DWORD processId = 0;
        GetWindowThreadProcessId(taskbar, &processId);
        if (!processId) return HRESULT_FROM_WIN32(ERROR_NOT_FOUND);
        if (processId != expectedExplorer) return HRESULT_FROM_WIN32(ERROR_PROCESS_ABORTED);
        auto process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, processId);
        if (!process) return HRESULT_FROM_WIN32(GetLastError());
        wchar_t processPath[MAX_PATH]{};
        DWORD length = MAX_PATH;
        const bool queried = QueryFullProcessImageNameW(process, 0, processPath, &length) != FALSE;
        CloseHandle(process);
        wchar_t windows[MAX_PATH]{};
        GetWindowsDirectoryW(windows, MAX_PATH);
        if (!queried || _wcsicmp(processPath, (std::wstring(windows) + L"\\explorer.exe").c_str())) return E_ACCESSDENIED;
        HMODULE self = nullptr;
        if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&TapClass), &self)) return HRESULT_FROM_WIN32(GetLastError());
        wchar_t dllPath[32768]{};
        if (!GetModuleFileNameW(self, dllPath, ARRAYSIZE(dllPath))) return HRESULT_FROM_WIN32(GetLastError());
        // A packaged launcher can redirect AppData writes. Explorer needs the actual
        // file path, not the launcher's virtual view of the component cache.
        const auto file = CreateFileW(dllPath, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_DELETE,
            nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file == INVALID_HANDLE_VALUE) return HRESULT_FROM_WIN32(GetLastError());
        wchar_t physicalPath[32768]{};
        const auto pathLength = GetFinalPathNameByHandleW(file, physicalPath, ARRAYSIZE(physicalPath), FILE_NAME_NORMALIZED);
        const auto pathError = GetLastError();
        CloseHandle(file);
        if (!pathLength) return HRESULT_FROM_WIN32(pathError);
        if (pathLength >= ARRAYSIZE(physicalPath)) return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);
        auto xaml = LoadLibraryExW(L"Windows.UI.Xaml.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!xaml) return HRESULT_FROM_WIN32(GetLastError());
        auto initialize = reinterpret_cast<decltype(&InitializeXamlDiagnosticsEx)>(GetProcAddress(xaml, "InitializeXamlDiagnosticsEx"));
        HRESULT result = E_NOINTERFACE;
        if (initialize)
        {
            // One call per Explorer process (AGENTS.md section 7 (d)): if this endpoint is
            // unavailable the host keeps the default instead of trying further endpoints.
            result = initialize(L"VisualDiagConnection1", processId, L"", physicalPath, TapClass, mappingName);
        }
        FreeLibrary(xaml);
        return result;
    }
    catch (...) { return to_hresult(); }
}
