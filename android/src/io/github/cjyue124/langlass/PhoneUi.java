package io.github.cjyue124.langlass;

import android.app.Activity;
import android.graphics.*;
import android.graphics.drawable.*;
import android.content.res.ColorStateList;
import android.os.Build;
import android.text.InputFilter;
import android.text.InputType;
import android.text.TextUtils;
import android.view.*;
import android.view.inputmethod.InputMethodManager;
import android.widget.*;

// Small native views shared by the device list, pair screen and settings.
abstract class PhoneUi extends Activity {
    static final int INK=0xff152e43, SOFT=0xff546b7c, TEAL=0xff00766d, MINT=0xffdef5ef,
        LINE=0xffdce7ea, PAGE=0xfff2f6f8, NAVY=0xff123645, RED=0xffb43836, WHITE=Color.WHITE;
    static final int PC=1, CONTROL=2, EYE=3, FOLDER=4, MOBILE=5, SETTINGS=6, PLUS=7, REFRESH=8, BACK=9, LOCK=10;
    LinearLayout body,first,second;
    ScrollView scroll;
    boolean wide;

    int dp(int n){return Math.round(getResources().getDisplayMetrics().density*n);}
    void pad(View v,int x,int y){v.setPadding(dp(x),dp(y),dp(x),dp(y));}
    LinearLayout column() {
        LinearLayout box=new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        return box;
    }
    LinearLayout row() {
        LinearLayout box=new LinearLayout(this);
        box.setGravity(Gravity.CENTER_VERTICAL);
        return box;
    }
    void add(LinearLayout parent,View child,int margin) {
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(-1,-2);
        lp.topMargin=dp(margin);
        parent.addView(child,lp);
    }
    void flex(LinearLayout parent,View view,int gap) {
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(0,-2,1);
        lp.leftMargin=dp(gap);
        parent.addView(view,lp);
    }
    GradientDrawable bg(int color,int radius){
        GradientDrawable d=new GradientDrawable();
        d.setColor(color);d.setCornerRadius(dp(radius));return d;
    }
    void card(View v,int radius){
        GradientDrawable surface=bg(WHITE,radius);
        surface.setStroke(Math.max(1,dp(1)),LINE);
        v.setBackground(surface);
    }
    void action(View v,int color,int radius,View.OnClickListener click){
        v.setBackground(new RippleDrawable(ColorStateList.valueOf(0x2600a08c),bg(color,radius),null));
        v.setOnClickListener(click);
        v.setFocusable(true);
    }
    TextView label(String text,int size,int color) {
        TextView v=new TextView(this);
        v.setText(text);v.setTextSize(size);v.setTextColor(color);
        v.setIncludeFontPadding(false);
        v.setLineSpacing(dp(2),1);
        return v;
    }
    TextView bold(String text,int size,int color) {
        TextView v=label(text,size,color);
        v.setTypeface(Typeface.DEFAULT_BOLD);
        return v;
    }
    void single(TextView v){
        v.setSingleLine(true);v.setEllipsize(TextUtils.TruncateAt.END);
    }
    TextView button(String text,int bg,int fg,View.OnClickListener click){
        TextView v=bold(text,15,fg);
        v.setGravity(Gravity.CENTER);
        v.setMinHeight(dp(48));
        pad(v,14,10);
        action(v,bg,13,click);
        return v;
    }
    View icon(int id,int color,int size){
        return new Symbol(id,color,size);
    }
    LinearLayout link(String text,int symbol,int bg,int color,View.OnClickListener click){
        LinearLayout b=row();
        b.setGravity(Gravity.CENTER);
        b.setMinimumHeight(dp(46));
        pad(b,12,8);
        if(symbol!=0)b.addView(icon(symbol,color,19),dp(19),dp(19));
        TextView t=bold(text,14,color);
        if(symbol!=0)t.setPadding(dp(7),0,0,0);
        b.addView(t);
        action(b,bg,13,click);
        return b;
    }
    LinearLayout section(LinearLayout parent,String name,int margin) {
        LinearLayout group=column();
        add(parent,bold(name,16,INK),margin);
        add(parent,group,10);card(group,17);
        return group;
    }
    void rule(LinearLayout p){
        View line=new View(this);line.setBackgroundColor(LINE);
        LinearLayout.LayoutParams lp=new LinearLayout.LayoutParams(-1,Math.max(1,dp(1)));
        lp.leftMargin=lp.rightMargin=dp(16);p.addView(line,lp);
    }
    EditText field(String hint,boolean digits){
        EditText v=new EditText(this);
        v.setSingleLine(true);
        v.setHint(hint);v.setTextColor(INK);v.setHintTextColor(SOFT);v.setTextSize(digits ? 21:16);
        v.setInputType(digits ? InputType.TYPE_CLASS_NUMBER :
            InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_URI|InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        v.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO);
        v.setSaveEnabled(false);
        if(digits){
            v.setFilters(new InputFilter[]{new InputFilter.LengthFilter(6)});
            v.setGravity(Gravity.CENTER);v.setLetterSpacing(.15f);
            v.setTypeface(Typeface.MONOSPACE,Typeface.BOLD);
        }
        v.setMinHeight(dp(52));
        pad(v,13,12);v.setBackground(bg(PAGE,12));
        return v;
    }

    void hideKeyboard() {
        View focus=getCurrentFocus();
        if(focus!=null) {
            getSystemService(InputMethodManager.class).hideSoftInputFromWindow(focus.getWindowToken(),0);
            focus.clearFocus();
        }
    }

