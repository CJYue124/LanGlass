package io.github.cjyue124.langlass;

import android.app.AlertDialog;
import android.content.SharedPreferences;
import android.os.Bundle;
import android.text.InputFilter;
import android.view.*;
import android.widget.*;
import java.util.*;

public final class SettingsActivity extends PhoneUi {
    private PhoneSettings prefs;
    private final String[] qualities={"跟随电脑","流畅 · 720p","高清 · 1080p","精细 · 最高 1600p"};
    private final String[] qualityCodes={"auto","smooth","clear","native"};

    @Override protected void onCreate(Bundle state){
        super.onCreate(state);
        prefs=new PhoneSettings(this);
        frame("设置",v->finish(),null);
        render();
    }

    private void render(){
        int position=scroll.getScrollY();
        body.removeAllViews();
        columns();
        LinearLayout device=section(first,"设备与连接",0);
        option(device,"手机名称",prefs.name(),v->editName());
        toggle(device,"自动发现电脑","仅在设备页查找同一局域网的电脑",prefs.discover(),on->
            prefs.store.edit().putBoolean("discover",on).apply());
        toggle(device,"保留最近连接","保留最近 5 台电脑的名称和地址",prefs.recent(),on->{
            SharedPreferences.Editor edit=prefs.store.edit().putBoolean("recent",on);
            if(!on)edit.remove("history");
            edit.apply();
        });
        int count=SecureLink.peers(this).getAll().size();
        option(device,"管理电脑证书",count==0?"尚未核对过电脑":count+" 台已核对",v->certificates());
        LinearLayout pc=section(second,"在手机上看电脑",wide?0:20);
        int quality=Math.max(0,Arrays.asList(qualityCodes).indexOf(prefs.quality()));
        option(pc,"观看画质",qualities[quality],v->choose("观看画质",qualities,quality,i->
            prefs.store.edit().putString("quality",qualityCodes[i]).apply()));
        toggle(pc,"保持屏幕常亮","仅在观看或控制电脑时生效",prefs.awake(),on->
            prefs.store.edit().putBoolean("awake",on).apply());
        toggle(pc,"固定操作栏","为键盘、画质等按钮留出空间，不遮挡桌面",prefs.fixedTools(),on->
            prefs.store.edit().putBoolean("fixed_tools",on).apply());
        LinearLayout phone=section(second,"把手机投到电脑",20);
        String[] resolutions={"流畅 · 720p","高清 · 1080p"};
        int res=prefs.smooth()?0:1;
        option(phone,"投屏画质",resolutions[res],v->choose("手机投屏画质",resolutions,res,i->
            prefs.store.edit().putBoolean("smooth",i==0).apply()));
        option(phone,"帧率上限",prefs.fps()+" FPS",v->choose("手机投屏帧率",new String[]{"15 FPS","30 FPS"},
            prefs.fps()==15?0:1,i->prefs.store.edit().putInt("fps",i==0?15:30).apply()));
        String version="";
        try {version=getPackageManager().getPackageInfo(getPackageName(),0).versionName;}
        catch(android.content.pm.PackageManager.NameNotFoundException ignored){}
        TextView label=label("LanGlass   "+version+"    ·    GPL-3.0",12,SOFT);
        label.setGravity(Gravity.CENTER);add(body,label,22);
        scroll.post(()->scroll.scrollTo(0,position));
    }

    private void option(LinearLayout group,String text,String value,View.OnClickListener click) {
        if(group.getChildCount()>0)rule(group);
        LinearLayout item=row();pad(item,16,15);
        item.setMinimumHeight(dp(58));
        item.addView(label(text,15,INK));
        TextView detail=label(value,14,TEAL);
        detail.setGravity(Gravity.END);single(detail);
        flex(item,detail,10);
        item.addView(label("   ›",20,SOFT));
        add(group,item,0);action(item,0x00000000,14,click);
    }
    private interface Change {void apply(boolean on);}
    private void toggle(LinearLayout group,String text,String desc,boolean on,Change change) {
        if(group.getChildCount()>0)rule(group);
        LinearLayout item=row();pad(item,16,13);
        LinearLayout copy=column();
        add(copy,label(text,15,INK),0);
        add(copy,label(desc,12,SOFT),5);
        flex(item,copy,0);
        Switch toggle=new Switch(this);
        toggle.setContentDescription(text);
        toggle.setChecked(on);
        toggle.setOnCheckedChangeListener((b,current)->change.apply(current));
        item.addView(toggle);
        action(item,0x00000000,14,v->toggle.toggle());
        add(group,item,0);
    }
    private interface Select {void apply(int index);}
    private void choose(String title,String[] values,int selected,Select change){
        new AlertDialog.Builder(this).setTitle(title).setSingleChoiceItems(values,selected,(d,i)->{
            d.dismiss();change.apply(i);render();
        }).setNegativeButton("取消",null).show();
    }
    private void editName(){
        EditText input=field("输入手机名称",false);
        input.setFilters(new InputFilter[]{new InputFilter.LengthFilter(24)});
        input.setText(prefs.name());input.selectAll();
        AlertDialog dialog=new AlertDialog.Builder(this).setTitle("手机名称").setMessage("请求连接时，电脑上会显示这个名称。")
            .setView(input).setPositiveButton("保存",null).setNegativeButton("取消",null).show();
        dialog.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(v->{
            String value=input.getText().toString().trim();
            if(!PhoneSettings.valid(value)){input.setError("请使用 1 至 24 个普通字符");return;}
            prefs.store.edit().putString("name",value).apply();
            dialog.dismiss();render();
        });
    }
    private void certificates(){
        SharedPreferences peers=SecureLink.peers(this);
        List<String> names=new ArrayList<>(peers.getAll().keySet());
        Collections.sort(names);
        if(names.isEmpty()){
            new AlertDialog.Builder(this).setTitle("电脑证书").setMessage("首次连接时核对并确认电脑指纹后，可以在这里查看或忘记证书。")
                .setPositiveButton("知道了",null).show();
            return;
        }
        new AlertDialog.Builder(this).setTitle("已核对的电脑").setItems(names.toArray(new String[0]),(d,i)->{
            String host=names.get(i),hash=peers.getString(host,"");
            StringBuilder text=new StringBuilder();
            for(int j=0;j<hash.length();j+=4) {
                if(j>0)text.append(j%16==0?"\n":"  ");
                text.append(hash.substring(j,Math.min(hash.length(),j+4)));
            }
            new AlertDialog.Builder(this).setTitle(host)
                .setMessage("SHA-256\n\n"+text+"\n\n忘记后，下一次连接需要重新核对指纹。")
                .setPositiveButton("忘记证书",(q,index)->{peers.edit().remove(host).apply();render();})
                .setNegativeButton("关闭",null).show();
        }).setNegativeButton("关闭",null).show();
    }
}
