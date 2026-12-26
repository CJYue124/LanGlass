// H.264 via the built-in Windows Media Foundation transforms. No codec bundle.
// Each instance stays on its session's networking thread, including COM teardown.
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mferror.h>
#include <mftransform.h>
#include <codecapi.h>
#include <wmcodecdsp.h>
#include <wrl/client.h>
#include <new>

using Microsoft::WRL::ComPtr;
#define LG_API extern "C" __declspec(dllexport)
#define REQUIRE(x) do { if(FAILED(x)) return false; } while(0)

namespace {
struct Runtime {
    bool com=false, started=false;
    bool init() {
        auto hr=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
        com=SUCCEEDED(hr);
        if(!com && hr!=RPC_E_CHANGED_MODE) return false;
        started=SUCCEEDED(MFStartup(MF_VERSION,MFSTARTUP_LITE));
        return started;
    }
    ~Runtime() {
        if(started) MFShutdown();
        if(com) CoUninitialize();
    }
};

bool makeSample(DWORD size,ComPtr<IMFSample>& sample,ComPtr<IMFMediaBuffer>& buffer){
    REQUIRE(MFCreateSample(&sample));
    REQUIRE(MFCreateMemoryBuffer(size,&buffer));
    REQUIRE(sample->AddBuffer(buffer.Get()));
    return true;
}

struct Video {
    Runtime runtime;
    ComPtr<IMFTransform> transform;
    ComPtr<ICodecAPI> api;
    ComPtr<IMFSample> sample;
    ComPtr<IMFMediaBuffer> output;
    LONGLONG sequence=0;
    UINT32 width=0,height=0,stride=0,rows=0;
    bool first=true;
    bool lowDelay(bool decode){
        REQUIRE(transform.As(&api));
        VARIANT val={};
        // Microsoft's H.264 decoder requires VT_UI4, unlike the encoder.
        if(decode){val.vt=VT_UI4;val.ulVal=1;}
        else {val.vt=VT_BOOL;val.boolVal=VARIANT_TRUE;}
        REQUIRE(api->SetValue(&CODECAPI_AVLowLatencyMode,&val));
        return true;
    }
    bool mediaType(ComPtr<IMFMediaType>& type,const GUID& subtype){
        REQUIRE(MFCreateMediaType(&type));
        REQUIRE(type->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video));
        REQUIRE(type->SetGUID(MF_MT_SUBTYPE,subtype));
        REQUIRE(type->SetUINT32(MF_MT_INTERLACE_MODE,MFVideoInterlace_Progressive));
        REQUIRE(MFSetAttributeSize(type.Get(),MF_MT_FRAME_SIZE,width,height));
        REQUIRE(MFSetAttributeRatio(type.Get(),MF_MT_FRAME_RATE,30,1));
        REQUIRE(MFSetAttributeRatio(type.Get(),MF_MT_PIXEL_ASPECT_RATIO,1,1));
        return true;
    }
    bool start(){
        REQUIRE(transform->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING,0));
        REQUIRE(transform->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM,0));
        return true;
    }
    bool buffers(){
        MFT_OUTPUT_STREAM_INFO info={};
        REQUIRE(transform->GetOutputStreamInfo(0,&info));
        sample.Reset();
        output.Reset();
        if(info.dwFlags&MFT_OUTPUT_STREAM_PROVIDES_SAMPLES)return true;
        if(!info.cbSize || info.cbSize>16*1024*1024)return false;
        return makeSample(info.cbSize,sample,output);
    }
    bool submit(IMFSample* input) {
        REQUIRE(input->SetSampleTime(sequence++*10000000/30));
        REQUIRE(input->SetSampleDuration(10000000/30));
        if(first) {
            REQUIRE(input->SetUINT32(MFSampleExtension_Discontinuity,TRUE));
            first=false;
        }
        REQUIRE(transform->ProcessInput(0,input,0));
        return true;
    }
    HRESULT read(ComPtr<IMFMediaBuffer>& data) {
        if(output)output->SetCurrentLength(0);
        MFT_OUTPUT_DATA_BUFFER item={};
        item.pSample=sample.Get();
        DWORD status=0;
        HRESULT result=transform->ProcessOutput(0,1,&item,&status);
        if(item.pEvents)item.pEvents->Release();
        ComPtr<IMFSample> owned;
        if(item.pSample!=sample.Get())owned.Attach(item.pSample);
        if(FAILED(result))return result;
        if(!item.pSample)return E_UNEXPECTED;
        return item.pSample->ConvertToContiguousBuffer(&data);
    }
};

