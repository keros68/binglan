#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <DispatcherQueue.h>
#include <windows.ui.composition.interop.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.Numerics.h>
#include <winrt/Windows.System.h>
#include <winrt/Windows.UI.h>
#include <winrt/Windows.UI.Composition.h>
#include <winrt/Windows.UI.Composition.Desktop.h>
#include <cstdint>
#include <memory>
#include <array>
#include <algorithm>
#include <cmath>

namespace
{
    using winrt::Windows::Foundation::Numerics::float2;
    using winrt::Windows::System::DispatcherQueue;
    using winrt::Windows::System::DispatcherQueueController;
    using winrt::Windows::UI::ColorHelper;
    using winrt::Windows::UI::Composition::CompositionColorBrush;
    using winrt::Windows::UI::Composition::CompositionRoundedRectangleGeometry;
    using winrt::Windows::UI::Composition::Compositor;
    using winrt::Windows::UI::Composition::ContainerVisual;
    using winrt::Windows::UI::Composition::ShapeVisual;
    using winrt::Windows::UI::Composition::SpriteVisual;
    using winrt::Windows::UI::Composition::Desktop::DesktopWindowTarget;

    // Thread-bound DispatcherQueue kept alive as a detached ABI pointer for the process
    // lifetime: releasing DispatcherQueueController from a thread_local destructor during
    // DLL_PROCESS_DETACH after STA teardown triggers CoreUIComponents 0xc0000602.
    thread_local void* g_threadQueue = nullptr;

    void EnsureDispatcherQueue()
    {
        if (g_threadQueue != nullptr || DispatcherQueue::GetForCurrentThread() != nullptr)
        {
            return;
        }

        DispatcherQueueOptions options{};
        options.dwSize = sizeof(DispatcherQueueOptions);
        options.threadType = DQTYPE_THREAD_CURRENT;
        options.apartmentType = DQTAT_COM_STA;

        DispatcherQueueController controller{ nullptr };
        winrt::check_hresult(CreateDispatcherQueueController(
            options,
            reinterpret_cast<ABI::Windows::System::IDispatcherQueueController**>(winrt::put_abi(controller))));
        g_threadQueue = winrt::detach_abi(controller);
    }

    struct BackdropSegment
    {
        CompositionRoundedRectangleGeometry geometry{ nullptr };
        SpriteVisual glass{ nullptr };
    };

    struct BackdropState
    {
        Compositor compositor{ nullptr };
        DesktopWindowTarget target{ nullptr };
        ContainerVisual root{ nullptr };
        SpriteVisual glass{ nullptr };
        ShapeVisual decoration{ nullptr };
        CompositionRoundedRectangleGeometry geometry{ nullptr };
        CompositionColorBrush tint{ nullptr };
        CompositionColorBrush stroke{ nullptr };

        std::array<BackdropSegment, 2> extra{};
        std::array<winrt::Windows::Foundation::Numerics::float4, 3> segments{};
        uint32_t segmentCount = 0;
        float2 baseOffset{}, baseSize{}, radius{};

        void ClearExtra()
        {
            while (decoration.Shapes().Size() > 1) decoration.Shapes().RemoveAtEnd();
            for (auto& part : extra)
            {
                if (part.glass)
                {
                    root.Children().Remove(part.glass);
                    part.glass.Close();
                    part.glass = nullptr;
                }
                if (part.geometry) { part.geometry.Close(); part.geometry = nullptr; }
            }
        }

        void ApplyGeometry(CompositionRoundedRectangleGeometry const& shape, float2 offset, float2 size)
        {
            shape.Offset(offset);
            shape.Size(size);
            shape.CornerRadius(float2{ std::min(radius.x, size.x * 0.5f), std::min(radius.y, size.y * 0.5f) });
        }

        void ApplySegments()
        {
            if (segmentCount == 0)
            {
                geometry.Offset(baseOffset);
                geometry.Size(baseSize);
                geometry.CornerRadius(radius);
                return;
            }
            for (uint32_t i = 0; i < segmentCount; ++i)
            {
                auto current = segments[i];
                if (i == 0) ApplyGeometry(geometry, { current.x, current.y }, { current.z, current.w });
                else
                {
                    auto& part = extra[i - 1];
                    if (!part.geometry)
                    {
                        part.geometry = compositor.CreateRoundedRectangleGeometry();
                        part.glass = compositor.CreateSpriteVisual();
                        part.glass.Brush(glass.Brush());
                        part.glass.Clip(compositor.CreateGeometricClip(part.geometry));
                        part.glass.Size(root.Size());
                        root.Children().InsertBelow(part.glass, decoration);
                        auto shape = compositor.CreateSpriteShape(part.geometry);
                        shape.FillBrush(tint);
                        shape.StrokeBrush(stroke);
                        shape.StrokeThickness(1.0f);
                        decoration.Shapes().Append(shape);
                    }
                    ApplyGeometry(part.geometry, { current.x, current.y }, { current.z, current.w });
                }
            }
        }

