package com.goldfinch.olymptrade;

import android.app.Activity;
import android.os.Bundle;
import android.graphics.Color;
import android.view.View;
import android.view.Gravity;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.webkit.WebSettings;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

public class MainActivity extends Activity {
    private WebView web;
    private TextView status;
    private boolean loaded = false;

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.rgb(12, 18, 30));

        TextView title = new TextView(this);
        title.setText("GOLDFINCH  •  OLYMP TRADE");
        title.setTextColor(Color.WHITE);
        title.setTextSize(18);
        title.setGravity(Gravity.CENTER);
        title.setPadding(12, 18, 12, 12);
        root.addView(title);

        status = new TextView(this);
        status.setText("STATUS: DISCONNECTED  |  MODE: DEMO / MANUAL");
        status.setTextColor(Color.rgb(255, 196, 87));
        status.setGravity(Gravity.CENTER);
        status.setPadding(8, 8, 8, 12);
        root.addView(status);

        LinearLayout actions = new LinearLayout(this);
        actions.setGravity(Gravity.CENTER);
        Button login = new Button(this);
        login.setText("OPEN / LOGIN");
        login.setOnClickListener(v -> web.loadUrl("https://olymptrade.com/"));
        actions.addView(login);
        Button telegram = new Button(this);
        telegram.setText("TELEGRAM");
        telegram.setOnClickListener(v -> {
            try { startActivity(new android.content.Intent(android.content.Intent.ACTION_VIEW,
                android.net.Uri.parse("https://t.me/Goldflinch_bot"))); }
            catch (Exception e) { Toast.makeText(this, "Telegram could not be opened", Toast.LENGTH_SHORT).show(); }
        });
        actions.addView(telegram);
        root.addView(actions);

        TextView notice = new TextView(this);
        notice.setText("Your Olymp Trade login stays inside this app's browser. This MVP does not read, export or transmit cookies/session IDs. Automatic order execution is disabled until a supported, tested browser-control integration is available.");
        notice.setTextColor(Color.LTGRAY);
        notice.setPadding(14, 8, 14, 10);
        root.addView(notice);

        web = new WebView(this);
        WebSettings s = web.getSettings();
        s.setJavaScriptEnabled(true);
        s.setDomStorageEnabled(true);
        s.setDatabaseEnabled(true);
        s.setLoadsImagesAutomatically(true);
        s.setSupportMultipleWindows(false);
        web.setWebViewClient(new WebViewClient() {
            @Override public void onPageFinished(WebView view, String url) {
                loaded = url != null && url.startsWith("https://");
                status.setText(loaded ? "STATUS: WEBSITE LOADED  |  AUTO-TRADING: OFF" : "STATUS: DISCONNECTED");
            }
            @Override public boolean shouldOverrideUrlLoading(WebView view, String url) {
                return false;
            }
        });
        root.addView(web, new LinearLayout.LayoutParams(-1, 0, 1f));
        setContentView(root);
        web.loadUrl("https://olymptrade.com/");
    }

    @Override public void onBackPressed() {
        if (web != null && web.canGoBack()) web.goBack();
        else super.onBackPressed();
    }
}