inline BYTE byteClamp(int x){return (BYTE)(x<0?0:x>255?255:x);}
struct Decoder: Video {
    bool format(){
        for(DWORD i=0;i<32;i++){
            ComPtr<IMFMediaType> type;
            REQUIRE(transform->GetOutputAvailableType(0,i,&type));
            GUID sub={};
            if(FAILED(type->GetGUID(MF_MT_SUBTYPE,&sub)) || sub!=MFVideoFormat_NV12)continue;
            UINT32 columns=0;
            REQUIRE(MFGetAttributeSize(type.Get(),MF_MT_FRAME_SIZE,&columns,&rows));
            if(columns<width || rows<height || columns>width+64 || rows>height+64 || rows%2)return false;
            stride=MFGetAttributeUINT32(type.Get(),MF_MT_DEFAULT_STRIDE,columns);
            if(stride<columns || stride>4096)return false;
            REQUIRE(transform->SetOutputType(0,type.Get(),0));
            return buffers();
        }
        return false;
    }
    bool open(int w,int h) {
        width=w;height=h;
        if(!runtime.init())return false;
        REQUIRE(CoCreateInstance(CLSID_CMSH264DecoderMFT,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&transform)));
        if(!lowDelay(true))return false;
        ComPtr<IMFMediaType> type;
        if(!mediaType(type,MFVideoFormat_H264))return false;
        REQUIRE(transform->SetInputType(0,type.Get(),0));
        return format() && start();
    }
    void convert(const BYTE* data,BYTE *rgb,int pitch) const {
        // NV12 video range, BT.601. The decoder may pad coded height to 16 lines.
        auto uv=data+size_t(stride)*rows;
        for(UINT32 y=0;y<height;y++){
            const BYTE *luma=data+size_t(y)*stride;
            const BYTE *chroma=uv+size_t(y/2)*stride;
            BYTE *line=rgb+size_t(y)*pitch;
            for(UINT32 x=0;x<width;x+=2){
                int u=chroma[x]-128,v=chroma[x+1]-128;
                int r=409*v+128,g=-100*u-208*v+128,b=516*u+128;
                for (int k=0;k<2;k++){
                    int l=298*(luma[x+k]-16);
                    line[0]=byteClamp((l+b)>>8);
                    line[1]=byteClamp((l+g)>>8);
                    line[2]=byteClamp((l+r)>>8);
                    line[3]=255;
                    line+=4;
                }
            }
        }
    }
    int decode(const BYTE* nal,int size,BYTE* dst,int pitch) {
        if(!nal || size<5 || size>3*1024*1024 || !dst || pitch<(int)width*4)return -1;
        ComPtr<IMFSample> in;
        ComPtr<IMFMediaBuffer> bytes;
        if(!makeSample(size,in,bytes))return -1;
        BYTE *raw=nullptr;
        if(FAILED(bytes->Lock(&raw,nullptr,nullptr)))return -1;
        memcpy(raw,nal,size);
        bytes->Unlock();
        if(FAILED(bytes->SetCurrentLength(size)) || !submit(in.Get()))return -1;
        ComPtr<IMFMediaBuffer> result;
        HRESULT hr=read(result);
        if(hr==MF_E_TRANSFORM_STREAM_CHANGE && format())hr=read(result);
        if(hr==MF_E_TRANSFORM_NEED_MORE_INPUT)return 0;
        if(FAILED(hr))return -1;
        DWORD count;
        if(FAILED(result->Lock(&raw,nullptr,&count)))return -1;
        bool enough=count>=stride*rows*3/2;
        if(enough)convert(raw,dst,pitch);
        result->Unlock();
        return enough?1:-1;
    }
};
}

LG_API Decoder* lg_decoder(int width,int height) {
    if(width<16 || height<16 || width>1920 || height>1920 || width%2 || height%2 || width*height>1920*1080)return nullptr;
    auto *decoder=new(std::nothrow) Decoder;
    if(decoder && decoder->open(width,height))return decoder;
    delete decoder;
    return nullptr;
}

LG_API int lg_decode(Decoder *decoder,const BYTE *payload,int offset,int bytes,BYTE *dst,int pitch) {
    return decoder && payload && offset>=0 ? decoder->decode(payload+offset,bytes,dst,pitch) : -1;
}
LG_API void lg_decoder_close(Decoder *decoder){delete decoder;}