        void Close() noexcept
        {
            try
            {
                if (target) target.Root(nullptr);
                if (decoration && root) ClearExtra();
                if (decoration) decoration.Close();
                if (glass) glass.Close();
                if (root) root.Close();
                if (geometry) geometry.Close();
                if (tint) tint.Close();
                if (stroke) stroke.Close();
                if (target) target.Close();
                if (compositor) compositor.Close();
            }
            catch (...)
            {
            }
        }
    };
}

extern "C" __declspec(dllexport) HRESULT __stdcall BingLanBackdrop_Attach(HWND hwnd, void** outState) noexcept
{
    if (outState == nullptr)
    {
        return E_POINTER;
    }
    *outState = nullptr;
    if (hwnd == nullptr)
    {
        return E_INVALIDARG;
    }

    try
    {
        EnsureDispatcherQueue();

        auto state = std::make_unique<BackdropState>();
        state->compositor = Compositor();

        auto interop = state->compositor.as<ABI::Windows::UI::Composition::Desktop::ICompositorDesktopInterop>();
        winrt::check_hresult(interop->CreateDesktopWindowTarget(
            hwnd,
            FALSE,
            reinterpret_cast<ABI::Windows::UI::Composition::Desktop::IDesktopWindowTarget**>(winrt::put_abi(state->target))));

        state->root = state->compositor.CreateContainerVisual();
        state->geometry = state->compositor.CreateRoundedRectangleGeometry();

        state->glass = state->compositor.CreateSpriteVisual();
        state->glass.Brush(state->compositor.CreateHostBackdropBrush());
        state->glass.Clip(state->compositor.CreateGeometricClip(state->geometry));
        state->root.Children().InsertAtTop(state->glass);

        state->decoration = state->compositor.CreateShapeVisual();
        auto shape = state->compositor.CreateSpriteShape(state->geometry);
        state->tint = state->compositor.CreateColorBrush();
        state->stroke = state->compositor.CreateColorBrush();
        shape.FillBrush(state->tint);
        shape.StrokeBrush(state->stroke);
        shape.StrokeThickness(1.0f);
        state->decoration.Shapes().Append(shape);
        state->root.Children().InsertAtTop(state->decoration);

        state->target.Root(state->root);
        *outState = state.release();
        return S_OK;
    }
    catch (...)
    {
        return winrt::to_hresult();
    }
}

extern "C" __declspec(dllexport) void __stdcall BingLanBackdrop_Resize(void* rawState, float width, float height) noexcept
{
    if (rawState == nullptr)
    {
        return;
    }

    try
    {
        auto* state = static_cast<BackdropState*>(rawState);
        const float2 size{ width, height };
        state->root.Size(size);
        state->glass.Size(size);
        state->decoration.Size(size);
        for (auto& part : state->extra) if (part.glass) part.glass.Size(size);
    }
    catch (...)
    {
    }
}

extern "C" __declspec(dllexport) void __stdcall BingLanBackdrop_Update(
    void* rawState,
    float x,
    float y,
    float width,
    float height,
    float radiusX,
    float radiusY,
    float opacity,
    uint8_t fillA,
    uint8_t fillR,
    uint8_t fillG,
    uint8_t fillB,
    uint8_t borderA,
    uint8_t borderR,
    uint8_t borderG,
    uint8_t borderB) noexcept
{
    if (rawState == nullptr)
    {
        return;
    }

    try
    {
        auto* state = static_cast<BackdropState*>(rawState);
        state->baseOffset = float2{ x, y };
        state->baseSize = float2{ width, height };
        state->radius = float2{ radiusX, radiusY };
        state->ApplySegments();
        state->root.Opacity(opacity);
        state->tint.Color(ColorHelper::FromArgb(fillA, fillR, fillG, fillB));
        state->stroke.Color(ColorHelper::FromArgb(borderA, borderR, borderG, borderB));
    }
    catch (...)
    {
    }
}

// Flat float rectangles (x, y, width, height), at most three. The default export remains unchanged.
extern "C" __declspec(dllexport) HRESULT __stdcall BingLanBackdrop_SetSegments(
    void* rawState, float const* rectangles, uint32_t count) noexcept
{
    if (rawState == nullptr || count > 3 || (count != 0 && rectangles == nullptr)) return E_INVALIDARG;
    for (uint32_t i = 0; i < count * 4; ++i)
        if (!std::isfinite(rectangles[i])) return E_INVALIDARG;
    for (uint32_t i = 0; i < count; ++i)
        if (rectangles[i * 4 + 2] <= 0 || rectangles[i * 4 + 3] <= 0) return E_INVALIDARG;
    try
    {
        auto* state = static_cast<BackdropState*>(rawState);
        if (count < state->segmentCount) state->ClearExtra();
        state->segmentCount = count;
        for (uint32_t i = 0; i < count; ++i)
            state->segments[i] = { rectangles[i * 4], rectangles[i * 4 + 1], rectangles[i * 4 + 2], rectangles[i * 4 + 3] };
        state->ApplySegments();
        return S_OK;
    }
    catch (...) { return winrt::to_hresult(); }
}

extern "C" __declspec(dllexport) void __stdcall BingLanBackdrop_Destroy(void* rawState) noexcept
{
    if (rawState == nullptr)
    {
        return;
    }

    auto* state = static_cast<BackdropState*>(rawState);
    state->Close();
    delete state;
}