    void frame(String title,View.OnClickListener back,View.OnClickListener settings){
        wide=getResources().getConfiguration().screenWidthDp>=680;
        FrameLayout page=new FrameLayout(this);
        page.setBackgroundColor(PAGE);
        LinearLayout center=column();
        int w=Math.min(getResources().getConfiguration().screenWidthDp,wide?900:540);
        page.addView(center,new FrameLayout.LayoutParams(dp(w),-1,Gravity.CENTER_HORIZONTAL));
        center.setPadding(dp(wide?24:18),0,dp(wide?24:18),0);
        center.setFocusableInTouchMode(true);
        LinearLayout bar=row();bar.setMinimumHeight(dp(68));
        if(back==null){
            ImageView mark=new ImageView(this);mark.setImageResource(R.drawable.logo);
            bar.addView(mark,dp(33),dp(33));
        }else{
            View arrow=icon(BACK,INK,21);arrow.setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_YES);arrow.setContentDescription("返回");
            action(arrow,WHITE,14,back);
            bar.addView(arrow,dp(42),dp(42));
        }
        TextView name=bold(title,back==null?22:20,INK);single(name);
        flex(bar,name,11);
        if(settings!=null)bar.addView(link("设置",SETTINGS,WHITE,TEAL,settings));
        add(center,bar,0);
        scroll=new ScrollView(this);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.setOverScrollMode(View.OVER_SCROLL_IF_CONTENT_SCROLLS);
        center.addView(scroll,new LinearLayout.LayoutParams(-1,0,1));
        body=column();body.setPadding(0,dp(6),0,dp(24));
        scroll.addView(body,new ScrollView.LayoutParams(-1,-2));
        setContentView(page);
        fitInsets(page);
        page.addOnLayoutChangeListener((v,l,t,r,b,ol,ot,or,ob)->{
            int max=Math.min(dp(w),r-l-v.getPaddingLeft()-v.getPaddingRight());
            if(max>0 && center.getLayoutParams().width!=max){
                center.getLayoutParams().width=max;center.requestLayout();
            }
        });
        center.requestFocus();
    }

    void columns() {
        first=body;
        second=body;
        if(wide){
            LinearLayout pair=row();
            pair.setGravity(Gravity.TOP);
            add(body,pair,0);
            first=column();second=column();
            flex(pair,first,0);flex(pair,second,18);
        }
    }

    static void fitInsets(View view) {
        if(Build.VERSION.SDK_INT>=35) {
            view.setOnApplyWindowInsetsListener((v,insets)->{
                Insets edge=insets.getInsets(WindowInsets.Type.systemBars() | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                v.setPadding(edge.left,edge.top,edge.right,edge.bottom);
                return insets;
            });
        }
    }

    private final class Symbol extends View {
        final int shape,extent;
        final Paint p=new Paint(Paint.ANTI_ALIAS_FLAG);
        Symbol(int id,int color,int size) {
            super(PhoneUi.this);
            p.setColor(color);p.setStyle(Paint.Style.STROKE);
            p.setStrokeJoin(Paint.Join.ROUND);p.setStrokeCap(Paint.Cap.ROUND);p.setStrokeWidth(1.8f);
            shape=id;extent=dp(size);
            setImportantForAccessibility(IMPORTANT_FOR_ACCESSIBILITY_NO);
        }
        @Override protected void onDraw(Canvas c){
            float s=extent/24f;
            c.translate((getWidth()-extent)/2f,(getHeight()-extent)/2f);
            c.scale(s,s);
            Path path=new Path();
            switch(shape) {
                case PC:
                    c.drawRoundRect(2,3,22,17,2,2,p);
                    c.drawLine(12,17,12,21,p);c.drawLine(7,21,17,21,p);break;
                case CONTROL:
                    path.moveTo(4,3);path.lineTo(21,10);path.lineTo(14,12);
                    path.lineTo(20,19);path.lineTo(17,22);path.lineTo(10,15);
                    path.lineTo(8,21);path.close();c.drawPath(path,p);break;
                case EYE:
                    path.moveTo(1,12);path.cubicTo(7,2,17,2,23,12);
                    path.cubicTo(17,22,7,22,1,12);c.drawPath(path,p);c.drawCircle(12,12,3,p);break;
                case FOLDER:
                    path.moveTo(2,5);path.lineTo(10,5);path.lineTo(13,8);path.lineTo(22,8);
                    path.lineTo(22,20);path.lineTo(2,20);path.close();c.drawPath(path,p);c.drawLine(2,11,22,11,p);break;
                case MOBILE:
                    c.drawRoundRect(6,2,18,22,2,2,p);c.drawLine(10,18.5f,14,18.5f,p);break;
                case SETTINGS:
                    c.drawCircle(12,12,7,p);c.drawCircle(12,12,2.4f,p);
                    for(int i=0;i<8;i++){c.drawLine(12,2.2f,12,5,p);c.rotate(45,12,12);}break;
                case PLUS:
                    c.drawLine(12,4,12,20,p);c.drawLine(4,12,20,12,p);break;
                case REFRESH:
                    c.drawArc(3,3,21,21,-44,300,false,p);
                    c.drawLine(19,2,19,6,p);c.drawLine(15,6,19,6,p);break;
                case BACK:
                    c.drawLine(20,12,4,12,p);c.drawLine(4,12,11,5,p);c.drawLine(4,12,11,19,p);break;
                case LOCK:
                    c.drawRoundRect(4,10,20,21,2,2,p);
                    c.drawArc(7,2,17,14,180,180,false,p);
                    c.drawLine(7,8,7,10,p);c.drawLine(17,8,17,10,p);c.drawLine(12,14,12,17,p);break;
            }
        }
    }
}
