package io.github.cjyue124.langlass;

import android.content.Context;
import android.content.SharedPreferences;
import android.os.Build;
import org.json.JSONArray;
import java.util.ArrayList;
import java.util.List;

// Only confirmed, successful sessions enter this list. Addresses are shortcuts,
// never grants. Certificate pins remain separate when history is disabled.
final class PhoneSettings {
    final SharedPreferences store;
    PhoneSettings(Context context) {
        store=context.getSharedPreferences("preferences",Context.MODE_PRIVATE);
    }

    static boolean valid(String label) {
        if(label==null || label.trim().isEmpty() || label.length()>24 || !label.equals(label.trim()))return false;
        for(char c:label.toCharArray()) {
            int kind=Character.getType(c);
            if(Character.isISOControl(c) || kind==Character.FORMAT || kind==Character.SURROGATE ||
                kind==Character.LINE_SEPARATOR || kind==Character.PARAGRAPH_SEPARATOR)return false;
        }
        return true;
    }

    String name() {
        String fallback=valid(Build.MODEL) ? Build.MODEL : "Android 手机";
        String text=store.getString("name",fallback);
        return valid(text) ? text : fallback;
    }

    boolean discover(){return store.getBoolean("discover",true);}
    boolean recent(){return store.getBoolean("recent",true);}
    boolean awake(){return store.getBoolean("awake",true);}
    boolean fixedTools(){return store.getBoolean("fixed_tools",false);}
    String quality(){return store.getString("quality","auto");}
    boolean smooth(){return store.getBoolean("smooth",false);}
    int fps(){return store.getInt("fps",30)==15 ? 15 : 30;}

    static final class Computer {
        final String host, name;
        final boolean busy, control, changed;
        Computer(String host,String name,boolean busy,boolean control,boolean changed) {
            this.host=host;this.name=name;this.busy=busy;this.control=control;this.changed=changed;
        }
        Computer(String host,String name){this(host,name,false,true,false);}
    }

    List<Computer> history() {
        List<Computer> out=new ArrayList<>();
        if(!recent())return out;
        try {
            JSONArray records=new JSONArray(store.getString("history","[]"));
            for(int i=0;i<Math.min(5,records.length());i++) {
                JSONArray item=records.getJSONArray(i);
                String host=MainActivity.endpoint(item.getString(0)), name=item.getString(1);
                if(host!=null && valid(name))out.add(new Computer(host,name));
            }
        }catch(org.json.JSONException ignored){}
        return out;
    }

    void record(String host,String name) {
        if(!recent() || MainActivity.endpoint(host)==null)return;
        JSONArray records=new JSONArray();
        records.put(new JSONArray().put(host).put(valid(name)?name:"Windows 电脑"));
        for(Computer other:history()) {
            if(!other.host.equals(host) && records.length()<5)
                records.put(new JSONArray().put(other.host).put(other.name));
        }
        store.edit().putString("history",records.toString()).apply();
    }
}
