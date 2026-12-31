#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <dxgi1_2.h>
#include <d3d11.h>
#include <stdint.h>
#include <string.h>

// One instance per desktop, accessed serially from the sender loop.
namespace {
template<class T> struct Com {
    T* p = nullptr;
    Com() = default;
    Com(const Com&)=delete;
    ~Com() { if (p) p->Release(); }
    T* operator->() const { return p; }
};

struct Capture {
    static void *operator new(size_t n) noexcept { return HeapAlloc(GetProcessHeap(),0,n); }
    static void operator delete(void *p) noexcept { HeapFree(GetProcessHeap(),0,p); }
    Com<ID3D11Device> device;
    Com<ID3D11DeviceContext> context;
    Com<IDXGIOutputDuplication> duplication;
    Com<ID3D11Texture2D> staging;
    UINT width=0, height=0;
    bool first=true;
    POINT cursor{-1,-1};

    HRESULT open() {
        Com<IDXGIFactory1> factory;
        HRESULT hr = CreateDXGIFactory1(__uuidof(IDXGIFactory1), (void**)&factory.p);
        if (FAILED(hr)) return hr;
        const HMONITOR primary=MonitorFromPoint({0,0}, MONITOR_DEFAULTTOPRIMARY);
        for (UINT a=0;; ++a) {
            Com<IDXGIAdapter1> adapter;
            hr=factory->EnumAdapters1(a,&adapter.p);
            if (FAILED(hr)) return hr;
            for (UINT i=0;; ++i) {
                Com<IDXGIOutput> out;
                hr=adapter->EnumOutputs(i,&out.p);
                if (hr==DXGI_ERROR_NOT_FOUND) break;
                if (FAILED(hr)) return hr;
                DXGI_OUTPUT_DESC desc{};
                if (FAILED(out->GetDesc(&desc)) || !desc.AttachedToDesktop || desc.Monitor!=primary) continue;
                if (desc.Rotation!=DXGI_MODE_ROTATION_IDENTITY) return DXGI_ERROR_UNSUPPORTED;
                hr=D3D11CreateDevice(adapter.p,D3D_DRIVER_TYPE_UNKNOWN,nullptr,D3D11_CREATE_DEVICE_BGRA_SUPPORT,
                                     nullptr,0,D3D11_SDK_VERSION,&device.p,nullptr,&context.p);
                if (FAILED(hr)) return hr;
                Com<IDXGIOutput1> output;
                hr=out->QueryInterface(__uuidof(IDXGIOutput1), (void**)&output.p);
                if (FAILED(hr)) return hr;
                hr=output->DuplicateOutput(device.p,&duplication.p);
                if (FAILED(hr)) return hr;
                DXGI_OUTDUPL_DESC info{};
                duplication->GetDesc(&info);
                width=info.ModeDesc.Width;
                height=info.ModeDesc.Height;
                if (!width || !height || width>8192 || height>8192 || uint64_t(width)*height>34000000 ||
                    info.ModeDesc.Format!=DXGI_FORMAT_B8G8R8A8_UNORM) return DXGI_ERROR_UNSUPPORTED;
                D3D11_TEXTURE2D_DESC storage{};
                storage.Width=width; storage.Height=height;
                storage.MipLevels=1; storage.ArraySize=1; storage.SampleDesc.Count=1;
                storage.Format=info.ModeDesc.Format;
                storage.Usage=D3D11_USAGE_STAGING;
                storage.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
                return device->CreateTexture2D(&storage,nullptr,&staging.p);
            }
        }
    }

    HRESULT next(uint8_t *pixels, uint32_t capacity) {
        if (!pixels || capacity<width*height*4) return E_INVALIDARG;
        DXGI_OUTDUPL_FRAME_INFO frame{};
        Com<IDXGIResource> resource;
        HRESULT hr=duplication->AcquireNextFrame(80,&frame,&resource.p);
        if (hr==DXGI_ERROR_WAIT_TIMEOUT) return S_FALSE;
        if (FAILED(hr)) return hr;
        struct FrameGuard {
            IDXGIOutputDuplication* d;
            ~FrameGuard(){ d->ReleaseFrame(); }
        } guard{duplication.p};
        if (frame.LastMouseUpdateTime.QuadPart!=0) {
            cursor=frame.PointerPosition.Visible ? frame.PointerPosition.Position : POINT{-1,-1};
        }
        if (!first && frame.LastPresentTime.QuadPart==0) return S_FALSE;
        Com<ID3D11Texture2D> image;
        hr=resource->QueryInterface(__uuidof(ID3D11Texture2D), (void**)&image.p);
        if (FAILED(hr)) return hr;
        D3D11_TEXTURE2D_DESC actual{};
        image->GetDesc(&actual);
        if (actual.Width!=width || actual.Height!=height || actual.Format!=DXGI_FORMAT_B8G8R8A8_UNORM)
            return DXGI_ERROR_ACCESS_LOST;
        context->CopyResource(staging.p,image.p);
        D3D11_MAPPED_SUBRESOURCE map{};
        hr=context->Map(staging.p,0,D3D11_MAP_READ,0,&map);
        if (FAILED(hr)) return hr;
        const UINT stride=width*4;
        if (map.RowPitch>=stride) {
            for (UINT y=0;y<height;++y)
                memcpy(pixels+y*stride,static_cast<uint8_t*>(map.pData)+size_t(y)*map.RowPitch,stride);
        }
        context->Unmap(staging.p,0);
        if (map.RowPitch<stride) return E_FAIL;
        first=false;
        return S_OK;
    }
};
}

extern "C" __declspec(dllexport) HRESULT yq_open(Capture **result, UINT *w, UINT *h) {
    if (!result || !w || !h) return E_POINTER;
    *result=nullptr;
    auto c=new Capture();
    if (!c) return E_OUTOFMEMORY;
    HRESULT hr=c->open();
    if (FAILED(hr)) { delete c; return hr; }
    *result=c; *w=c->width; *h=c->height;
    return S_OK;
}
extern "C" __declspec(dllexport) HRESULT yq_next(Capture *c, uint8_t *data, uint32_t size) {
    return c ? c->next(data,size) : E_POINTER;
}
extern "C" __declspec(dllexport) void yq_close(Capture *c) { delete c; }
extern "C" __declspec(dllexport) void yq_cursor(Capture *c, LONG *x, LONG *y) {
    if (!c || !x || !y) return;
    *x=c->cursor.x; *y=c->cursor.y;
}
