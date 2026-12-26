package io.github.cjyue124.langlass;

import android.accessibilityservice.AccessibilityService;
import android.accessibilityservice.GestureDescription;
import android.app.KeyguardManager;
import android.graphics.Path;
import android.os.Bundle;
import android.view.accessibility.AccessibilityEvent;
import android.view.accessibility.AccessibilityNodeInfo;

// This service never initiates a session. No events, interface content or keystrokes
// are forwarded to the PC. Activation in Settings alone grants no remote access.
public final class TouchService extends AccessibilityService {
    private static TouchService instance;
    static boolean available(){ return instance!=null; }
    static void release() {
        TouchService old=instance;
        instance=null;
        if(old!=null)old.disableSelf();
    }
    @Override protected void onServiceConnected(){
        instance=this;
        // Disarm after an abandoned setup, even if the app was left in Settings.
        new android.os.Handler(getMainLooper()).postDelayed(()->{
            if(instance==this && !ProjectionService.canControl()) release();
        }, 5*60*1000L);
    }
    @Override public void onAccessibilityEvent(AccessibilityEvent event) { }
    @Override public void onInterrupt(){ProjectionService.revoke();}
    @Override public void onDestroy(){
        if(instance==this){instance=null;ProjectionService.revoke();}
        super.onDestroy();
    }

    static boolean perform(String action) {
        TouchService service=instance;
        if(service==null || !ProjectionService.canControl())return false;
        if(service.getSystemService(KeyguardManager.class).isKeyguardLocked())return false;
        try { return service.runAction(action); }
        catch(RuntimeException e) {return false;}
    }

    private boolean allowed(AccessibilityNodeInfo window) {
        if(window==null || window.getPackageName()==null)return false;
        String app=window.getPackageName().toString();
        return !app.equals(getPackageName()) && !app.equals("android") && !app.equals("com.android.systemui")
            && !app.contains("permissioncontroller") && !app.contains("packageinstaller") && !app.contains("settings");
    }

    private boolean runAction(String action) {
        if(action.equals("key home")) return performGlobalAction(GLOBAL_ACTION_HOME);
        AccessibilityNodeInfo root=getRootInActiveWindow();
        if(!allowed(root))return false;
        if(action.equals("key back")) return performGlobalAction(GLOBAL_ACTION_BACK);
        if(action.equals("key recent")) return performGlobalAction(GLOBAL_ACTION_RECENTS);
        if(action.startsWith("replace ")) {
            String text=action.substring(8);
            // Resolve focus in the visible app. A screen rotation can move the
            // focused view to a new window while the system still retains the old one.
            AccessibilityNodeInfo field=root.findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
            if(field==null) field=findFocus(AccessibilityNodeInfo.FOCUS_INPUT);
            if(!allowed(field)||field.getWindowId()!=root.getWindowId()||!field.isFocused()
                ||!field.isEnabled()||!field.isEditable()||field.isPassword()||text.length()>512)return false;
            Bundle args=new Bundle();
            args.putCharSequence(AccessibilityNodeInfo.ACTION_ARGUMENT_SET_TEXT_CHARSEQUENCE,text);
            return field.performAction(AccessibilityNodeInfo.ACTION_SET_TEXT,args);
        }
        String[] args=action.split(" ");
        if(args.length!=6 || !"touch".equals(args[0]))return false;
        int w=ProjectionService.screenWidth, h=ProjectionService.screenHeight;
        int x=px(args[1],w), y=px(args[2],h), x2=px(args[3],w), y2=px(args[4],h);
        long duration=Long.parseLong(args[5]);
        if(duration<40 || duration>2000)return false;
        Path path=new Path();
        path.moveTo(x,y);
        if(Math.abs(x2-x)+Math.abs(y2-y)>4) path.lineTo(x2,y2);
        GestureDescription gesture=new GestureDescription.Builder()
            .addStroke(new GestureDescription.StrokeDescription(path,0,duration)).build();
        return dispatchGesture(gesture,null,null);
    }
    private int px(String raw,int length) {
        int n=Integer.parseInt(raw);
        if(n<0 || n>65535 || length<=0)throw new IllegalArgumentException();
        return Math.round(n/65535f*(length-1));
    }
}
