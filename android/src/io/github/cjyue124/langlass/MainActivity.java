package io.github.cjyue124.langlass;

import android.Manifest;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.content.res.Configuration;
import android.media.projection.MediaProjectionConfig;
import android.media.projection.MediaProjectionManager;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.provider.Settings;
import android.view.*;
import android.view.inputmethod.EditorInfo;
import android.widget.*;
import java.util.*;
import io.github.cjyue124.langlass.PhoneSettings.Computer;

public final class MainActivity extends PhoneUi {
    private static final int PROJECT=41, NOTIFY=42, DESKTOP=43;
    private static final String[] MODES={"control","view","files","cast"};
    private static final String[] TITLES={"控制电脑","仅观看","传文件","手机投屏"};
    private static final int[] SYMBOLS={CONTROL,EYE,FOLDER,MOBILE};
    private static final String[] SUBTITLES={"查看桌面并操作电脑，需要对方同意。","只查看电脑画面，不操作鼠标和键盘。",
        "只收发文件，双方都不共享屏幕。","把手机完整画面投到电脑，由手机授权。"};
    private final Handler timer=new Handler();
    private final Map<String,Computer> nearby=new LinkedHashMap<>();
    private PhoneSettings prefs;
    private ComputerFinder finder;
    private Computer selected;
    private boolean visible, pairing, waiting, wantsControl, lastActive, sharingPage, network=true, searched;
    private int mode, generation;
    private long startingUntil;
    private String pairingHost, pairingPin, message="";
    private LinearLayout liveList, recentList;
    private TextView status, summary, submit, revoke, liveTitle;
    private EditText host,pin;
    private CheckBox allow;
    private final LinearLayout[] choices=new LinearLayout[4];

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs=new PhoneSettings(this);
        if(ProjectionService.active())sharing();
        else if(!readLink(getIntent()))home("");
    }

    @Override protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        readLink(intent);
    }

    private boolean readLink(Intent intent) {
        Uri uri=intent.getData();
        if(uri==null || !uri.isHierarchical() || !"langlass".equals(uri.getScheme()) || !"connect".equals(uri.getHost()) ||
            waiting || ProjectionService.active())return false;
        String addr=endpoint(uri.getQueryParameter("host")), code=uri.getQueryParameter("code");
        if(addr==null || code==null || !code.matches("[0-9]{6}"))return false;
        chooseDevice(null);
        host.setText(addr);pin.setText(code);
        status.setText("已填入配对信息，请核对电脑地址");
        return true;
    }

    private void home(String note) {
        hideKeyboard();
        stopSearch();
        waiting=pairing=sharingPage=false;
        pairingHost=pairingPin=null;
        host=pin=null;
        for(int i=0;i<choices.length;i++)choices[i]=null;
        allow=null;
        selected=null;
        generation++;
        message=note==null?"":note;
        frame("LanGlass",null,v->startActivity(new Intent(this,SettingsActivity.class)));
        if(note!=null && !note.isEmpty()){
            TextView result=label(note,14,TEAL);
            result.setBackground(bg(MINT,12));pad(result,14,12);
            add(body,result,0);
            timer.postDelayed(()->{if(result.getParent()==body){message="";result.setVisibility(View.GONE);}},5000);
        }
        columns();
        LinearLayout title=row();
        flex(title,bold("附近的电脑",21,INK),0);
        title.addView(link("刷新",REFRESH,PAGE,TEAL,v->search(true)));
        add(first,title,4);
        liveList=column();add(first,liveList,7);
        add(first,link("手动连接",PLUS,MINT,TEAL,v->chooseDevice(null)),12);
        if(wide){recentList=column();add(first,recentList,0);}
        shortcuts();
        if(!wide){recentList=column();add(first,recentList,0);}
        renderDevices();
        if(visible)search(false);
    }

    private void stopSearch() {
        timer.removeCallbacks(repeat);
        if(finder!=null){finder.cancel();finder=null;}
    }

    private final Runnable repeat=()->search(false);
    private void search(boolean manual) {
        stopSearch();
        if(!visible || pairing || sharingPage)return;
        if(!manual && !prefs.discover()){
            nearby.clear();searched=false;renderDevices();return;
        }
        Set<String> seen=new HashSet<>();
        finder=new ComputerFinder(this,new ComputerFinder.Listener(){
            public void found(Computer computer) {
                seen.add(computer.host);
                Computer old=nearby.put(computer.host,computer);
                if(old==null || !old.name.equals(computer.name) || old.busy!=computer.busy ||
                    old.control!=computer.control || old.changed!=computer.changed)renderDevices();
            }
            public void done(boolean ready){
                boolean redraw=nearby.keySet().retainAll(seen) || network!=ready || !searched;
                network=ready;
                finder=null;
                searched=true;
                if(redraw || nearby.isEmpty() && manual)renderDevices();
                if(prefs.discover())timer.postDelayed(repeat,6000);
            }
        });
        if(manual || !searched)renderDevices();
        finder.start();
    }

    private void renderDevices(){
        if(pairing || sharingPage)return;
        liveList.removeAllViews();recentList.removeAllViews();
        if(nearby.isEmpty()){
            LinearLayout empty=column();
            empty.setGravity(Gravity.CENTER);pad(empty,20,23);card(empty,18);
            View symbol=icon(PC,TEAL,29);
            symbol.setBackground(bg(MINT,18));
            empty.addView(symbol,dp(60),dp(60));
            boolean off=!prefs.discover();
            String text=finder!=null ? "正在查找电脑…" : off && !searched ? "自动发现已关闭" :
                !network ? "请先连接局域网" : "暂未发现电脑";
            String hint=off && !searched ? "点「刷新」查找一次，或手动连接" :
                "电脑和手机需连接同一局域网\n请在电脑设置中打开「允许发现」";
            TextView heading=bold(text,17,INK),note=label(hint,14,SOFT);
            heading.setGravity(Gravity.CENTER);note.setGravity(Gravity.CENTER);
            add(empty,heading,14);add(empty,note,9);add(liveList,empty,0);
        }else for(Computer c:nearby.values())device(liveList,c,true);
        List<Computer> saved=prefs.history();
        for(Computer c:saved){
            if(nearby.containsKey(c.host))continue;
            if(recentList.getChildCount()==0){
                LinearLayout heading=row();
                flex(heading,bold("最近连接",16,INK),0);
                heading.addView(button("清空",PAGE,SOFT,v->clearHistory()));
                add(recentList,heading,14);
            }
            device(recentList,c,false);
        }
    }

    private void shortcuts(){
        String[] notes={"鼠标与键盘","查看电脑桌面","双向收发文件","投到电脑上"};
        LinearLayout actions=column();
        add(second,actions,wide ? 4 : 18);
        TextView title=bold("快捷操作",wide?20:17,INK);
        title.setMinHeight(dp(wide?46:34));
        title.setGravity(Gravity.CENTER_VERTICAL);
        add(actions,title,0);
        for(int i=0;i<4;i+=2){
            LinearLayout pair=row();
            pair.setBaselineAligned(false);
            add(actions,pair,i==0?7:10);
            for(int k=i;k<i+2;k++) {
                int index=k;
                LinearLayout item=column();pad(item,15,15);
                LinearLayout heading=row();
                int tint=index==2?0xff355eb0:index==3?0xff62509c:TEAL;
                View mark=icon(SYMBOLS[index],tint,22);
                mark.setBackground(bg(index==2?0xffeaf0ff:index==3?0xfff1ecff:MINT,12));
                heading.addView(mark,dp(39),dp(39));
                add(item,heading,0);
                add(item,bold(TITLES[k],16,INK),11);
                add(item,label(notes[k],13,SOFT),4);
                action(item,WHITE,17,v->shortcut(index));
                flex(pair,item,k==i?0:10);
            }
        }
        TextView security=label("连接需要本次配对码。首次连接时，请核对电脑上的证书指纹。",13,SOFT);
        pad(security,2,3);
        add(actions,security,15);
    }

    private void shortcut(int purpose) {
        List<Computer> available=new ArrayList<>();
        for(Computer c:nearby.values())if(!c.busy && (purpose!=0 || c.control))available.add(c);
        if(available.size()==1){chooseDevice(available.get(0),purpose);return;}
        if(nearby.isEmpty()){chooseDevice(null,purpose);return;}
        if(available.isEmpty()){
            Toast.makeText(this,purpose==0?"电脑忙碌或已关闭控制请求":"电脑正忙，请稍后重试",Toast.LENGTH_SHORT).show();
            return;
        }
        String[] labels=new String[available.size()];
        for(int i=0;i<labels.length;i++)labels[i]=available.get(i).name+"\n"+available.get(i).host;
        new AlertDialog.Builder(this).setTitle("选择电脑").setItems(labels,
            (dialog,i)->chooseDevice(available.get(i),purpose)).setNegativeButton("取消",null).show();
    }

    private void clearHistory(){
        new AlertDialog.Builder(this).setTitle("清空最近连接？")
            .setMessage("仅清除设备名称和地址，保留已核对的证书。")
            .setPositiveButton("清空",(d,i)->{prefs.store.edit().remove("history").apply();renderDevices();})
            .setNegativeButton("取消",null).show();
    }

    private void device(LinearLayout parent,Computer pc,boolean live){
        int ink=live?WHITE:INK, muted=live?0xffc4e0e3:SOFT, accent=live?0xff82ebce:TEAL;
        LinearLayout card=row();
        pad(card,16,live?22:16);
        View symbol=icon(PC,accent,25);symbol.setBackground(bg(live?0xff205560:MINT,14));
        card.addView(symbol,dp(48),dp(48));
        LinearLayout center=column();
        TextView name=bold(pc.name,live?19:16,ink);single(name);add(center,name,0);
        add(center,label(pc.host,14,muted),6);
        if(live) {
            String hint=pc.changed?"证书已变更，请核对":pc.busy?"电脑正忙":pc.control?"可连接":"可连接 · 已关闭控制";
            add(center,bold("●  "+hint,13,pc.changed||pc.busy?0xffffd399:accent),10);
        }
        flex(card,center,13);
        card.addView(label("  ›",24,accent));
        action(card,live?NAVY:WHITE,18,v->{
            if(pc.busy){Toast.makeText(this,"请先结束电脑上正在进行的连接",Toast.LENGTH_SHORT).show();return;}
            chooseDevice(pc);
        });
        add(parent,card,parent.getChildCount()==0?0:9);
    }

    private void chooseDevice(Computer pc) {
        chooseDevice(pc,pc!=null && !pc.control ? 1 : 0);
    }

    private void chooseDevice(Computer pc,int purpose) {
        stopSearch();
        generation++;
        pairing=true;sharingPage=false;
        selected=pc;waiting=false;
        mode=purpose;
        host=field("例如 192.168.1.8:47321",false);
        pin=field("6 位配对码",true);
        host.setContentDescription("电脑地址");
        pin.setContentDescription("配对码");
        if(pc!=null)host.setText(pc.host);
        allow=new CheckBox(this);
        allow.setText("允许电脑操作手机");
        allow.setTextSize(15);allow.setTextColor(INK);
        allow.setSaveEnabled(false);
        allow.setOnCheckedChangeListener((button,checked)->{
            if(checked && !TouchService.available()) {
                button.setChecked(false);
                new AlertDialog.Builder(this).setTitle("启用手机控制")
                    .setMessage("控制手机需要启用“局域网投屏 · 手机控制”无障碍服务。服务可以模拟手势并访问当前输入框。启用后请返回重新勾选。仅投屏无需此权限。\n\n控制结束时会请求自动关闭，仅在信任电脑时启用。")
                    .setPositiveButton("去设置",(d,i)->startActivity(new Intent(Settings.ACTION_ACCESSIBILITY_SETTINGS)))
                    .setNegativeButton("仅投屏",null).show();
            }
        });
        pin.setImeOptions(EditorInfo.IME_ACTION_DONE);
        pin.setOnEditorActionListener((v,action,event)->{
            if(action!=EditorInfo.IME_ACTION_DONE)return false;
            hideKeyboard();return true;
        });
        form();
    }

    private void form(){
        frame("连接电脑",v->leaveForm(),null);
        columns();
        LinearLayout card=column();pad(card,18,18);card(card,18);
        add(first,card,0);
        if(selected==null){
            add(card,bold("电脑地址",15,INK),0);
            add(card,host,10);
        }else{
            LinearLayout pc=row();
            View icon=icon(PC,TEAL,23);icon.setBackground(bg(MINT,13));
            pc.addView(icon,dp(44),dp(44));
            LinearLayout info=column();
            TextView name=bold(selected.name,18,INK);single(name);add(info,name,0);
            add(info,label(selected.host,14,SOFT),4);
            flex(pc,info,12);
            add(card,pc,0);
        }
        add(card,bold("临时配对码",15,INK),18);
        add(card,pin,10);
        LinearLayout security=row();
        security.addView(icon(LOCK,TEAL,16),dp(18),dp(18));
        status=label("TLS 加密 · 请查看电脑端显示的配对码",13,SOFT);
        flex(security,status,6);
        add(card,security,13);
        add(second,bold("连接用途",16,INK),wide?2:20);
        for(int i=0;i<4;i+=2){
            LinearLayout row=row();
            add(second,row,10);
            for(int k=i;k<i+2;k++){
                int index=k;
                choices[k]=link(TITLES[k],SYMBOLS[k],WHITE,INK,v->selectMode(index));
                flex(row,choices[k],k==i?0:9);
            }
        }
        summary=label("",14,SOFT);
        add(second,summary,13);add(second,allow,5);
        submit=button("",TEAL,WHITE,v->{hideKeyboard();checkPeer(mode==3);});
        add(second,submit,14);
        selectMode(mode);
        controlsEnabled(!waiting);
    }

    private void controlsEnabled(boolean yes) {
        host.setEnabled(yes);pin.setEnabled(yes);submit.setEnabled(yes);allow.setEnabled(yes);
        submit.setAlpha(yes?1f:.55f);
        for(int i=0;i<4;i++){
            boolean enabled=i!=0 || selected==null || selected.control;
            choices[i].setEnabled(yes&&enabled);
            choices[i].setAlpha(enabled?1f:.42f);
        }
    }

    private void selectMode(int current) {
        if(mode==3 && current!=3){
            allow.setChecked(false);
            TouchService.release();
        }
        mode=current;
        allow.setVisibility(mode==3?View.VISIBLE:View.GONE);
        String restriction=selected!=null && !selected.control && mode==1?"此电脑已关闭控制请求。":"";
        summary.setText(restriction+SUBTITLES[mode]);
        submit.setText(new String[]{"请求控制","请求观看","连接并传文件","把手机投到电脑"}[mode]);
        for(int i=0;i<choices.length;i++){
            LinearLayout tile=choices[i];
            boolean selected=i==mode;
            int color=selected?TEAL:SOFT;
            tile.setSelected(selected);
            tile.removeViewAt(0);
            tile.addView(icon(SYMBOLS[i],color,19),0,new LinearLayout.LayoutParams(dp(19),dp(19)));
            ((TextView)tile.getChildAt(1)).setTextColor(color);
            android.graphics.drawable.GradientDrawable shape=bg(selected?MINT:WHITE,13);
            shape.setStroke(dp(1),selected?TEAL:LINE);
            tile.setBackground(new android.graphics.drawable.RippleDrawable(
                android.content.res.ColorStateList.valueOf(0x23008979),shape,null));
        }
    }

    private void leaveForm(){
        if(waiting)return;
        allow.setChecked(false);
        TouchService.release();
        home("");
    }

    @Override public void onBackPressed(){
        if(pairing){leaveForm();return;}
        if(sharingPage){moveTaskToBack(true);return;}
        super.onBackPressed();
    }

    @Override public void onConfigurationChanged(Configuration config) {
        super.onConfigurationChanged(config);
        if(sharingPage)sharing();
        else if(pairing) {
            String text=status.getText().toString();
            for(View v:new View[]{host,pin,allow})if(v.getParent()!=null)((ViewGroup)v.getParent()).removeView(v);
            form();status.setText(text);
        } else home(message);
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
        controlsEnabled(false);
        int current=generation;
        status.setText("正在核对电脑证书…");
        final String address=pairingHost;
        new Thread(()->{
            try {
                String hash=SecureLink.fingerprint(SecureLink.inspect(address));
                runOnUiThread(()->{
                    if(current!=generation || isFinishing() || isDestroyed())return;
                    if(!host.getText().toString().equals(address) || !pin.getText().toString().equals(pairingPin)){
                        waiting=false;controlsEnabled(true);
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
                    if(current!=generation || isFinishing() || isDestroyed())return;
                    waiting=false;controlsEnabled(true);
                    status.setText("无法核对证书，请检查网络、时间和电脑端版本");
                });
            }
        },"LanGlass TLS").start();
    }

    private void cancelCheck(){
        waiting=false;controlsEnabled(true);
        status.setText("已取消连接，未发送配对码");
    }

    private void verified(boolean cast) {
        waiting=false;controlsEnabled(true);
        if (ProjectionService.active())return;
        status.setText("已核对电脑证书 · TLS 加密");
        if(cast){project();return;}
        // Viewing the PC never needs accessibility access on this device.
        allow.setChecked(false);
        TouchService.release();
        startActivityForResult(new Intent(this,ViewerActivity.class).putExtra("host",pairingHost)
            .putExtra("mode",MODES[mode]).putExtra("name",computerName()).putExtra("code",pairingPin),DESKTOP);
        pin.setText("");
        pairingPin=null;
    }
    private String computerName(){return selected==null?"Windows 电脑":selected.name;}

    private void project() {
        wantsControl=allow.isChecked() && TouchService.available();
        String message="接收电脑  "+pairingHost+"\n\n"+(wantsControl ?
            "电脑可看到完整屏幕，并能点按、滑动、返回或替换输入框文字。":"电脑仅可看到完整屏幕，不能操作手机。")+
            "\n\n通知和其他应用的内容也可能出现在画面中。可通过投屏通知或本应用随时停止。";
        new AlertDialog.Builder(this).setTitle(wantsControl?"投屏并允许控制？":"共享手机屏幕？")
            .setMessage(message).setNegativeButton("取消",null).setPositiveButton("继续",(d,i)->{
                waiting=true;controlsEnabled(false);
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
        if(request==DESKTOP){
            if(data!=null && data.getBooleanExtra("approved",false))home(data.getStringExtra("message"));
            else if(pairing){
                controlsEnabled(true);
                status.setText(data==null?"连接已结束":data.getStringExtra("message"));
                pin.requestFocus();
            }
            return;
        }
        if (request!=PROJECT || !waiting) return;
        waiting=false;controlsEnabled(true);
        if (result!=RESULT_OK || data==null) {
            allow.setChecked(false);
            TouchService.release();
            status.setText("已取消共享");
            return;
        }
        if (!wantsControl) TouchService.release();
        pin.setText("");
        allow.setChecked(false);
        lastActive=false;
        startingUntil=android.os.SystemClock.elapsedRealtime()+2000;
        ProjectionService.notice="正在等待电脑确认";
        startForegroundService(new Intent(this,ProjectionService.class)
            .putExtra("host",pairingHost).putExtra("code",pairingPin).putExtra("control",wantsControl)
            .putExtra("name",computerName()).putExtra("result",data));
        pairingPin=null;
        sharing();
    }


    private void sharing(){
        stopSearch();
        pairing=false;
        sharingPage=true;
        generation++;
        frame("手机投屏",null,null);
        columns();
        LinearLayout card=column();
        card.setGravity(Gravity.CENTER);
        card.setBackground(bg(NAVY,20));
        pad(card,20,24);
        View symbol=icon(MOBILE,0xff87f1d6,37);
        card.addView(symbol,dp(42),dp(42));
        liveTitle=bold(ProjectionService.notice,18,WHITE);
        liveTitle.setGravity(Gravity.CENTER);
        add(card,liveTitle,11);
        duration=bold("00:00",29,0xff89f1d4);
        duration.setGravity(Gravity.CENTER);add(card,duration,14);
        monitor=label("",14,0xffd3ece9);monitor.setGravity(Gravity.CENTER);
        add(card,monitor,10);
        add(first,card,6);
        LinearLayout details=section(second,"本次连接",wide?6:18);
        pad(details,17,14);
        receiver=bold("",16,INK);add(details,receiver,0);
        add(details,label("完整屏幕通过 TLS 传输，其他应用和通知内容也会显示。",13,SOFT),7);
        add(second,button("收起投屏界面",MINT,TEAL,v->moveTaskToBack(true)),14);
        revoke=button("停止控制，保留投屏",WHITE,TEAL,v->ProjectionService.revoke());
        add(second,revoke,12);
        revoke.setVisibility(ProjectionService.canControl()?View.VISIBLE:View.GONE);
        add(second,button("停止投屏",RED,WHITE,v->stopService(new Intent(this,ProjectionService.class))),12);
        updateMonitor();
        if(visible){timer.removeCallbacks(refresh);timer.postDelayed(refresh,450);}
    }

    private TextView duration,monitor,receiver;
    private void updateMonitor(){
        long seconds=ProjectionService.elapsedSeconds();
        String time=seconds>=3600?String.format(Locale.ROOT,"%d:%02d:%02d",seconds/3600,seconds/60%60,seconds%60):
            String.format(Locale.ROOT,"%02d:%02d",seconds/60,seconds%60);
        if(!duration.getText().toString().equals(time))duration.setText(time);
        String details=ProjectionService.details();
        if(!monitor.getText().toString().equals(details))monitor.setText(details);
        String pc=ProjectionService.destination();
        if(!receiver.getText().toString().equals(pc))receiver.setText(pc);
    }

    @Override protected void onResume() {
        super.onResume();
        visible=true;
        if(!pairing && !sharingPage && !ProjectionService.active()){
            nearby.clear();searched=false;
            renderDevices();
            search(false);
        }
        if(pairing && !TouchService.available())allow.setChecked(false);
        timer.removeCallbacks(refresh);
        refresh.run();
    }
    @Override protected void onPause() {
        visible=false;stopSearch();timer.removeCallbacks(refresh);super.onPause();
    }
    private final Runnable refresh=new Runnable(){
        @Override public void run() {
            boolean active=ProjectionService.active();
            if(active){
                if(!sharingPage)sharing();
                if(!liveTitle.getText().toString().equals(ProjectionService.notice))liveTitle.setText(ProjectionService.notice);
                revoke.setVisibility(ProjectionService.canControl()?View.VISIBLE:View.GONE);
                updateMonitor();
                lastActive=true;
            }else if(sharingPage && (lastActive || android.os.SystemClock.elapsedRealtime()>startingUntil)){
                lastActive=false;
                home(ProjectionService.notice);
            }
            timer.removeCallbacks(this);
            if(visible && sharingPage)timer.postDelayed(this,450);
        }
    };
}
