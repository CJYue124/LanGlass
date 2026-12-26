package io.github.cjyue124.langlass;

import android.app.*;
import android.content.*;
import android.content.pm.ServiceInfo;
import android.content.res.Configuration;
import android.graphics.*;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.Image;
import android.media.ImageReader;
import android.media.projection.*;
import android.os.*;
import android.util.DisplayMetrics;
import android.view.Display;
import android.view.Surface;
import org.java_websocket.client.WebSocketClient;
import org.java_websocket.handshake.ServerHandshake;
import java.io.ByteArrayOutputStream;
import java.net.URI;
import java.nio.ByteBuffer;
import java.util.concurrent.atomic.AtomicInteger;

public final class ProjectionService extends Service {
    private static final String CHANNEL="live", STOP="io.github.cjyue124.langlass.STOP", REVOKE="io.github.cjyue124.langlass.REVOKE";
    private static volatile ProjectionService live;
    static volatile String notice="";
    private final Handler main=new Handler(Looper.getMainLooper());
    private HandlerThread worker;
    private Handler encoder;
    private MediaProjection projection;
    private VirtualDisplay virtual;
    private DisplayManager displays;
    private ImageReader reader;
    private AvcSender avc;
    private boolean jpegOnly;
    private Bitmap padded, frame;
    private Canvas canvas;
    private int width,height;
    static volatile int screenWidth, screenHeight;
    private final ByteArrayOutputStream jpeg=new ByteArrayOutputStream(256*1024);
    private String host,computerName;
    private int frameRate;
    private boolean smooth;
    private WebSocketClient socket;
    private volatile boolean streaming, ended, interactive;
    private volatile boolean requested;
    private boolean controlSession;
    private boolean listenForLock;
    private long lastMessage, nextFrame;
    private long frameNs;
    private Image pendingImage;
    private final AtomicInteger outstanding=new AtomicInteger();

    private volatile long started;
    private volatile String videoSize="";
    static long elapsedSeconds() {
        ProjectionService s=live;
        return s==null || s.started==0 ? 0:(SystemClock.elapsedRealtime()-s.started)/1000;
    }
    static String destination(){
        ProjectionService s=live;
        if(s==null || s.host==null)return "正在建立连接…";
        return (PhoneSettings.valid(s.computerName)?s.computerName:"Windows 电脑")+"   ·   "+s.host;
    }
    static String details(){
        ProjectionService s=live;
        if(s==null || s.videoSize.isEmpty())return "等待电脑确认";
        return s.videoSize+"   ·   最高 "+s.frameRate+" FPS";
    }

    static boolean active() {return live!=null && !live.ended;}
    static boolean canControl() {
        ProjectionService service=live;
        return service!=null && !service.ended && service.streaming && service.interactive;
    }
    static void revoke() {
        ProjectionService service=live;
        if(service!=null) service.main.post(service::withdraw);
    }
    private void withdraw() {
        requested=false;
        if(!interactive)return;
        interactive=false;
        send("revoke");
        TouchService.release();
        update("正在投屏 · 仅观看");
    }

    @Override public IBinder onBind(Intent i) {return null;}
    @Override public int onStartCommand(Intent intent,int flags,int startId) {
        if(intent==null || STOP.equals(intent.getAction())) {end("已停止投屏");return START_NOT_STICKY;}
        if(REVOKE.equals(intent.getAction())) {withdraw();return START_NOT_STICKY;}
        if(live!=null) return START_NOT_STICKY;
        live=this;
        host=MainActivity.endpoint(intent.getStringExtra("host"));
        String pin=intent.getStringExtra("code");
        Intent grant=intent.getParcelableExtra("result");
        if(host==null || pin==null || !pin.matches("[0-9]{6}") || grant==null){end("配对信息无效");return START_NOT_STICKY;}
        controlSession=requested=intent.getBooleanExtra("control",false) && TouchService.available();
        PhoneSettings prefs=new PhoneSettings(this);
        computerName=intent.getStringExtra("name");
        smooth=prefs.smooth();
        frameRate=prefs.fps();
        frameNs=1_000_000_000L/frameRate;
        notice="正在连接 "+host;
        NotificationManager nm=getSystemService(NotificationManager.class);
        nm.createNotificationChannel(new NotificationChannel(CHANNEL,"正在共享屏幕",NotificationManager.IMPORTANCE_LOW));
        if (Build.VERSION.SDK_INT>=29) startForeground(1,notification(),ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);
        else startForeground(1,notification());
        try {
            registerReceiver(locked,new IntentFilter(Intent.ACTION_SCREEN_OFF));
            listenForLock=true;
            worker=new HandlerThread("Screen frames");
            worker.start();
            encoder=new Handler(worker.getLooper());
            displays=getSystemService(DisplayManager.class);
            projection=getSystemService(MediaProjectionManager.class).getMediaProjection(Activity.RESULT_OK,grant);
            if(projection==null){end("未获得投屏许可");return START_NOT_STICKY;}
            projection.registerCallback(projectionEvents,main);
            connect(pin);
        } catch(RuntimeException e){end("系统无法启动投屏，请重新授权");}
        return START_NOT_STICKY;
    }

