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

// Serve only APK assets. The JS bridge is never exposed to HTML from a remote PC.
// A single WebSocket is the only network resource used by the embedded page.
public final class ViewerActivity extends Activity {
    private static final int PICK = 7, SAVE = 8;
    private WebView browser;
    private ValueCallback<Uri[]> callback;
    private String base;
    private final Receiver receiver = new Receiver();

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        String host=MainActivity.endpoint(getIntent().getStringExtra("host"));
        String code=getIntent().getStringExtra("code");
        if (host==null || code==null || !code.matches("[0-9]{6}")) {finish();return;}
        base="http://"+host;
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
                            "img-src 'self' blob:; connect-src ws://"+host+"; base-uri 'none'; form-action 'none'");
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
        setContentView(browser);
        MainActivity.fitInsets(browser);
        browser.loadUrl(base+"/#code="+code);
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
        receiver.close();
        if (browser!=null) {
            browser.removeJavascriptInterface("LanGlassSave");
            browser.stopLoading();
            browser.destroy();
        }
        super.onDestroy();
    }
}
