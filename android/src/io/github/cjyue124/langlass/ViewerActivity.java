package io.github.cjyue124.langlass;

import android.app.Activity;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.util.Base64;
import android.webkit.*;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.util.Arrays;
import java.util.HashMap;
import java.util.Map;
import java.net.URI;
import java.nio.ByteBuffer;
import org.java_websocket.client.WebSocketClient;
import org.java_websocket.handshake.ServerHandshake;
import java.nio.charset.StandardCharsets;

// Serve only APK assets. The JS bridge is never exposed to HTML from a remote PC.
// A single WebSocket is the only network resource used by the embedded page.
public final class ViewerActivity extends Activity {
    private static final int PICK = 7, SAVE = 8;
    private WebView browser;
    private ValueCallback<Uri[]> callback;
    private String base,mode;
    private boolean approved;
    private final Link link = new Link();
    private final Receiver receiver = new Receiver();

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        String host=MainActivity.endpoint(getIntent().getStringExtra("host"));
        String code=getIntent().getStringExtra("code");
        if (host==null || code==null || !code.matches("[0-9]{6}")) {finish();return;}
        mode=getIntent().getStringExtra("mode");
        if(!"control".equals(mode) && !"view".equals(mode) && !"files".equals(mode)){finish();return;}
        base="https://"+host;
        browser=new WebView(this);
        WebSettings s=browser.getSettings();
        s.setJavaScriptEnabled(true);
        s.setAllowFileAccess(false);
        s.setAllowContentAccess(false);
        s.setCacheMode(WebSettings.LOAD_NO_CACHE);
        s.setSaveFormData(false);
        browser.setWebViewClient(new WebViewClient(){
            @Override public boolean shouldOverrideUrlLoading(WebView view,WebResourceRequest req){return true;}
            @Override public WebResourceResponse shouldInterceptRequest(WebView view,WebResourceRequest req) {
                Uri uri=req.getUrl();
                String path=uri.getPath();
                if (base.equals(uri.getScheme()+"://"+uri.getAuthority()) && path!=null && path.startsWith("/")) {
                    String name="/".equals(path)?"index.html":path.substring(1);
                    if (Arrays.asList("index.html","viewer.css","viewer.js","gestures.js","files.js").contains(name)) {
                        Map<String,String> headers=new HashMap<>();
                        headers.put("Content-Security-Policy","default-src 'none'; script-src 'self'; style-src 'self'; "+
                            "img-src 'self' blob:; connect-src 'none'; base-uri 'none'; form-action 'none'");
                        String type=name.endsWith("js")?"text/javascript":name.endsWith("css")?"text/css":"text/html";
                        try {
                            return new WebResourceResponse(type,"utf-8",200,"OK",headers,getAssets().open(name));
                        } catch(IOException ignored) { }
                    }
                }
                return new WebResourceResponse("text/plain","utf-8",403,"Forbidden",null,new ByteArrayInputStream(new byte[0]));
            }
        });
        browser.setWebChromeClient(new WebChromeClient(){
            @Override public boolean onJsConfirm(WebView view,String url,String message,JsResult result) {
                new android.app.AlertDialog.Builder(ViewerActivity.this)
                    .setMessage(message).setPositiveButton("继续",(d,i)->result.confirm())
                    .setNegativeButton("取消",(d,i)->result.cancel()).setOnCancelListener(d->result.cancel()).show();
                return true;
            }
            @Override public boolean onShowFileChooser(WebView view,ValueCallback<Uri[]> result,FileChooserParams p) {
                if (callback!=null) callback.onReceiveValue(null);
                callback=result;
                Intent i=new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("*/*").putExtra(Intent.EXTRA_ALLOW_MULTIPLE,true);
                startActivityForResult(i,PICK);
                return true;
            }
        });
        browser.addJavascriptInterface(receiver,"LanGlassSave");
        browser.addJavascriptInterface(link,"LanGlassLink");
        if(!"files".equals(mode) && new PhoneSettings(this).awake())browser.setKeepScreenOn(true);
        setContentView(browser);
        MainActivity.fitInsets(browser);
        browser.loadUrl(base+"/#code="+code);
    }

    private void leave(String message){
        if(isFinishing() || isDestroyed())return;
        setResult(RESULT_OK,new Intent().putExtra("message",message).putExtra("approved",approved));
        finish();
    }

    @Override public void onBackPressed(){
        if(!approved){leave("已取消连接");return;}
        browser.evaluateJavascript("(()=>{for(const id of ['settings','typing','files']){"+
            "if(!document.getElementById(id).hidden){const button=document.getElementById("+
            "id==='settings'?'closeSettings':id==='typing'?'closeTyping':'closeFiles');"+
            "if(button && !button.hidden){button.click();return true;}}}return false;})()",value->{
            if(!"true".equals(value) && !isFinishing())new android.app.AlertDialog.Builder(this)
                .setTitle("断开与电脑的连接？").setMessage("当前会话和进行中的文件传输将结束。")
                .setNegativeButton("继续连接",null).setPositiveButton("断开",(d,i)->leave("已断开连接")).show();
        });
    }

    @Override protected void onActivityResult(int request,int result,Intent data) {
        super.onActivityResult(request,result,data);
        if (request==PICK && callback!=null) {
            Uri[] selected=null;
            if (result==RESULT_OK && data!=null) {
                if (data.getClipData()!=null) {
                    int count=data.getClipData().getItemCount();
                    selected=new Uri[count];
                    for(int i=0;i<count;i++) selected[i]=data.getClipData().getItemAt(i).getUri();
                } else if (data.getData()!=null) selected=new Uri[]{data.getData()};
            }
            if (selected!=null) for(Uri uri:selected) if(uri==null || !"content".equals(uri.getScheme())) {selected=null;break;}
            callback.onReceiveValue(selected);
            callback=null;
        }
        if (request==SAVE) {
            Uri uri=result==RESULT_OK && data!=null?data.getData():null;
            receiver.location(uri);
        }
    }

    // The bundled page cannot initiate arbitrary network requests. Native TLS
    // sockets are tied to the one confirmed host. Ignore late events on reconnect.
    private final class Link {
        private volatile WebSocketClient client;
        private volatile int current;
        private volatile boolean disposed;

        // Send messages to the packaged page through one private ordered channel.
        // Avoid parsing a new JavaScript program for each video frame.
        private WebMessagePort down;
        private void event(WebSocketClient sender,int id,String kind,String data){
            runOnUiThread(()->{
                if(client==sender && current==id && down!=null && !isFinishing() && !isDestroyed())
                    down.postMessage(new WebMessage(kind+data));
            });
        }
        private void channel(int id) {
            if (disposed || current!=id || isFinishing() || isDestroyed())return;
            WebMessagePort[] pair=browser.createWebMessageChannel();
            down=pair[0];
            browser.postWebMessage(new WebMessage("LanGlass:"+id,new WebMessagePort[]{pair[1]}),Uri.parse(base));
        }
        @JavascriptInterface public String mode(){return mode;}
        @JavascriptInterface public boolean fixedTools(){return new PhoneSettings(ViewerActivity.this).fixedTools();}
        @JavascriptInterface public String quality(){return new PhoneSettings(ViewerActivity.this).quality();}
        @JavascriptInterface public void approved(){
            runOnUiThread(()->{
                if(approved || isFinishing() || isDestroyed())return;
                approved=true;
                new PhoneSettings(ViewerActivity.this).record(base.substring(8),getIntent().getStringExtra("name"));
            });
        }
        @JavascriptInterface public void leave(String message){
            runOnUiThread(()->ViewerActivity.this.leave(message));
        }
        @JavascriptInterface public synchronized void open(int id) {
            if(disposed)return;
            shutdown();
            current=id;
            runOnUiThread(()->channel(id));
            String host=base.substring(8);
            client=new WebSocketClient(URI.create("wss://"+host+"/view")){
                @Override public void onOpen(ServerHandshake response){event(this,id,"O","");}
                @Override public void onMessage(String text){event(this,id,"T",text);}
                @Override public void onMessage(ByteBuffer bytes){
                    if(bytes.remaining()>8*1024*1024){close();return;}
                    // One code unit per byte. The receiver recovers the original bytes.
                    event(this,id,"B",StandardCharsets.ISO_8859_1.decode(bytes).toString());
                }
                @Override public void onClose(int code,String reason,boolean remote){event(this,id,"C","");}
                @Override public void onError(Exception e){event(this,id,"C","");}
            };
            try { SecureLink.configure(ViewerActivity.this,client,host); client.connect(); }
            catch(Exception e){event(client,id,"C","");}
        }
        @JavascriptInterface public synchronized void send(int id,String data,boolean binary) {
            if(client==null || current!=id || data==null || data.length()>44000)return;
            try {
                if(binary)client.send(Base64.decode(data,Base64.NO_WRAP));
                else client.send(data);
            } catch(RuntimeException e) {event(client,id,"C","");}
        }
        @JavascriptInterface public synchronized void close(int id){if(current==id)shutdown();}
        private void shutdown(){
            WebSocketClient ws=client;
            client=null;
            if(ws!=null) ws.close();
            runOnUiThread(()->{
                if(down!=null){down.close();down=null;}
            });
        }
        synchronized void dispose(){disposed=true;shutdown();}
    }

    private final class Receiver {
        private String item, picker;
        private OutputStream stream;
        private Uri document;
        private long written;
        @JavascriptInterface public synchronized void choose(String id,String name) {
            if (picker!=null || item!=null || !id.matches("[a-f0-9]{16}") || name.isEmpty() || name.length()>230) return;
            item=picker=id;
            runOnUiThread(()->{
                if(isFinishing()) return;
                Intent i=new Intent(Intent.ACTION_CREATE_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE)
                    .setType("application/octet-stream").putExtra(Intent.EXTRA_TITLE,name);
                startActivityForResult(i,SAVE);
            });
        }
        synchronized void location(Uri uri) {
            String id=picker;
            picker=null;
            if (id==null || !id.equals(item)) return;
            if (uri!=null && "content".equals(uri.getScheme())) {
                try {
                    stream=getContentResolver().openOutputStream(uri,"w");
                    document=uri;
                    written=0;
                } catch(IOException|SecurityException ignored) { }
            }
            boolean ok=stream!=null;
            if (!ok) item=null;
            browser.evaluateJavascript("window.onSaveLocation('"+id+"',"+ok+")",null);
        }
        @JavascriptInterface public synchronized boolean write(String id,String data) {
            if (stream==null || !id.equals(item) || data.length()>44000) return false;
            try {
                byte[] part=Base64.decode(data,Base64.NO_WRAP);
                written+=part.length;
                if(written>128L*1024*1024) return false;
                stream.write(part);
                return true;
            } catch(IOException|IllegalArgumentException error) { return false; }
        }
        @JavascriptInterface public synchronized boolean finish(String id) {
            if (stream==null || !id.equals(item)) return false;
            try {
                stream.close();
                stream=null;item=null;document=null;
                return true;
            } catch(IOException e){abort(id);return false;}
        }
        @JavascriptInterface public synchronized void abort(String id) {
            if (id==null || !id.equals(item)) return;
            if (stream!=null) {
                try {stream.close();} catch(IOException ignored){}
                // ACTION_CREATE_DOCUMENT has created a fresh document for this transfer.
                if (document!=null) {
                    try {android.provider.DocumentsContract.deleteDocument(getContentResolver(),document);}
                    catch(Exception ignored) { }
                }
            }
            stream=null;item=null;document=null;
        }
        synchronized void close(){abort(item);}
    }

    @Override protected void onDestroy() {
        if (callback!=null) callback.onReceiveValue(null);
        link.dispose();
        receiver.close();
        if (browser!=null) {
            browser.removeJavascriptInterface("LanGlassLink");
            browser.removeJavascriptInterface("LanGlassSave");
            browser.stopLoading();
            browser.destroy();
        }
        super.onDestroy();
    }
}
