package io.github.cjyue124.langlass;

import android.media.MediaCodec;
import android.media.MediaCodecInfo;
import android.media.MediaFormat;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.view.Surface;
import java.io.IOException;
import java.nio.ByteBuffer;

// MediaProjection writes directly to the device codec. Nothing is recorded.
// Frames use Annex B with the codec's own SPS/PPS repeated on sync frames.
final class AvcSender extends MediaCodec.Callback {
    interface Output {
        boolean send(byte[] packet);
        void fallback(AvcSender source);
    }
    private final Handler worker;
    private final Output output;
    private final int width,height,fps;
    private MediaCodec codec;
    private Surface surface;
    private byte[] headers;
    private boolean waiting=true,closed,delivered;
    private final Runnable timeout=()->{if(!delivered)fail();};

    AvcSender(int w,int h,int rate,Handler worker,Output output) {
        this.worker=worker;
        this.output=output;
        width=w;
        height=h;
        fps=rate;
    }

    Surface open() throws IOException {
        MediaFormat type=MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC,width,height);
        type.setInteger(MediaFormat.KEY_COLOR_FORMAT,MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface);
        type.setInteger(MediaFormat.KEY_FRAME_RATE,fps);
        type.setInteger(MediaFormat.KEY_BIT_RATE,Math.min(10_000_000,Math.max(2_000_000,width*height*(fps==15?3:5))));
        type.setInteger(MediaFormat.KEY_I_FRAME_INTERVAL,1);
        type.setInteger(MediaFormat.KEY_PRIORITY,0);
        if(Build.VERSION.SDK_INT>=29) {
            type.setFloat(MediaFormat.KEY_MAX_FPS_TO_ENCODER,(float)fps);
            type.setInteger(MediaFormat.KEY_MAX_B_FRAMES,0);
        }
        codec=MediaCodec.createEncoderByType(MediaFormat.MIMETYPE_VIDEO_AVC);
        codec.setCallback(this,worker);
        codec.configure(type,null,null,MediaCodec.CONFIGURE_FLAG_ENCODE);
        surface=codec.createInputSurface();
        codec.start();
        worker.postDelayed(timeout,1800);
        return surface;
    }

    @Override public void onInputBufferAvailable(MediaCodec c,int index) { }
    @Override public void onError(MediaCodec c,MediaCodec.CodecException e) {fail();}
    @Override public void onOutputFormatChanged(MediaCodec c,MediaFormat format) {
        if(closed)return;
        ByteBuffer sps=format.getByteBuffer("csd-0"), pps=format.getByteBuffer("csd-1");
        if(sps!=null && pps!=null) {
            headers=new byte[sps.remaining()+pps.remaining()];
            int size=sps.remaining();
            sps.get(headers,0,size);
            pps.get(headers,size,pps.remaining());
        }
    }

    @Override public void onOutputBufferAvailable(MediaCodec c,int index,MediaCodec.BufferInfo info) {
        if(closed)return;
        try {
            ByteBuffer b=c.getOutputBuffer(index);
            if(b==null || info.size==0)return;
            b.position(info.offset);
            b.limit(info.offset+info.size);
            if((info.flags & MediaCodec.BUFFER_FLAG_CODEC_CONFIG)!=0) {
                headers=new byte[info.size];
                b.get(headers);
                return;
            }
            boolean key=(info.flags & MediaCodec.BUFFER_FLAG_KEY_FRAME)!=0;
            if(waiting && !key)return;
            int prefix=key && headers!=null ? headers.length:0;
            if(info.size+prefix+6>3*1024*1024){fail();return;}
            byte[] packet=new byte[6+prefix+info.size];
            packet[0]='V';
            packet[1]=(byte)(key?1:0);
            packet[2]=(byte)(width>>8); packet[3]=(byte)width;
            packet[4]=(byte)(height>>8); packet[5]=(byte)height;
            if(prefix>0)System.arraycopy(headers,0,packet,6,prefix);
            b.get(packet,6+prefix,info.size);
            if(output.send(packet)) {
                waiting=false;
                delivered=true;
            } else {
                // A missing reference makes dependent frames invalid. Resume
                // only at a key frame rather than piling up old pictures.
                waiting=true;
                Bundle sync=new Bundle();
                sync.putInt(MediaCodec.PARAMETER_KEY_REQUEST_SYNC_FRAME,0);
                c.setParameters(sync);
            }
        } catch(RuntimeException e) {fail();}
        finally {
            try {c.releaseOutputBuffer(index,false);}catch(RuntimeException e){fail();}
        }
    }

    private void fail(){
        if(!closed)worker.post(()->{if(!closed)output.fallback(this);});
    }

    void close() {
        if(closed)return;
        closed=true;
        worker.removeCallbacks(timeout);
        if(codec!=null){
            try {codec.stop();}catch(RuntimeException ignored){}
            codec.release();
        }
        if(surface!=null)surface.release();
    }
}
