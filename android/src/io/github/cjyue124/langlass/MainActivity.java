package io.github.cjyue124.langlass;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.media.projection.MediaProjectionConfig;
import android.media.projection.MediaProjectionManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.provider.Settings;
import android.text.InputFilter;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.widget.*;

public final class MainActivity extends Activity {
    private static final int PROJECT = 41, NOTIFY = 42;
    static final int INK = 0xff132c3e, SOFT = 0xff566c79, TEAL = 0xff007e76;
    private EditText host, pin;
    private TextView status;
    private LinearLayout idle, active, panel;
    private Button revoke;
    private CheckBox allow;
    private String pairingHost, pairingPin;
    private boolean wantsControl, waiting, lastActive;
    private final Handler timer = new Handler();

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        LinearLayout center = column();
        center.setGravity(Gravity.CENTER);
        center.setPadding(dp(16),dp(16),dp(16),dp(16));
        scroll.addView(center);
        panel = column();
        panel.setBackground(bg(Color.WHITE,24));
        panel.setPadding(dp(24),dp(22),dp(24),dp(19));
        center.addView(panel,new LinearLayout.LayoutParams(-1,-2));
        center.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            int w=Math.min(dp(446),r-l-dp(32));
            if (w>0 && panel.getLayoutParams().width!=w) {
                panel.getLayoutParams().width=w;
                panel.requestLayout();
            }
        });
        LinearLayout row = new LinearLayout(this);
        row.setGravity(Gravity.CENTER_VERTICAL);
        ImageView icon = new ImageView(this);
        icon.setImageResource(R.drawable.logo);
        row.addView(icon,dp(38),dp(38));
        TextView name = label("  局域网投屏",22,INK);
        name.setTypeface(Typeface.DEFAULT_BOLD);
        row.addView(name);
        add(panel,row,0);
        status=label("输入电脑上的局域网地址和临时配对码",14,SOFT);
        add(panel,status,15);
        idle=column();add(panel,idle,0);
        host=field("电脑地址  例如 192.168.1.8:47321",false);
        pin=field("6 位配对码",true);
        pin.setFilters(new InputFilter[]{new InputFilter.LengthFilter(6)});
        pin.setLetterSpacing(.14f);
        add(idle,host,14);
        add(idle,pin,10);
        add(idle,button("连接电脑  ·  控制、观看或传文件",TEAL,Color.WHITE,v->checkPeer(false)),16);
        View line=new View(this);
        line.setBackgroundColor(0xffdeebeb);
        LinearLayout.LayoutParams divider=new LinearLayout.LayoutParams(-1,dp(1));
        divider.topMargin=dp(18);
        idle.addView(line,divider);
        allow=new CheckBox(this);
        allow.setText("允许电脑操作手机");
        allow.setTextSize(15);
        allow.setTextColor(INK);
        allow.setSaveEnabled(false);
        allow.setOnCheckedChangeListener((button,checked)->{
            if (checked && !TouchService.available()) {
                button.setChecked(false);
                new AlertDialog.Builder(this).setTitle("启用手机控制")
                    .setMessage("控制手机需要在无障碍设置中启用“局域网投屏 · 手机控制”。这允许应用模拟手势和访问当前输入框。返回后请重新勾选，完成投屏授权后才会接收操作。\n\n结束控制时会自动关闭该服务。仅投屏不需要这项权限。")
                    .setPositiveButton("去设置",(d,i)->startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)))
                    .setNegativeButton("仅投屏",null).show();
            }
        });
        add(idle,allow,10);
        add(idle,button("把手机投到电脑",0xffe3f5f0,TEAL,v->checkPeer(true)),4);
        active=column();
        active.setVisibility(View.GONE);
        add(panel,active,0);
        revoke=button("停止控制，保留投屏",0xffe3f5f0,TEAL,v->ProjectionService.revoke());
        add(active,revoke,18);
        add(active,button("停止投屏",0xffbc403b,Color.WHITE,v->stopService(new Intent(this,ProjectionService.class))),12);
        TextView notice=label("TLS 加密传输 · 首次连接请核对电脑指纹",12,SOFT);
        notice.setGravity(Gravity.CENTER);
        add(panel,notice,16);
        setContentView(scroll);
        fitInsets(scroll);
        readLink(getIntent());
    }

    static void fitInsets(View view) {
        if (Build.VERSION.SDK_INT>=35) {
            view.setOnApplyWindowInsetsListener((v,insets)->{
                android.graphics.Insets edge=insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                v.setPadding(edge.left,edge.top,edge.right,edge.bottom);
                return insets;
            });
        }
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        readLink(intent);
    }

    private void readLink(Intent intent) {
        Uri uri = intent.getData();
        if (uri==null || !uri.isHierarchical() || !"langlass".equals(uri.getScheme()) || !"connect".equals(uri.getHost()) ||
            waiting || ProjectionService.active()) return;
        String addr=endpoint(uri.getQueryParameter("host")), code=uri.getQueryParameter("code");
        if (addr!=null && code!=null && code.matches("[0-9]{6}")) {
            host.setText(addr);pin.setText(code);
            allow.setChecked(false);
            status.setText("已填入配对信息，请核对电脑地址后操作");
        }
    }

    static String endpoint(String input) {
        if (input==null) return null;
        String address=input.trim().replaceFirst("^https?://","").replaceFirst("/$","");
        if (!address.matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}(:[0-9]{5})?")) return null;
        String[] pair=address.split(":");
        String[] ip=pair[0].split("\\.");
        for (String part:ip) if (Integer.parseInt(part)>255 || (part.startsWith("0") && part.length()>1)) return null;
        int a=Integer.parseInt(ip[0]), b=Integer.parseInt(ip[1]);
        if (!(pair[0].equals("127.0.0.1") || a==10 || (a==192 && b==168) || (a==172 && b>=16 && b<=31) ||
              (a==169 && b==254) || (a==100 && b>=64 && b<=127))) return null;
        int port=pair.length==1 ? 47321 : Integer.parseInt(pair[1]);
        return port>=47321 && port<=47330 ? pair[0]+":"+port : null;
    }

    private boolean validate() {
        String raw=host.getText().toString().trim();
        int hash=raw.indexOf("#code=");
        if(hash!=-1) {pin.setText(raw.substring(hash+6));raw=raw.substring(0,hash);}
        pairingHost=endpoint(raw);
        pairingPin=pin.getText().toString();
        if (pairingHost==null) {host.setError("请填写电脑端的局域网 IPv4 地址和端口");host.requestFocus();return false;}
        if (!pairingPin.matches("[0-9]{6}")) {pin.setError("请输入 6 位临时配对码");pin.requestFocus();return false;}
        host.setText(pairingHost);
        return true;
    }

    private void checkPeer(boolean cast) {
        if (waiting || ProjectionService.active() || !validate())return;
        waiting=true;
        status.setText("正在核对电脑证书…");
        final String address=pairingHost;
        new Thread(()->{
            try {
                String hash=SecureLink.fingerprint(SecureLink.inspect(address));
                runOnUiThread(()->{
                    if (isFinishing() || isDestroyed())return;
                    if(!host.getText().toString().equals(address) || !pin.getText().toString().equals(pairingPin)){
                        waiting=false;
                        status.setText("配对信息有变，请重试");
                        return;
                    }
                    String old=SecureLink.peers(this).getString(address,null);
                    if(hash.equals(old)){verified(cast);return;}
                    StringBuilder display=new StringBuilder();
                    for(int i=0;i<hash.length();i+=4) {
                        if(i!=0)display.append(i%16==0?"\n":"  ");
                        display.append(hash.substring(i,i+4));
                    }
                    String hint=(old==null?"首次连接":"证书已变更，请重新确认")+"  "+address+
                        "\n\n请点击电脑窗口下方的指纹，核对完整 SHA-256。\n\n"+display+
                        "\n\n不一致请取消。确认后将记住这台电脑的证书。";
                    new AlertDialog.Builder(this).setTitle("核对电脑身份").setMessage(hint)
                        .setPositiveButton("核对一致",(d,i)->{
                            SecureLink.peers(this).edit().putString(address,hash).apply();
                            verified(cast);
                        }).setNegativeButton("取消",(d,i)->cancelCheck()).setOnCancelListener(d->cancelCheck()).show();
                });
            } catch(Exception e) {
                runOnUiThread(()->{
                    waiting=false;
                    status.setText("无法核对证书，请检查网络、时间和电脑端版本");
                });
            }
        },"LanGlass TLS").start();
    }

    private void cancelCheck(){
        waiting=false;
        status.setText("已取消连接，未发送配对码");
    }

    private void verified(boolean cast) {
        waiting=false;
        if (ProjectionService.active())return;
        status.setText("已核对电脑证书 · TLS 加密");
        if(cast){project();return;}
        // Viewing the PC never needs accessibility access on this device.
        allow.setChecked(false);
        TouchService.release();
        startActivity(new Intent(this, ViewerActivity.class).putExtra("host",pairingHost).putExtra("code",pairingPin));
        pin.setText("");
        pairingPin=null;
    }
    private void project() {
        wantsControl=allow.isChecked() && TouchService.available();
        String message="接收电脑  "+pairingHost+"\n\n"+(wantsControl ?
            "电脑可看到完整屏幕，并能点按、滑动、返回或替换输入框文字。":"电脑仅可看到完整屏幕，不能操作手机。")+
            "\n\n通知和其他应用的内容也可能出现在画面中。可通过投屏通知或本应用随时停止。";
        new AlertDialog.Builder(this).setTitle(wantsControl?"投屏并允许控制？":"共享手机屏幕？")
            .setMessage(message).setNegativeButton("取消",null).setPositiveButton("继续",(d,i)->{
                waiting=true;
                if (Build.VERSION.SDK_INT>=33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=PackageManager.PERMISSION_GRANTED)
                    requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},NOTIFY);
                else askProjection();
            }).show();
    }

    @Override public void onRequestPermissionsResult(int code,String[] p,int[] result) {
        super.onRequestPermissionsResult(code,p,result);
        if (code==NOTIFY && waiting) askProjection();
    }

    private void askProjection() {
        MediaProjectionManager pm=getSystemService(MediaProjectionManager.class);
        Intent intent=Build.VERSION.SDK_INT>=34 ?
            pm.createScreenCaptureIntent(MediaProjectionConfig.createConfigForDefaultDisplay()) : pm.createScreenCaptureIntent();
        startActivityForResult(intent,PROJECT);
    }

    @Override protected void onActivityResult(int request,int result,Intent data) {
        super.onActivityResult(request,result,data);
        if (request!=PROJECT || !waiting) return;
        waiting=false;
        if (result!=RESULT_OK || data==null) {
            allow.setChecked(false);
            TouchService.release();
            status.setText("已取消共享");
            return;
        }
        if (!wantsControl) TouchService.release();
        pin.setText("");
        allow.setChecked(false);
        lastActive=true;
        ProjectionService.notice="正在等待电脑确认";
        startForegroundService(new Intent(this,ProjectionService.class)
            .putExtra("host",pairingHost).putExtra("code",pairingPin).putExtra("control",wantsControl)
            .putExtra("result",data));
        pairingPin=null;
    }

    @Override protected void onResume() {super.onResume(); refresh.run();}
    @Override protected void onPause() {timer.removeCallbacks(refresh);super.onPause();}
    private final Runnable refresh = new Runnable(){
        @Override public void run() {
            boolean sharing=ProjectionService.active();
            if ((sharing || lastActive) && !status.getText().toString().equals(ProjectionService.notice))
                status.setText(ProjectionService.notice);
            lastActive=sharing;
            active.setVisibility(sharing?View.VISIBLE:View.GONE);
            idle.setVisibility(sharing?View.GONE:View.VISIBLE);
            revoke.setVisibility(ProjectionService.canControl()?View.VISIBLE:View.GONE);
            if (!TouchService.available()) allow.setChecked(false);
            timer.postDelayed(this,400);
        }
    };

    private LinearLayout column() {
        LinearLayout layout=new LinearLayout(this);layout.setOrientation(LinearLayout.VERTICAL);return layout;
    }
    private void add(LinearLayout parent,View child,int margin) {
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(-1,-2);
        lp.topMargin=dp(margin);
        parent.addView(child,lp);
    }
    private int dp(int n) {return Math.round(getResources().getDisplayMetrics().density*n);}
    private TextView label(String text,int size,int color) {
        TextView v=new TextView(this);v.setText(text);v.setTextSize(size);v.setTextColor(color);return v;
    }
    private GradientDrawable bg(int color,int radius) {
        GradientDrawable d=new GradientDrawable();d.setColor(color);d.setCornerRadius(dp(radius));return d;
    }
    private EditText field(String hint,boolean number) {
        EditText v=new EditText(this);
        v.setHint(hint);v.setTextSize(16);v.setTextColor(INK);v.setHintTextColor(SOFT);v.setSingleLine(true);
        v.setInputType(number?InputType.TYPE_CLASS_NUMBER:InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_URI);
        v.setPadding(dp(14),dp(12),dp(14),dp(12));
        v.setBackground(bg(0xfff1f6f6,12));
        v.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        v.setSaveEnabled(false);
        return v;
    }
    private Button button(String name,int color,int text,View.OnClickListener action) {
        Button b=new Button(this);b.setText(name);b.setAllCaps(false);b.setTextSize(15);
        b.setTextColor(text);b.setBackground(bg(color,13));b.setMinHeight(dp(50));b.setOnClickListener(action);
        return b;
    }
}
