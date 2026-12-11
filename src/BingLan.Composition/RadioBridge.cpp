// Switches the WLAN and Bluetooth radios and the mobile hotspot through the documented
// Windows.Devices.Radios and NetworkOperatorTetheringManager APIs. Each call runs on its own
// short-lived MTA thread, so the caller's apartment does not matter, and waits a bounded time:
// a stuck system call is left behind instead of freezing the caller.
#include <windows.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Devices.Radios.h>
#include <winrt/Windows.Networking.Connectivity.h>
#include <winrt/Windows.Networking.NetworkOperators.h>

#include <chrono>
#include <cstdint>
#include <functional>
#include <future>
#include <memory>
#include <thread>

namespace
{
    using namespace winrt;
    using namespace winrt::Windows::Devices::Radios;
    using namespace winrt::Windows::Networking::Connectivity;
    using namespace winrt::Windows::Networking::NetworkOperators;

    constexpr auto CallTimeout = std::chrono::seconds(8);

    // Results shared with the C# side; keep in step with RadioNativeInterop.
    constexpr int32_t StateNone = -1;
    constexpr int32_t StateOff = 0;
    constexpr int32_t StateOn = 1;
    constexpr int32_t StateDisabled = 2;
    constexpr int32_t StateBusy = 3;

    constexpr int32_t ResultOk = 0;
    constexpr int32_t ResultDenied = 1;
    constexpr int32_t ResultUnavailable = 2;
    constexpr int32_t ResultFailed = 3;

    // Runs work on a new MTA thread and waits up to CallTimeout. The values it writes live in
    // shared state, so a call that outlives the wait never touches the caller's memory.
    template <typename T>
    bool RunOnMta(std::function<T()> work, T& result) noexcept
    {
        try
        {
            auto task = std::make_shared<std::packaged_task<T()>>([work = std::move(work)]
            {
                init_apartment(apartment_type::multi_threaded);
                struct Uninit { ~Uninit() { uninit_apartment(); } } uninit;
                return work();
            });
            auto future = task->get_future();
            std::thread([task] { (*task)(); }).detach();
            if (future.wait_for(CallTimeout) != std::future_status::ready)
            {
                return false;
            }
            result = future.get();
            return true;
        }
        catch (...)
        {
            return false;
        }
    }

    Radio FindRadio(int32_t kind)
    {
        auto wanted = kind == 1 ? RadioKind::Bluetooth : RadioKind::WiFi;
        for (auto const& radio : Radio::GetRadiosAsync().get())
        {
            if (radio.Kind() == wanted)
            {
                return radio;
            }
        }
        return nullptr;
    }

    int32_t ToState(RadioState state)
    {
        switch (state)
        {
        case RadioState::On: return StateOn;
        case RadioState::Off: return StateOff;
        case RadioState::Disabled: return StateDisabled;
        default: return StateNone;
        }
    }

    NetworkOperatorTetheringManager HotspotManager()
    {
        auto profile = NetworkInformation::GetInternetConnectionProfile();
        if (!profile
            || NetworkOperatorTetheringManager::GetTetheringCapabilityFromConnectionProfile(profile)
                != TetheringCapability::Enabled)
        {
            return nullptr;
        }
        return NetworkOperatorTetheringManager::CreateFromConnectionProfile(profile);
    }
}

// kind: 0 WLAN, 1 Bluetooth. state: -1 none, 0 off, 1 on, 2 turned off by hardware or airplane mode.
extern "C" __declspec(dllexport) HRESULT __stdcall BingLanRadio_GetState(int32_t kind, int32_t* state) noexcept
{
    if (!state) return E_POINTER;
    *state = StateNone;
    int32_t value = StateNone;
    if (!RunOnMta<int32_t>([kind]
        {
            try
            {
                auto radio = FindRadio(kind);
                return radio ? ToState(radio.State()) : StateNone;
            }
            catch (...)
            {
                return StateNone;
            }
        }, value))
    {
        return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    }
    *state = value;
    return S_OK;
}

// result: 0 done, 1 denied by Windows privacy settings, 2 no such radio, 3 failed.
extern "C" __declspec(dllexport) HRESULT __stdcall BingLanRadio_SetState(int32_t kind, int32_t on, int32_t* result) noexcept
{
    if (!result) return E_POINTER;
    *result = ResultFailed;
    int32_t value = ResultFailed;
    if (!RunOnMta<int32_t>([kind, on]
        {
            try
            {
                if (Radio::RequestAccessAsync().get() != RadioAccessStatus::Allowed)
                {
                    return ResultDenied;
                }
                auto radio = FindRadio(kind);
                if (!radio)
                {
                    return ResultUnavailable;
                }
                auto status = radio.SetStateAsync(on ? RadioState::On : RadioState::Off).get();
                return status == RadioAccessStatus::Allowed ? ResultOk
                    : status == RadioAccessStatus::DeniedByUser || status == RadioAccessStatus::DeniedBySystem ? ResultDenied
                    : ResultFailed;
            }
            catch (...)
            {
                return ResultFailed;
            }
        }, value))
    {
        return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    }
    *result = value;
    return S_OK;
}

// state: -1 not possible on this connection, 0 off, 1 on, 3 switching.
extern "C" __declspec(dllexport) HRESULT __stdcall BingLanHotspot_GetState(int32_t* state, int32_t* clients) noexcept
{
    if (!state || !clients) return E_POINTER;
    *state = StateNone;
    *clients = 0;
    std::pair<int32_t, int32_t> value{ StateNone, 0 };
    if (!RunOnMta<std::pair<int32_t, int32_t>>([]
        {
            try
            {
                auto manager = HotspotManager();
                if (!manager)
                {
                    return std::pair<int32_t, int32_t>{ StateNone, 0 };
                }
                switch (manager.TetheringOperationalState())
                {
                case TetheringOperationalState::On:
                    return std::pair<int32_t, int32_t>{ StateOn, static_cast<int32_t>(manager.ClientCount()) };
                case TetheringOperationalState::InTransition:
                    return std::pair<int32_t, int32_t>{ StateBusy, 0 };
                case TetheringOperationalState::Off:
                    return std::pair<int32_t, int32_t>{ StateOff, 0 };
                default:
                    return std::pair<int32_t, int32_t>{ StateNone, 0 };
                }
            }
            catch (...)
            {
                return std::pair<int32_t, int32_t>{ StateNone, 0 };
            }
        }, value))
    {
        return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    }
    *state = value.first;
    *clients = value.second;
    return S_OK;
}

// result: 0 done, 2 not possible on this connection, 3 failed.
extern "C" __declspec(dllexport) HRESULT __stdcall BingLanHotspot_SetState(int32_t on, int32_t* result) noexcept
{
    if (!result) return E_POINTER;
    *result = ResultFailed;
    int32_t value = ResultFailed;
    if (!RunOnMta<int32_t>([on]
        {
            try
            {
                auto manager = HotspotManager();
                if (!manager)
                {
                    return ResultUnavailable;
                }
                auto operation = on ? manager.StartTetheringAsync().get() : manager.StopTetheringAsync().get();
                return operation.Status() == TetheringOperationStatus::Success ? ResultOk : ResultFailed;
            }
            catch (...)
            {
                return ResultFailed;
            }
        }, value))
    {
        return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    }
    *result = value;
    return S_OK;
}
