// Desktop and window capture with the accepted GF-CAP-001 Windows tone mapper.
#include <windows.h>
#include <d3d11_1.h>
#include <dxgi1_6.h>
#include <dwmapi.h>
#include <roapi.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>

#include <wrl/client.h>
#include <cstring>
#include <memory>
#include <d2d1_1.h>
#include <d2d1effects_2.h>
using Microsoft::WRL::ComPtr;

namespace {
constexpr int MaxFramePixels = 64'000'000;
constexpr int RgbaHalfBytesPerPixel = 8, BgraBytesPerPixel = 4;

void CopyMappedRows(void* destination, const void* source, size_t pitch, size_t rowBytes, unsigned height) {
    auto* output = static_cast<char*>(destination);
    const auto* input = static_cast<const char*>(source);
    for (size_t row = 0; row < height; ++row)
        std::memcpy(output + row * rowBytes, input + row * pitch, rowBytes);
}
}

struct Info {
    int left, top, width, height;
    unsigned format, colorSpace, bits, rotation;
    float minNits, maxNits, fullFrameNits, sdrWhiteNits;
    unsigned protectedMasked;
};
struct Output {
    ComPtr<IDXGIAdapter1> adapter;
    ComPtr<IDXGIOutput6> output;
    DXGI_OUTPUT_DESC1 desc{};
};
static HRESULT FindOutput(RECT region, Output& found) {
    ComPtr<IDXGIFactory1> factory;
    HRESULT hr = CreateDXGIFactory1(IID_PPV_ARGS(&factory));
    if (FAILED(hr)) return hr;
    for (UINT a = 0;; ++a) {
        ComPtr<IDXGIAdapter1> adapter;
        hr = factory->EnumAdapters1(a, &adapter);
        if (hr == DXGI_ERROR_NOT_FOUND) break;
        if (FAILED(hr)) return hr;
        for (UINT o = 0;; ++o) {
            ComPtr<IDXGIOutput> output;
            hr = adapter->EnumOutputs(o, &output);
            if (hr == DXGI_ERROR_NOT_FOUND) break;
            if (FAILED(hr)) return hr;
            ComPtr<IDXGIOutput6> output6;
            if (FAILED(output.As(&output6))) continue;
            DXGI_OUTPUT_DESC1 desc{};
            if (FAILED(output6->GetDesc1(&desc)) || !desc.AttachedToDesktop) continue;
            const auto r = desc.DesktopCoordinates;
            if (region.left >= r.left && region.top >= r.top && region.right <= r.right && region.bottom <= r.bottom) {
                found.adapter = adapter; found.output = output6; found.desc = desc; return S_OK;
            }
        }
    }
    return DXGI_ERROR_NOT_FOUND; // Cross-monitor and rotated capture are deliberately excluded.
}
static float WhiteLevel(const DXGI_OUTPUT_DESC1& desc) {
    constexpr float ScRgbReferenceWhiteNits = 80.f, DisplayConfigWhiteLevelScale = 1000.f;
    UINT paths = 0, modes = 0;
    if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, &paths, &modes) != ERROR_SUCCESS) return 0;
    auto p = std::make_unique<DISPLAYCONFIG_PATH_INFO[]>(paths);
    auto m = std::make_unique<DISPLAYCONFIG_MODE_INFO[]>(modes);
    if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, &paths, p.get(), &modes, m.get(), nullptr) != ERROR_SUCCESS) return 0;
    for (UINT i = 0; i < paths; ++i) {
        DISPLAYCONFIG_SOURCE_DEVICE_NAME source{};
        source.header = { DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME, sizeof(source), p[i].sourceInfo.adapterId, p[i].sourceInfo.id };
        if (DisplayConfigGetDeviceInfo(&source.header) != ERROR_SUCCESS || wcscmp(source.viewGdiDeviceName, desc.DeviceName) != 0) continue;
        DISPLAYCONFIG_SDR_WHITE_LEVEL white{};
        white.header = { DISPLAYCONFIG_DEVICE_INFO_GET_SDR_WHITE_LEVEL, sizeof(white), p[i].targetInfo.adapterId, p[i].targetInfo.id };
        if (DisplayConfigGetDeviceInfo(&white.header) == ERROR_SUCCESS) return ScRgbReferenceWhiteNits * white.SDRWhiteLevel / DisplayConfigWhiteLevelScale;
    }
    return 0; // Unknown is explicit; no silent invented monitor metadata.
}
static void Describe(const Output& output, Info& info) {
    const auto& d = output.desc;
    info = { d.DesktopCoordinates.left, d.DesktopCoordinates.top,
        d.DesktopCoordinates.right - d.DesktopCoordinates.left, d.DesktopCoordinates.bottom - d.DesktopCoordinates.top,
        0, static_cast<unsigned>(d.ColorSpace), d.BitsPerColor, static_cast<unsigned>(d.Rotation),
        d.MinLuminance, d.MaxLuminance, d.MaxFullFrameLuminance, WhiteLevel(d), 0 };
}
extern "C" __declspec(dllexport) HRESULT __cdecl ProbeInfo(RECT region, Info* info) {
    if (!info) return E_POINTER;
    Output output; const auto hr = FindOutput(region, output);
    if (SUCCEEDED(hr)) Describe(output, *info);
    return hr;
}
static HRESULT Device(const Output& output, ID3D11Device** device, ID3D11DeviceContext** context) {
    return D3D11CreateDevice(output.adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, device, nullptr, context);
}
static HRESULT ReadTextureRegion(ID3D11Device* device, ID3D11DeviceContext* context, ID3D11Texture2D* texture,
    D3D11_TEXTURE2D_DESC desc, UINT x, UINT y, UINT width, UINT height, void* bytes) {
    if (x + width > desc.Width || y + height > desc.Height) return E_INVALIDARG;
    desc.Width = width; desc.Height = height; desc.MipLevels = 1; desc.ArraySize = 1;
    desc.Usage = D3D11_USAGE_STAGING; desc.BindFlags = 0; desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ; desc.MiscFlags = 0;
    ComPtr<ID3D11Texture2D> staging;
    auto hr = device->CreateTexture2D(&desc, nullptr, &staging); if (FAILED(hr)) return hr;
    D3D11_BOX box{ x, y, 0, x + width, y + height, 1 };
    context->CopySubresourceRegion(staging.Get(), 0, 0, 0, 0, texture, 0, &box);
    D3D11_MAPPED_SUBRESOURCE mapped{};
    hr = context->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped); if (FAILED(hr)) return hr;
    const size_t rowBytes = static_cast<size_t>(width) *
        (desc.Format == DXGI_FORMAT_R16G16B16A16_FLOAT ? RgbaHalfBytesPerPixel : BgraBytesPerPixel);
    CopyMappedRows(bytes, mapped.pData, mapped.RowPitch, rowBytes, height);
    context->Unmap(staging.Get(), 0);
    return S_OK;
}

