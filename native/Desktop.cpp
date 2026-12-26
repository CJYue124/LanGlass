// Windows SDK only. One output and one D3D11 device per active desktop session.
// A rotated/combined desktop or an unavailable duplication API uses the GDI path.
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <new>
#include "Triangle.h"
#include "Reduce.h"

using Microsoft::WRL::ComPtr;
#define LG_API extern "C" __declspec(dllexport)
#define CHECK(call) if (FAILED(call)) return false

namespace {
struct Desktop {
    ComPtr<ID3D11Device> dev;
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<IDXGIOutputDuplication> session;
    ComPtr<ID3D11Texture2D> pixels, texture, reduced;
    ComPtr<ID3D11ShaderResourceView> source;
    ComPtr<ID3D11RenderTargetView> target;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> ps;
    ComPtr<ID3D11SamplerState> sampler;
    int width, height;
    bool ready=false, cursor=false;

    bool create(const RECT &area, int w, int h) {
        width=w; height=h;
        ComPtr<IDXGIFactory1> factory;
        CHECK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
        for (UINT i=0;;++i) {
            ComPtr<IDXGIAdapter1> adapter;
            if(FAILED(factory->EnumAdapters1(i,&adapter))) break;
            for (UINT j=0;;++j) {
                ComPtr<IDXGIOutput> output;
                if(FAILED(adapter->EnumOutputs(j,&output))) break;
                DXGI_OUTPUT_DESC d={};
                if(FAILED(output->GetDesc(&d)) || !d.AttachedToDesktop ||
                    d.Rotation!=DXGI_MODE_ROTATION_IDENTITY || !EqualRect(&area,&d.DesktopCoordinates)) continue;
                ComPtr<IDXGIOutput1> display;
                CHECK(output.As(&display));
                CHECK(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_SINGLETHREADED,
                    nullptr,0,D3D11_SDK_VERSION,&dev,nullptr,&ctx));
                CHECK(display->DuplicateOutput(dev.Get(),&session));
                return setup(area.right-area.left,area.bottom-area.top);
            }
        }
        return false;
    }

    bool setup(int srcW,int srcH) {
        D3D11_TEXTURE2D_DESC d={};
        d.Width=width;
        d.Height=height;
        d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
        d.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        d.Usage=D3D11_USAGE_STAGING;
        d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        CHECK(dev->CreateTexture2D(&d,nullptr,&pixels));
        if(srcW==width && srcH==height) return true;
        d.Usage=D3D11_USAGE_DEFAULT;
        d.CPUAccessFlags=0;
        d.BindFlags=D3D11_BIND_RENDER_TARGET;
        CHECK(dev->CreateTexture2D(&d,nullptr,&reduced));
        CHECK(dev->CreateRenderTargetView(reduced.Get(),nullptr,&target));
        d.Width=srcW;
        d.Height=srcH;
        d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        CHECK(dev->CreateTexture2D(&d,nullptr,&texture));
        CHECK(dev->CreateShaderResourceView(texture.Get(),nullptr,&source));
        CHECK(dev->CreateVertexShader(lgVertex,sizeof(lgVertex),nullptr,&vs));
        CHECK(dev->CreatePixelShader(lgPixel,sizeof(lgPixel),nullptr,&ps));
        D3D11_SAMPLER_DESC sd={};
        sd.Filter=D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
        sd.AddressU=sd.AddressV=sd.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
        sd.ComparisonFunc=D3D11_COMPARISON_NEVER;
        sd.MaxAnisotropy=1;
        CHECK(dev->CreateSamplerState(&sd,&sampler));
        D3D11_VIEWPORT vp={0,0,(float)width,(float)height,0,1};
        ctx->RSSetViewports(1,&vp);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        ctx->VSSetShader(vs.Get(),nullptr,0);
        ctx->PSSetShader(ps.Get(),nullptr,0);
        ctx->OMSetRenderTargets(1,target.GetAddressOf(),nullptr);
        ctx->PSSetSamplers(0,1,sampler.GetAddressOf());
        ctx->PSSetShaderResources(0,1,source.GetAddressOf());
        return true;
    }

    // -1 = use fallback, 0 = no changes, 1 = image includes pointer,
    // 2 = pointer on a separate hardware plane, draw into our private bitmap.
    int next(unsigned char *dst,int stride) {
        if(!dst || stride<width*4) return -1;
        DXGI_OUTDUPL_FRAME_INFO info={};
        ComPtr<IDXGIResource> resource;
        HRESULT hr=session->AcquireNextFrame(ready?0:120,&info,&resource);
        if(hr==DXGI_ERROR_WAIT_TIMEOUT) return ready?0:-1;
        if(FAILED(hr)) return -1;
        ComPtr<ID3D11Texture2D> screen;
        if(FAILED(resource.As(&screen))) {session->ReleaseFrame();return -1;}
        if(info.LastMouseUpdateTime.QuadPart) cursor=info.PointerPosition.Visible!=FALSE;
        if(reduced) {
            ctx->CopyResource(texture.Get(),screen.Get());
            ctx->Draw(3,0);
            ctx->CopyResource(pixels.Get(),reduced.Get());
        } else ctx->CopyResource(pixels.Get(),screen.Get());
        D3D11_MAPPED_SUBRESOURCE map={};
        hr=ctx->Map(pixels.Get(),0,D3D11_MAP_READ,0,&map);
        session->ReleaseFrame();
        if(FAILED(hr)) return -1;
        const auto *p=static_cast<const unsigned char*>(map.pData);
        for(int y=0;y<height;y++) memcpy(dst+size_t(y)*stride,p+size_t(y)*map.RowPitch,size_t(width)*4);
        ctx->Unmap(pixels.Get(),0);
        ready=true;
        return cursor?2:1;
    }
};
}

LG_API Desktop* lg_open(int left,int top,int width,int height,int w,int h) {
    if(w<=0 || h<=0 || w>width || h>height || w>4096 || h>4096) return nullptr;
    RECT area{left,top,left+width,top+height};
    auto *reader=new(std::nothrow) Desktop;
    if(reader && reader->create(area,w,h)) return reader;
    delete reader;
    return nullptr;
}

LG_API int lg_grab(Desktop *reader,unsigned char *pixels,int stride) {
    return reader?reader->next(pixels,stride):-1;
}

LG_API void lg_close(Desktop *reader) {delete reader;}
