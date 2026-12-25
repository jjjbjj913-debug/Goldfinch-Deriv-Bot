package com.goldfinch.mt5;

import android.app.Activity;
import android.os.Bundle;
import android.graphics.Color;
import android.webkit.CookieManager;
import android.webkit.WebChromeClient;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.webkit.JavascriptInterface;
import android.widget.FrameLayout;
import android.widget.ScrollView;
import android.net.Uri;
import org.json.JSONObject;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

public class MainActivity extends Activity {
    private static final String PREFS = "mt5_secure_store";
    private static final String KEY_ALIAS = "goldfinch_mt5_key";
    private EditText loginInput, passwordInput, serverInput;
    private TextView status;
    private WebView webView;
    private TextView inspectorReport;
    private boolean terminalVisible = false;
    private class InspectorBridge {
        @JavascriptInterface public void report(String json) {
            runOnUiThread(() -> { if (inspectorReport != null) inspectorReport.setText("TERMINAL INSPECTOR\n" + json); });
        }
    }
    private String inspectorScript() {
        return "(function(){try{" +
          "var vis=e=>{var r=e.getBoundingClientRect(),s=getComputedStyle(e);return r.width>0&&r.height>0&&s.display!=='none'&&s.visibility!=='hidden';};" +
          "var txt=e=>(e.innerText||e.value||e.getAttribute('aria-label')||e.getAttribute('title')||'').trim().replace(/\\s+/g,' ').slice(0,90);" +
          "var buttons=Array.from(document.querySelectorAll('button,[role=button],input[type=submit],input[type=button]')).filter(vis).map(txt).filter(Boolean).slice(0,60);" +
          "var inputs=Array.from(document.querySelectorAll('input,select,textarea,[role=combobox]')).filter(vis).map(e=>({tag:e.tagName,type:e.type||'',label:e.getAttribute('aria-label')||e.placeholder||e.name||'',value:e.type==='password'?'[hidden]':(e.value||'').slice(0,40)})).slice(0,60);" +
          "var result={url:location.href,title:document.title,scannedAt:new Date().toISOString(),canvasCount:document.querySelectorAll('canvas').length,buttons:buttons,inputs:inputs,visibleText:(document.body&&document.body.innerText||'').slice(0,3500)};" +
          "if(window.GoldfinchInspector)GoldfinchInspector.report(JSON.stringify(result,null,2));return 'inspection-complete';" +
          "}catch(e){if(window.GoldfinchInspector)GoldfinchInspector.report('Inspector error: '+e.message);return 'inspection-error';}})();";
    }
    // Observe the terminal's own transport without sending trading commands.
    // This is a discovery adapter: MT5's private WebSocket protocol must be mapped
    // from observed demo traffic before any order execution can be enabled.
    private String protocolMonitorScript() {
        return "(function(){try{" +
          "if(window.__goldfinchProtocolMonitor)return 'monitor-already-running';" +
          "window.__goldfinchProtocolMonitor=true;" +
          "var events=[];var seq=0;" +
          "var cleanUrl=function(u){try{var x=new URL(u,location.href);return x.origin+x.pathname;}catch(e){return 'unknown';}};" +
          "var summary=function(v){var o={kind:typeof v,length:0};if(typeof v==='string'){o.length=v.length;try{var j=JSON.parse(v);if(j&&typeof j==='object'){o.json=true;o.keys=Object.keys(j).slice(0,24);o.event=j.event||j.type||j.action||j.method||null;if(Array.isArray(j)&&j.length){o.arrayEvent=typeof j[0]==='string'?j[0]:null;}}}catch(e){}}else if(v&&v.byteLength!==undefined){o.length=v.byteLength;}return o;};" +
          "var push=function(e){events.push(e);if(events.length>80)events.shift();try{if(window.GoldfinchInspector)GoldfinchInspector.report(JSON.stringify({type:'transport',url:location.href,transport:events.slice(-24)},null,2));}catch(x){}};" +
          "var NativeWS=window.WebSocket;" +
          "if(NativeWS){window.WebSocket=new Proxy(NativeWS,{construct:function(T,args){var w=Reflect.construct(T,args);var u=cleanUrl(args[0]);push({n:++seq,transport:'websocket',state:'created',url:u,protocols:args[1]?(Array.isArray(args[1])?'array':'provided'):'none'});w.addEventListener('open',function(){push({n:++seq,transport:'websocket',state:'open',url:u});});w.addEventListener('message',function(e){var z=summary(e.data);push({n:++seq,transport:'websocket',state:'message',url:u,meta:z});});w.addEventListener('close',function(e){push({n:++seq,transport:'websocket',state:'closed',url:u,code:e.code});});w.addEventListener('error',function(){push({n:++seq,transport:'websocket',state:'error',url:u});});var send=w.send;w.send=function(data){push({n:++seq,transport:'websocket',state:'send',url:u,meta:summary(data)});return send.call(this,data);};return w;}});}" +
          "var snapshot=function(){var vis=function(e){var r=e.getBoundingClientRect(),c=getComputedStyle(e);return r.width>0&&r.height>0&&c.display!=='none'&&c.visibility!=='hidden';};var b=Array.from(document.querySelectorAll('button,[role=button],input[type=button],input[type=submit]')).filter(vis).map(function(e){return (e.innerText||e.value||e.getAttribute('aria-label')||e.title||'').trim().replace(/\\s+/g,' ').slice(0,70);}).filter(Boolean).slice(0,45);var frames=Array.from(document.querySelectorAll('iframe')).map(function(e){return {src:cleanUrl(e.src),title:e.title||''};}).slice(0,12);var resources=performance.getEntriesByType('resource').map(function(e){return e.name;}).filter(function(u){return /socket|stream|trade|terminal|api/i.test(u);}).map(cleanUrl).filter(function(v,i,a){return a.indexOf(v)===i;}).slice(0,30);return {type:'mt5-discovery',url:location.href,title:document.title,at:new Date().toISOString(),websocketHooked:!!NativeWS,buttons:b,canvasCount:document.querySelectorAll('canvas').length,iframes:frames,networkResources:resources,transportEvents:events.slice(-20)};};" +
          "var report=function(){try{if(window.GoldfinchInspector)GoldfinchInspector.report(JSON.stringify(snapshot(),null,2));}catch(e){}};report();window.__goldfinchProtocolTimer=setInterval(report,12000);return 'protocol-monitor-started';" +
          "}catch(e){if(window.GoldfinchInspector)GoldfinchInspector.report('Protocol monitor error: '+e.message);return 'protocol-monitor-error';}})();";
    }
    private int dp(float v) { return (int)(v * getResources().getDisplayMetrics().density); }