extern "C" __declspec(dllexport) HRESULT __cdecl ProbeCapture(RECT region, void* bytes, unsigned capacity, Info* info) {
    if (!bytes || !info) return E_POINTER;
    const auto w = region.right - region.left, h = region.bottom - region.top;
    if (w <= 0 || h <= 0 || static_cast<unsigned long long>(w) * h > MaxFramePixels ||
        static_cast<unsigned long long>(w) * h * RgbaHalfBytesPerPixel > capacity) return E_INVALIDARG;
    Output output;
    HRESULT hr = FindOutput(region, output); if (FAILED(hr)) return hr;
    Describe(output, *info);
    if (output.desc.Rotation != DXGI_MODE_ROTATION_IDENTITY) return DXGI_ERROR_UNSUPPORTED;
    ComPtr<ID3D11Device> device; ComPtr<ID3D11DeviceContext> context;
    hr = Device(output, &device, &context); if (FAILED(hr)) return hr;
    ComPtr<IDXGIOutputDuplication> duplication;
    const DXGI_FORMAT formats[] = { DXGI_FORMAT_R16G16B16A16_FLOAT, DXGI_FORMAT_B8G8R8A8_UNORM };
    hr = output.output->DuplicateOutput1(device.Get(), 0, ARRAYSIZE(formats), formats, &duplication);
    if (FAILED(hr)) return hr;
    // Require a desktop image, not a cursor-only update; acquisition has a bounded wait.
    ComPtr<IDXGIResource> resource;
    DXGI_OUTDUPL_FRAME_INFO frame{};
    bool acquired = false;
    constexpr int FrameDeadlineMs = 3000, AcquireFrameWaitMs = 100;
    const auto deadline = GetTickCount64() + FrameDeadlineMs;
    do {
        resource.Reset();
        hr = duplication->AcquireNextFrame(AcquireFrameWaitMs, &frame, &resource);
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) continue;
        if (FAILED(hr)) return hr;
        acquired = true;
        if (frame.LastPresentTime.QuadPart != 0) break;
        duplication->ReleaseFrame(); acquired = false;
    } while (GetTickCount64() < deadline);
    if (!acquired) return DXGI_ERROR_WAIT_TIMEOUT;
    struct Release { IDXGIOutputDuplication* p; ~Release() { p->ReleaseFrame(); } } release{duplication.Get()};
    // DXGI already masked protected pixels in the acquired desktop image, possibly outside our crop.
    info->protectedMasked = frame.ProtectedContentMaskedOut;
    ComPtr<ID3D11Texture2D> texture;
    hr = resource.As(&texture); if (FAILED(hr)) return hr;
    D3D11_TEXTURE2D_DESC desc{}; texture->GetDesc(&desc);
    info->format = desc.Format;
    if (desc.Format != formats[0] && desc.Format != formats[1]) return DXGI_ERROR_UNSUPPORTED;
    // An HDR output returning 8-bit data is not evidence of preserved HDR.
    if (output.desc.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020 && desc.Format != formats[0]) return DXGI_ERROR_UNSUPPORTED;
    const UINT x = region.left - output.desc.DesktopCoordinates.left, y = region.top - output.desc.DesktopCoordinates.top;
    hr = ReadTextureRegion(device.Get(), context.Get(), texture.Get(), desc, x, y, w, h, bytes);
    if (FAILED(hr)) return hr;
    DXGI_OUTPUT_DESC1 after{};
    hr = output.output->GetDesc1(&after);
    if (FAILED(hr)) return hr;
    if (after.ColorSpace != output.desc.ColorSpace || memcmp(&after.DesktopCoordinates, &output.desc.DesktopCoordinates, sizeof(RECT)) != 0) return DXGI_ERROR_ACCESS_LOST;
    return S_OK;
}