    private final BroadcastReceiver locked=new BroadcastReceiver(){
        @Override public void onReceive(Context context,Intent i){end("锁屏后已停止投屏");}
    };
    private final MediaProjection.Callback projectionEvents=new MediaProjection.Callback(){
        @Override public void onStop(){end("系统已停止共享");}
    };
    private final DisplayManager.DisplayListener rotation=new DisplayManager.DisplayListener(){
        @Override public void onDisplayChanged(int id){if(id==Display.DEFAULT_DISPLAY) scheduleResize();}
        @Override public void onDisplayAdded(int id){}
        @Override public void onDisplayRemoved(int id){}
    };
    private final Runnable updateSize = this::resize;
    private void scheduleResize() {
        Handler h=encoder;
        if (h==null || ended || !streaming) return;
        // Some displays notify before the rotated metrics are committed.
        h.removeCallbacks(updateSize);
        h.postDelayed(updateSize,150);
    }
    @Override public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        scheduleResize();
    }

    private void connect(String pin) {
        lastMessage=SystemClock.elapsedRealtime();
        socket=new WebSocketClient(URI.create("wss://"+host+"/view")){
            @Override public void onOpen(ServerHandshake response) {
                send("pair "+pin+(requested?" cast-control":" cast"));
            }
            @Override public void onMessage(String text) { main.post(()->handle(text)); }
            @Override public void onClose(int code,String reason,boolean remote) { main.post(()->end("连接已结束，请重新配对")); }
            @Override public void onError(Exception e) { main.post(()->end("无法连接，请检查电脑端和网络")); }
        };
        try { SecureLink.configure(this,socket,host); }
        catch(Exception e) { end("无法建立加密连接，请重新核对证书"); return; }
        socket.connect();
        main.postDelayed(timeout,2000);
    }

    private final Runnable timeout=new Runnable() {
        @Override public void run() {
            if(ended)return;
            if(SystemClock.elapsedRealtime()-lastMessage>12000) end("连接超时，已停止投屏");
            else main.postDelayed(this,2000);
        }
    };

    private void send(String message) {
        try { if(!ended && socket!=null && socket.isOpen()) socket.send(message); }
        catch(RuntimeException error){end("发送失败，已停止共享");}
    }

    private void handle(String msg) {
        if(ended)return;
        lastMessage=SystemClock.elapsedRealtime();
        if(msg.equals("pending")) update("正在等待电脑确认");
        else if(msg.equals("ping")) send("pong");
        else if(msg.equals("video jpeg")) {
            encoder.post(()->fallback(avc));
        }
        else if(msg.equals("ack")) {
            if (outstanding.get()>0) outstanding.decrementAndGet();
            encoder.post(this::sendLatest);
        }
        else if(msg.equals("cast-ready view") || msg.equals("cast-ready control")) {
            if(streaming)return;
            interactive=msg.endsWith("control") && requested && TouchService.available();
            if(controlSession && !interactive) TouchService.release();
            started=SystemClock.elapsedRealtime();
            streaming=true;
            new PhoneSettings(this).record(host,computerName);
            if(msg.endsWith("control") && !interactive) send("revoke");
            update(interactive?"正在投屏 · 允许电脑控制":"正在投屏 · 仅观看");
            displays.registerDisplayListener(rotation,encoder);
            encoder.post(this::resize);
        }
        else if(msg.equals("ended")) end("电脑已结束连接");
        else if(msg.equals("denied")) end("电脑拒绝了投屏请求");
        else if(msg.equals("invalid")) end("配对码无效，请核对新码");
        else if(msg.equals("expired")) end("请求已过期，请重新连接");
        else if(msg.equals("busy") || msg.equals("limited")) end("电脑正忙，请稍后重试");
        else if(interactive && (msg.startsWith("touch ") || msg.startsWith("key ") || msg.startsWith("replace "))) {
            send(TouchService.perform(msg)?"ok":"blocked");
        }
    }

    private void fallback(AvcSender current) {
        if(ended || current==null || current!=avc || jpegOnly)return;
        jpegOnly=true;
        resize();
    }

    private final AvcSender.Output videoOutput=new AvcSender.Output(){
        @Override public boolean send(byte[] packet) {
            if(ended || !socket.isOpen() || outstanding.get()>=3)return false;
            outstanding.incrementAndGet();
            socket.send(packet);
            return true;
        }
        @Override public void fallback(AvcSender sender){ProjectionService.this.fallback(sender);}
    };

    private void attach(Surface surface,int dpi) {
        if(virtual==null) {
            virtual=projection.createVirtualDisplay("LanGlass",width,height,dpi,
                DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,surface,null,encoder);
            if(virtual==null)throw new IllegalStateException("No display");
        } else {
            virtual.resize(width,height,dpi);
            virtual.setSurface(surface);
        }
    }

    // Reuse the same projection and virtual display across orientation changes.
    private void resize() {
        if (ended || !streaming) return;
        try {
            DisplayMetrics m=new DisplayMetrics();
            Display display=displays.getDisplay(Display.DEFAULT_DISPLAY);
            display.getRealMetrics(m);
            int rotation=display.getRotation();
            boolean swap=rotation==Surface.ROTATION_90 || rotation==Surface.ROTATION_270;
            Display.Mode physical=display.getMode();
            boolean landscape=(physical.getPhysicalWidth()>physical.getPhysicalHeight())!=swap;
            if ((m.widthPixels>m.heightPixels)!=landscape) {
                int old=m.widthPixels; m.widthPixels=m.heightPixels; m.heightPixels=old;
            }
            if ((reader!=null || (avc!=null && !jpegOnly)) &&
                m.widthPixels==screenWidth && m.heightPixels==screenHeight)return;
            screenWidth=m.widthPixels;screenHeight=m.heightPixels;
            float scale=Math.min(1f,Math.min((smooth?1280f:1920f)/Math.max(screenWidth,screenHeight),
                (smooth?720f:1080f)/Math.min(screenWidth,screenHeight)));
            width=Math.max(2,Math.round(screenWidth*scale/2f)*2);
            height=Math.max(2,Math.round(screenHeight*scale/2f)*2);
            videoSize=width+" × "+height;
            if(virtual!=null)virtual.setSurface(null);
            if(avc!=null){avc.close(); avc=null;}
            discardPending();
            if(reader!=null){reader.close();reader=null;}
            if(!jpegOnly) {
                avc=new AvcSender(width,height,frameRate,encoder,videoOutput);
                try {
                    attach(avc.open(),m.densityDpi);
                    return;
                } catch(java.io.IOException | RuntimeException e) {
                    avc.close();
                    avc=null;
                    jpegOnly=true;
                }
            }
            reader=ImageReader.newInstance(width,height,PixelFormat.RGBA_8888,3);
            reader.setOnImageAvailableListener(this::image,encoder);
            attach(reader.getSurface(),m.densityDpi);
            recycle();
            frame=Bitmap.createBitmap(width,height,Bitmap.Config.ARGB_8888);
            canvas=new Canvas(frame);
        } catch(RuntimeException e) {main.post(()->end("创建投屏画面失败"));}
    }

    private boolean scheduled;
    private final Runnable drain = () -> {scheduled=false;sendLatest();};
    private void discardPending() {
        if(pendingImage!=null)pendingImage.close();
        pendingImage=null;
        encoder.removeCallbacks(drain);
        scheduled=false;
        nextFrame=0;
    }

    private void image(ImageReader src) {
        if (ended || src!=reader) return;
        try {
            Image newest=src.acquireLatestImage();
            if(newest==null) return;
            if(pendingImage!=null)pendingImage.close();
            pendingImage=newest;
            sendLatest();
        } catch(RuntimeException e){main.post(()->end("画面采集中断"));}
    }

    // Replace a pending image with the freshest one during pacing or backpressure.
    // Preserve the final change even when Android stops producing new frames.
    private void sendLatest() {
        if (ended || pendingImage==null || scheduled || outstanding.get()>=2 || !socket.isOpen())return;
        long now=System.nanoTime();
        long delay=nextFrame-now;
        if(delay>500_000L) {
            scheduled=true;
            encoder.postDelayed(drain,(delay+500_000L)/1_000_000L);
            return;
        }
        if(nextFrame==0 || delay < -frameNs)nextFrame=now;
        nextFrame+=frameNs;
        try {
            try (Image img=pendingImage) {
                pendingImage=null;
                Image.Plane plane=img.getPlanes()[0];
                int stride=plane.getRowStride()/plane.getPixelStride();
                ByteBuffer data=plane.getBuffer();
                if(stride==width)frame.copyPixelsFromBuffer(data);
                else {
                    if(padded==null || padded.getWidth()!=stride){
                        if(padded!=null)padded.recycle();
                        padded=Bitmap.createBitmap(stride,height,Bitmap.Config.ARGB_8888);
                    }
                    padded.copyPixelsFromBuffer(data);
                    canvas.drawBitmap(padded,0,0,null);
                }
            }
            jpeg.reset();
            if(frame.compress(Bitmap.CompressFormat.JPEG,84,jpeg) && !ended && socket.isOpen()) {
                outstanding.incrementAndGet();
                socket.send(jpeg.toByteArray());
            }
        } catch(RuntimeException e){main.post(()->end("画面采集中断"));}
    }

    private void recycle() {
        if(padded!=null)padded.recycle();
        if(frame!=null)frame.recycle();
        padded=frame=null; canvas=null;
    }

    private PendingIntent action(String name,int id) {
        return PendingIntent.getService(this,id,new Intent(this,ProjectionService.class).setAction(name),PendingIntent.FLAG_IMMUTABLE);
    }
    private Notification notification() {
        Notification.Builder n=new Notification.Builder(this,CHANNEL).setSmallIcon(R.drawable.notification)
            .setContentTitle("局域网投屏").setContentText(notice).setOngoing(true).setOnlyAlertOnce(true)
            .setContentIntent(PendingIntent.getActivity(this,0,new Intent(this,MainActivity.class),PendingIntent.FLAG_IMMUTABLE))
            .addAction(new Notification.Action.Builder(null,"停止投屏",action(STOP,1)).build());
        if(interactive) n.addAction(new Notification.Action.Builder(null,"禁止控制",action(REVOKE,2)).build());
        return n.build();
    }
    private void update(String message) {
        if(ended)return;
        notice=message;
        getSystemService(NotificationManager.class).notify(1,notification());
    }
    private void end(String reason) {
        if(ended)return;
        notice=reason;
        ended=true;
        interactive=false;
        stopSelf();
    }

    @Override public void onDestroy() {
        if(!ended) notice="已停止投屏";
        ended=true;streaming=false;interactive=false;
        live=null;
        if(controlSession)TouchService.release();
        main.removeCallbacksAndMessages(null);
        if(listenForLock)unregisterReceiver(locked);
        if(socket!=null) {
            try { if(socket.isOpen())socket.send("bye"); } catch(RuntimeException ignored) { }
            socket.close();
        }
        if(displays!=null)displays.unregisterDisplayListener(rotation);
        if(encoder!=null) encoder.post(()->{
            discardPending();
            if(virtual!=null)virtual.release();
            if(avc!=null)avc.close();
            if(reader!=null)reader.close();
            if(projection!=null) {
                projection.unregisterCallback(projectionEvents);
                projection.stop();
            }
            recycle();
            worker.quitSafely();
        });
        stopForeground(STOP_FOREGROUND_REMOVE);
        super.onDestroy();
    }
}