    @Override public void onCreate(Bundle state) { super.onCreate(state); showSetup(); }

    private TextView text(String value, int size, int color) {
        TextView t = new TextView(this); t.setText(value); t.setTextSize(size); t.setTextColor(color); return t;
    }
    private void showSetup() {
        terminalVisible = false;
        LinearLayout root = new LinearLayout(this); root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(dp(22),dp(28),dp(22),dp(20)); root.setBackgroundColor(Color.rgb(10,16,29));
        TextView brand = text("GOLDFINCH",13,Color.rgb(80,210,170)); brand.setLetterSpacing(.18f); root.addView(brand);
        TextView heading = text("MT5 Trading",29,Color.WHITE); heading.setTypeface(null,1);
        LinearLayout.LayoutParams hp = new LinearLayout.LayoutParams(-1,-2); hp.topMargin=dp(12); root.addView(heading,hp);
        TextView sub = text("Connect your Deriv MetaTrader 5 account",14,Color.LTGRAY);
        LinearLayout.LayoutParams sp = new LinearLayout.LayoutParams(-1,-2); sp.topMargin=dp(5); root.addView(sub,sp);
        loginInput=field(root,"MT5 login number",false);
        passwordInput=field(root,"MT5 password",true);
        serverInput=field(root,"MT5 server (e.g. Deriv-Demo)",false); serverInput.setText("Deriv-Demo");
        Button connect=button("SAVE DETAILS & OPEN MT5"); LinearLayout.LayoutParams cp=new LinearLayout.LayoutParams(-1,dp(54)); cp.topMargin=dp(18); root.addView(connect,cp);
        connect.setOnClickListener(v->saveAndOpen());
        status=text("Credentials are encrypted and stored on this device only.",12,Color.rgb(170,185,205));
        LinearLayout.LayoutParams st=new LinearLayout.LayoutParams(-1,-2); st.topMargin=dp(14); root.addView(status,st);
        Button reopen=button("OPEN TRADING TERMINAL"); LinearLayout.LayoutParams rp=new LinearLayout.LayoutParams(-1,dp(48)); rp.topMargin=dp(18); root.addView(reopen,rp);
        reopen.setOnClickListener(v->openHub());
        TextView note=text("Opens the direct Deriv demo MT5 terminal. For Deriv-Demo, the app attempts to fill and submit the MT5 login form automatically. Trading automation is not yet implemented or verified.",12,Color.rgb(185,190,205));
        LinearLayout.LayoutParams np=new LinearLayout.LayoutParams(-1,-2); np.topMargin=dp(18); root.addView(note,np);
        setContentView(root); loadSavedFields();
    }
    private EditText field(LinearLayout root,String hint,boolean secret) {
        EditText e=new EditText(this); e.setSingleLine(true); e.setHint(hint); e.setTextColor(Color.WHITE);
        e.setHintTextColor(Color.rgb(135,150,170)); e.setPadding(dp(14),0,dp(14),0);
        if(secret)e.setInputType(129);
        e.setBackgroundTintList(android.content.res.ColorStateList.valueOf(Color.rgb(80,100,125)));
        LinearLayout.LayoutParams p=new LinearLayout.LayoutParams(-1,dp(54)); p.topMargin=dp(14); root.addView(e,p); return e;
    }
    private Button button(String label) {
        Button b=new Button(this); b.setText(label); b.setTextColor(Color.WHITE); b.setAllCaps(false);
        b.setBackgroundTintList(android.content.res.ColorStateList.valueOf(Color.rgb(0,145,115))); return b;
    }
    private void saveAndOpen() {
        String login=loginInput.getText().toString().trim(), password=passwordInput.getText().toString(), server=serverInput.getText().toString().trim();
        if(login.isEmpty()||password.isEmpty()||server.isEmpty()){Toast.makeText(this,"Enter login, password and server",Toast.LENGTH_LONG).show();return;}
        try {
            getSharedPreferences(PREFS,MODE_PRIVATE).edit().putString("login",encrypt(login)).putString("password",encrypt(password)).putString("server",encrypt(server)).apply();
            status.setText("Account details saved securely on this phone."); passwordInput.setText(""); openHub();
        } catch(Exception ex){Toast.makeText(this,"Secure storage error",Toast.LENGTH_LONG).show();}
    }
    private void loadSavedFields() {
        try {
            SharedPreferences p=getSharedPreferences(PREFS,MODE_PRIVATE);
            if(p.contains("login"))loginInput.setText(decrypt(p.getString("login","")));
            if(p.contains("server"))serverInput.setText(decrypt(p.getString("server","")));
            if(p.contains("login"))status.setText("Saved MT5 account details found on this device.");
        } catch(Exception e){status.setText("Saved credentials could not be read. Please enter them again.");}
    }
    private SecretKey getKey() throws Exception {
        KeyStore ks=KeyStore.getInstance("AndroidKeyStore");ks.load(null);
        if(ks.containsAlias(KEY_ALIAS))return ((KeyStore.SecretKeyEntry)ks.getEntry(KEY_ALIAS,null)).getSecretKey();
        KeyGenerator kg=KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES,"AndroidKeyStore");
        kg.init(new KeyGenParameterSpec.Builder(KEY_ALIAS,KeyProperties.PURPOSE_ENCRYPT|KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setRandomizedEncryptionRequired(true).build());
        return kg.generateKey();
    }
    private String encrypt(String plain)throws Exception {
        Cipher c=Cipher.getInstance("AES/GCM/NoPadding");c.init(Cipher.ENCRYPT_MODE,getKey());
        byte[] enc=c.doFinal(plain.getBytes(StandardCharsets.UTF_8)),iv=c.getIV(),out=new byte[iv.length+enc.length];
        System.arraycopy(iv,0,out,0,iv.length);System.arraycopy(enc,0,out,iv.length,enc.length);return Base64.encodeToString(out,Base64.NO_WRAP);
    }
    private String decrypt(String value)throws Exception {
        byte[] all=Base64.decode(value,Base64.NO_WRAP),iv=new byte[12],data=new byte[all.length-12];
        System.arraycopy(all,0,iv,0,12);System.arraycopy(all,12,data,0,data.length);
        Cipher c=Cipher.getInstance("AES/GCM/NoPadding");c.init(Cipher.DECRYPT_MODE,getKey(),new GCMParameterSpec(128,iv));
        return new String(c.doFinal(data),StandardCharsets.UTF_8);
    }
    private boolean isTrustedDerivOrTerminal(String url) {
        try {
            Uri u = Uri.parse(url);
            String h = u.getHost();
            if (!"https".equalsIgnoreCase(u.getScheme()) || h == null) return false;
            h = h.toLowerCase();
            return h.equals("mt5-demo-web.deriv.com");
        } catch (Exception e) { return false; }
    }
    private void tryAutoFillMt5(WebView view, String url) {
        if (!isTrustedDerivOrTerminal(url)) return;
        try {
            SharedPreferences p = getSharedPreferences(PREFS, MODE_PRIVATE);
            if (!p.contains("login") || !p.contains("password") || !p.contains("server")) return;
            String login = decrypt(p.getString("login", ""));
            String password = decrypt(p.getString("password", ""));
            String server = decrypt(p.getString("server", ""));
            // This build deliberately remains demo-only.
            if (!"Deriv-Demo".equalsIgnoreCase(server.trim())) {
                runOnUiThread(() -> Toast.makeText(this, "This build is restricted to Deriv-Demo.", Toast.LENGTH_LONG).show());
                return;
            }
            String js = "(function(){"
                + "if(window.__goldfinchLoginPollStarted)return 'poll-already-running';"
                + "window.__goldfinchLoginPollStarted=true;"
                + "var loginValue=" + JSONObject.quote(login) + ";"
                + "var passwordValue=" + JSONObject.quote(password) + ";"
                + "var serverValue=" + JSONObject.quote(server) + ";"
                + "var attempt=0;"
                + "var visible=function(e){var r=e.getBoundingClientRect();var s=getComputedStyle(e);return r.width>0&&r.height>0&&s.visibility!=='hidden'&&s.display!=='none';};"
                + "var setValue=function(e,v){var p=Object.getPrototypeOf(e);var d=Object.getOwnPropertyDescriptor(p,'value');if(d&&d.set)d.set.call(e,v);else e.value=v;e.dispatchEvent(new Event('input',{bubbles:true}));e.dispatchEvent(new Event('change',{bubbles:true}));};"
                + "var poll=function(){attempt++;try{"
                + "var body=(document.body&&document.body.innerText||'').toLowerCase();"
                + "var fields=Array.from(document.querySelectorAll('input')).filter(visible);"
                + "var pw=fields.find(e=>e.type==='password');"
                + "var user=fields.find(e=>e!==pw&&(/login|account|user|id/i.test((e.placeholder||'')+' '+(e.getAttribute('aria-label')||'')+' '+(e.name||''))||e.type==='text'||e.inputMode==='numeric'));"
                + "var serverField=Array.from(document.querySelectorAll('input,select,[role=combobox]')).filter(visible).find(e=>/server/i.test((e.placeholder||'')+' '+(e.getAttribute('aria-label')||'')+' '+(e.name||'')+' '+(e.labels?Array.from(e.labels).map(x=>x.innerText).join(' '):'')));"
                + "if(pw&&user){setValue(user,loginValue);setValue(pw,passwordValue);"
                + "var serverSet=false;"
                + "if(serverField){if(serverField.tagName==='SELECT'){var opt=Array.from(serverField.options).find(o=>(o.text+' '+o.value).toLowerCase().includes(serverValue.toLowerCase()));if(opt){serverField.value=opt.value;serverField.dispatchEvent(new Event('change',{bubbles:true}));serverSet=true;}}else if(serverField.tagName==='INPUT'){setValue(serverField,serverValue);serverSet=true;}else{serverField.click();var opt2=Array.from(document.querySelectorAll('[role=option],li,button')).find(e=>visible(e)&&(e.innerText||'').trim().toLowerCase()===serverValue.toLowerCase());if(opt2){opt2.click();serverSet=true;}}}"
                + "var candidates=Array.from(document.querySelectorAll('button,[role=button],input[type=submit],input[type=button],a,[tabindex]')).filter(visible);var connect=candidates.find(e=>{var t=((e.innerText||e.value||'')+' '+(e.getAttribute('aria-label')||'')+' '+(e.getAttribute('title')||'')).replace(/\\s+/g,' ').trim().toLowerCase();return t.includes('connect to account')||t==='connect'||t==='login'||t==='log in';});if(!connect){var textNodes=Array.from(document.querySelectorAll('body *')).filter(visible).filter(e=>e.children.length===0&&/connect to account/i.test((e.innerText||e.textContent||'').trim()));if(textNodes.length){connect=textNodes[0].closest('button,[role=button],a,[tabindex]')||textNodes[0];}}if(connect){connect.scrollIntoView({block:'center',inline:'center'});connect.click();window.__goldfinchLoginSubmitted=true;return 'login-submitted';}var form=pw.closest('form')||user.closest('form');if(form&&typeof form.requestSubmit==='function'){form.requestSubmit();window.__goldfinchLoginSubmitted=true;return 'login-submitted-form';}"
                + "}"
                + "if(attempt<30&&!window.__goldfinchLoginSubmitted){setTimeout(poll,1000);}else if(!window.__goldfinchLoginSubmitted){window.__goldfinchLoginPollStarted=false;}"
                + "}catch(e){if(attempt<30)setTimeout(poll,1000);else window.__goldfinchLoginPollStarted=false;}};"
                + "setTimeout(poll,1200);return 'login-monitor-started';})();";
            view.evaluateJavascript(js, result -> {
                if (result != null && result.contains("login-submitted")) {
                    runOnUiThread(() -> Toast.makeText(this, "MT5 login submitted. Waiting for account confirmation…", Toast.LENGTH_LONG).show());
                }
            });
        } catch (Exception e) {
            runOnUiThread(() -> Toast.makeText(this, "Could not prepare automatic MT5 login. Please connect manually.", Toast.LENGTH_LONG).show());
        }
    }
    private void openHub() {
        terminalVisible=true; webView=new WebView(this); webView.getSettings().setJavaScriptEnabled(true);
        webView.getSettings().setDomStorageEnabled(true); webView.getSettings().setDatabaseEnabled(true);
        CookieManager.getInstance().setAcceptCookie(true); CookieManager.getInstance().setAcceptThirdPartyCookies(webView,true);
        webView.setWebChromeClient(new WebChromeClient());
        webView.addJavascriptInterface(new InspectorBridge(), "GoldfinchInspector");
        webView.setWebViewClient(new WebViewClient(){
            @Override public boolean shouldOverrideUrlLoading(WebView view,String url) {
                return !isTrustedDerivOrTerminal(url);
            }
            @Override public void onPageFinished(WebView view,String url) {
                super.onPageFinished(view,url);
                tryAutoFillMt5(view,url);
                view.postDelayed(() -> { view.evaluateJavascript(inspectorScript(), null); view.evaluateJavascript(protocolMonitorScript(), null); }, 4500);
            }
        });
        FrameLayout shell = new FrameLayout(this);
        shell.addView(webView, new FrameLayout.LayoutParams(-1,-1));
        LinearLayout panel = new LinearLayout(this); panel.setOrientation(LinearLayout.VERTICAL);
        panel.setPadding(dp(12),dp(10),dp(12),dp(10)); panel.setBackgroundColor(Color.argb(238,10,16,29));
        TextView heading = text("GOLDFINCH • DEMO MODE",12,Color.rgb(80,210,170)); heading.setTypeface(null,1); panel.addView(heading);
        TextView rules = text("Trade defaults\nLot size: 0.01\nStop loss: automatic selection\nExit: net floating profit > $0.00\nExecution remains locked until terminal controls are verified.",12,Color.WHITE);
        LinearLayout.LayoutParams rulesP=new LinearLayout.LayoutParams(-1,-2); rulesP.topMargin=dp(6); panel.addView(rules,rulesP);
        Button inspect = button("START MT5 PROTOCOL INSPECTOR"); LinearLayout.LayoutParams ip=new LinearLayout.LayoutParams(-1,dp(42)); ip.topMargin=dp(8); panel.addView(inspect,ip);
        inspectorReport=text("Waiting for terminal inspection…",10,Color.rgb(185,200,215)); LinearLayout.LayoutParams rp=new LinearLayout.LayoutParams(-1,-2); rp.topMargin=dp(6); panel.addView(inspectorReport,rp);
        inspect.setOnClickListener(v -> { webView.evaluateJavascript(protocolMonitorScript(), null); webView.evaluateJavascript(inspectorScript(), null); });
        ScrollView scroller=new ScrollView(this); scroller.setFillViewport(false); scroller.addView(panel);
        shell.addView(scroller,new FrameLayout.LayoutParams(-1,dp(250),android.view.Gravity.TOP));
        setContentView(shell);
        webView.loadUrl("https://mt5-demo-web.deriv.com/terminal/chart");
    }
    @Override public void onBackPressed(){if(terminalVisible&&webView!=null&&webView.canGoBack())webView.goBack();else if(terminalVisible)showSetup();else super.onBackPressed();}
}