namespace {
using namespace winrt::Windows::Graphics::Capture;
using winrt::Windows::Graphics::SizeInt32;
using winrt::Windows::Graphics::DirectX::DirectXPixelFormat;
using winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;
using winrt::Windows::Foundation::Metadata::ApiInformation;
using Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;

struct WindowCaptureSession {
    Direct3D11CaptureFramePool pool{ nullptr };
    GraphicsCaptureSession session{ nullptr };
    ~WindowCaptureSession() {
        try { if (session) session.Close(); } catch (...) {}
        try { if (pool) pool.Close(); } catch (...) {}
    }
};

bool FrameContainsClient(const RECT& frame, const RECT& client, SizeInt32 size) {
    return frame.right - frame.left == size.Width && frame.bottom - frame.top == size.Height &&
        client.left >= frame.left && client.top >= frame.top && client.right <= frame.right && client.bottom <= frame.bottom;
}
}

extern "C" __declspec(dllexport) HRESULT __cdecl CaptureWindow(HWND window, RECT client, RECT monitor,
    void* bytes, unsigned capacity, Info* info) {
    if (!window || !bytes || !info) return E_POINTER;
    const auto width = client.right - client.left, height = client.bottom - client.top;
    if (width <= 0 || height <= 0) return E_INVALIDARG;
    const auto pixels = static_cast<unsigned long long>(width) * height;
    if (pixels > MaxFramePixels) return E_INVALIDARG;
    const auto apartment = RoInitialize(RO_INIT_MULTITHREADED);
    if (FAILED(apartment)) return apartment;
    struct Apartment { ~Apartment() { RoUninitialize(); } } uninitialize;
    try {
        if (!GraphicsCaptureSession::IsSupported()) return DXGI_ERROR_UNSUPPORTED;
        Output output;
        winrt::check_hresult(FindOutput(monitor, output));
        Describe(output, *info);
        const bool hdr = output.desc.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020;
        if (pixels * (hdr ? RgbaHalfBytesPerPixel : BgraBytesPerPixel) != capacity) return DXGI_ERROR_ACCESS_LOST;
        const auto format = hdr ? DXGI_FORMAT_R16G16B16A16_FLOAT : DXGI_FORMAT_B8G8R8A8_UNORM;
        info->format = format;

        auto factory = winrt::get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
        GraphicsCaptureItem item{ nullptr };
        winrt::check_hresult(factory->CreateForWindow(window, winrt::guid_of<GraphicsCaptureItem>(), winrt::put_abi(item)));
        const auto size = item.Size();
        if (size.Width <= 0 || size.Height <= 0 ||
            static_cast<unsigned long long>(size.Width) * size.Height > MaxFramePixels) return E_INVALIDARG;

        ComPtr<ID3D11Device> device; ComPtr<ID3D11DeviceContext> context;
        winrt::check_hresult(Device(output, &device, &context));
        ComPtr<IDXGIDevice> dxgi;
        winrt::check_hresult(device.As(&dxgi));
        winrt::com_ptr<::IInspectable> inspectable;
        winrt::check_hresult(CreateDirect3D11DeviceFromDXGIDevice(dxgi.Get(), inspectable.put()));

        constexpr int CaptureBufferCount = 1, FrameDeadlineMs = 3000, FramePollMs = 10;
        WindowCaptureSession capture;
        capture.pool = Direct3D11CaptureFramePool::CreateFreeThreaded(inspectable.as<IDirect3DDevice>(),
            static_cast<DirectXPixelFormat>(format), CaptureBufferCount, size);
        capture.session = capture.pool.CreateCaptureSession(item);
        if (ApiInformation::IsPropertyPresent(L"Windows.Graphics.Capture.GraphicsCaptureSession", L"IsCursorCaptureEnabled"))
            capture.session.IsCursorCaptureEnabled(false);
        capture.session.StartCapture();

        const auto deadline = GetTickCount64() + FrameDeadlineMs;
        auto frame = capture.pool.TryGetNextFrame();
        while (!frame && GetTickCount64() < deadline) {
            Sleep(FramePollMs);
            frame = capture.pool.TryGetNextFrame();
        }
        if (!frame) return DXGI_ERROR_WAIT_TIMEOUT;
        const auto content = frame.ContentSize();
        if (content.Width != size.Width || content.Height != size.Height) return DXGI_ERROR_ACCESS_LOST;

        RECT capturedBounds{};
        if (FAILED(DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, &capturedBounds, sizeof(capturedBounds))) ||
            !FrameContainsClient(capturedBounds, client, content)) {
            if (!GetWindowRect(window, &capturedBounds) || !FrameContainsClient(capturedBounds, client, content))
                return DXGI_ERROR_ACCESS_LOST;
        }
        ComPtr<ID3D11Texture2D> texture;
        auto surface = frame.Surface().as<IDirect3DDxgiInterfaceAccess>();
        winrt::check_hresult(surface->GetInterface(IID_PPV_ARGS(&texture)));
        D3D11_TEXTURE2D_DESC desc{}; texture->GetDesc(&desc);
        if (desc.Format != format) return DXGI_ERROR_UNSUPPORTED;
        return ReadTextureRegion(device.Get(), context.Get(), texture.Get(), desc,
            client.left - capturedBounds.left, client.top - capturedBounds.top, width, height, bytes);
    } catch (...) { return winrt::to_hresult(); }
}

// Direct2D's HDR-to-SDR effect consumes and returns linear scRGB. Output peak
// 80 nits is normalized SDR 1.0; managed code performs the final sRGB encoding.
extern "C" __declspec(dllexport) HRESULT __cdecl ProbeWindowsToneMap(unsigned width, unsigned height,
    const void* source, void* destination, unsigned byteCount, float inputPeakNits) {
    constexpr float SdrToneMapOutputNits = 80.f, MinimumToneMapInputPeakNits = 80.f;
    if (!source || !destination) return E_POINTER;
    const auto pixelCount = static_cast<unsigned long long>(width) * height;
    if (!width || !height || pixelCount > MaxFramePixels ||
        pixelCount * RgbaHalfBytesPerPixel != byteCount || !(inputPeakNits >= MinimumToneMapInputPeakNits))
        return E_INVALIDARG;

    ComPtr<ID3D11Device> d3d;
    HRESULT hr = D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        nullptr, 0, D3D11_SDK_VERSION, &d3d, nullptr, nullptr);
    if (FAILED(hr)) return hr;
    ComPtr<IDXGIDevice> dxgi;
    hr = d3d.As(&dxgi);
    if (FAILED(hr)) return hr;
    ComPtr<ID2D1Factory1> factory;
    hr = D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, IID_PPV_ARGS(&factory));
    if (FAILED(hr)) return hr;
    ComPtr<ID2D1Device> device;
    hr = factory->CreateDevice(dxgi.Get(), &device);
    if (FAILED(hr)) return hr;
    ComPtr<ID2D1DeviceContext> context;
    hr = device->CreateDeviceContext(D2D1_DEVICE_CONTEXT_OPTIONS_NONE, &context);
    if (FAILED(hr)) return hr;

    const auto rowBytes = width * RgbaHalfBytesPerPixel;
    const D2D1_SIZE_U size{width, height};
    D2D1_BITMAP_PROPERTIES1 properties{};
    properties.pixelFormat = {DXGI_FORMAT_R16G16B16A16_FLOAT, D2D1_ALPHA_MODE_IGNORE};
    properties.dpiX = properties.dpiY = USER_DEFAULT_SCREEN_DPI;
    ComPtr<ID2D1Bitmap1> input, target, readback;
    hr = context->CreateBitmap(size, source, rowBytes, properties, &input);
    if (FAILED(hr)) return hr;
    properties.bitmapOptions = D2D1_BITMAP_OPTIONS_TARGET;
    hr = context->CreateBitmap(size, nullptr, 0, properties, &target);
    if (FAILED(hr)) return hr;
    properties.bitmapOptions = D2D1_BITMAP_OPTIONS_CPU_READ | D2D1_BITMAP_OPTIONS_CANNOT_DRAW;
    hr = context->CreateBitmap(size, nullptr, 0, properties, &readback);
    if (FAILED(hr)) return hr;

    ComPtr<ID2D1Effect> effect;
    hr = context->CreateEffect(CLSID_D2D1HdrToneMap, &effect);
    if (FAILED(hr)) return hr;
    effect->SetInput(0, input.Get());
    hr = effect->SetValue(D2D1_HDRTONEMAP_PROP_INPUT_MAX_LUMINANCE, inputPeakNits);
    if (FAILED(hr)) return hr;
    hr = effect->SetValue(D2D1_HDRTONEMAP_PROP_OUTPUT_MAX_LUMINANCE, SdrToneMapOutputNits);
    if (FAILED(hr)) return hr;
    hr = effect->SetValue(D2D1_HDRTONEMAP_PROP_DISPLAY_MODE, D2D1_HDRTONEMAP_DISPLAY_MODE_SDR);
    if (FAILED(hr)) return hr;

    context->SetTarget(target.Get());
    context->BeginDraw();
    context->Clear(D2D1::ColorF(0, 0, 0, 1));
    context->DrawImage(effect.Get());
    hr = context->EndDraw();
    context->SetTarget(nullptr);
    if (FAILED(hr)) return hr;

    hr = readback->CopyFromBitmap(nullptr, target.Get(), nullptr);
    if (FAILED(hr)) return hr;
    D2D1_MAPPED_RECT mapped{};
    hr = readback->Map(D2D1_MAP_OPTIONS_READ, &mapped);
    if (FAILED(hr)) return hr;
    CopyMappedRows(destination, mapped.bits, mapped.pitch, rowBytes, height);
    readback->Unmap();
    return S_OK;
}
