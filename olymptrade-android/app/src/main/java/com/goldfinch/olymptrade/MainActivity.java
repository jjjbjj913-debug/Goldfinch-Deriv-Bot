package com.goldfinch.olymptrade;

import android.app.Activity;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import org.json.JSONArray;
import java.util.regex.Matcher;
import java.util.regex.Pattern;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.view.Gravity;
import android.view.View;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.webkit.WebSettings;
import android.widget.Button;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;
import android.content.Intent;
import android.net.Uri;

public class MainActivity extends Activity {
    private static final int BG = Color.rgb(9, 14, 25);
    private static final int PANEL = Color.rgb(19, 28, 44);
    private static final int PANEL2 = Color.rgb(25, 37, 56);
    private static final int TEXT = Color.rgb(239, 244, 252);
    private static final int MUTED = Color.rgb(145, 160, 181);
    private static final int GREEN = Color.rgb(49, 211, 143);
    private static final int AMBER = Color.rgb(255, 190, 82);
    private LinearLayout root, content, nav;
    private WebView web;
    private String current = "Home";
    private TextView accountStatusView, balanceView, balanceHintView;
    private final Handler balanceHandler = new Handler(Looper.getMainLooper());
    private final Runnable balancePoll = new Runnable() {
        @Override public void run() {
            readVisibleAccountBalance();
            balanceHandler.postDelayed(this, 5000);
        }
    };

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        buildShell();
        showPage("Home");
    }

    private GradientDrawable shape(int color, int radius) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(radius);
        return d;
    }

    private TextView label(String value, int size, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(value);
        t.setTextSize(size);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        return t;
    }

    private LinearLayout column() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        return l;
    }

    private LinearLayout card() {
        LinearLayout c = column();
        c.setPadding(16, 15, 16, 15);
        c.setBackground(shape(PANEL, 22));
        return c;
    }

    private void gap(LinearLayout parent, int h) {
        View v = new View(this);
        parent.addView(v, new LinearLayout.LayoutParams(1, h));
    }

    private Button action(String text, int color, Runnable run) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setTextSize(14);
        b.setTextColor(Color.rgb(8, 16, 27));
        b.setTypeface(Typeface.DEFAULT, Typeface.BOLD);
        b.setBackground(shape(color, 16));
        b.setOnClickListener(v -> run.run());
        return b;
    }

    private void buildShell() {
        root = column();
        root.setBackgroundColor(BG);
        root.setPadding(16, 12, 16, 8);

        LinearLayout header = new LinearLayout(this);
        header.setGravity(Gravity.CENTER_VERTICAL);
        TextView brand = label("GOLDFINCH", 20, TEXT, true);
        header.addView(brand, new LinearLayout.LayoutParams(0, -2, 1));
        TextView tag = label("OLYMP TRADE  •  COMPANION", 10, MUTED, true);
        header.addView(tag);
        root.addView(header);
        gap(root, 12);

        content = column();
        root.addView(content, new LinearLayout.LayoutParams(-1, 0, 1));

        nav = new LinearLayout(this);
        nav.setGravity(Gravity.CENTER);
        nav.setBackground(shape(PANEL, 18));
        nav.setPadding(3, 4, 3, 4);
        String[] tabs = {"Home", "Trade", "Signals", "Activity", "Settings"};
        for (String tab : tabs) {
            TextView item = label(tab, 11, MUTED, true);
            item.setGravity(Gravity.CENTER);
            item.setPadding(3, 13, 3, 13);
            item.setOnClickListener(v -> showPage(tab));
            nav.addView(item, new LinearLayout.LayoutParams(0, -2, 1));
        }
        root.addView(nav);
        setContentView(root);
    }

    private void showPage(String page) {
        current = page;
        content.removeAllViews();
        switch (page) {
            case "Home": home(); break;
            case "Trade": trade(); break;
            case "Signals": signals(); break;
            case "Activity": activity(); break;
            case "Settings": settings(); break;
        }
        for (int i = 0; i < nav.getChildCount(); i++) {
            TextView t = (TextView) nav.getChildAt(i);
            boolean selected = t.getText().toString().equals(page);
            t.setTextColor(selected ? GREEN : MUTED);
            t.setBackground(selected ? shape(PANEL2, 14) : shape(Color.TRANSPARENT, 14));
        }
    }

    private void heading(String title, String subtitle) {
        content.addView(label(title, 25, TEXT, true));
        gap(content, 4);
        content.addView(label(subtitle, 12, MUTED, false));
        gap(content, 16);
    }

    private void home() {
        heading("Overview", "Your trading companion at a glance");
        LinearLayout status = card();
        status.addView(label("CONNECTION", 10, MUTED, true));
        gap(status, 7);
        accountStatusView = label("Waiting for Olymp Trade account", 18, TEXT, true);
        status.addView(accountStatusView);
        gap(status, 5);
        status.addView(label("Sign in through the Trade tab. Account checks happen locally on this phone.", 12, MUTED, false));
        gap(content, 12);
        content.addView(status);

        LinearLayout balanceCard = card();
        balanceCard.addView(label("DEMO ACCOUNT BALANCE", 10, MUTED, true));
        gap(balanceCard, 8);
        balanceView = label("—", 27, TEXT, true);
        balanceCard.addView(balanceView);
        gap(balanceCard, 5);
        balanceHintView = label("Balance unavailable until a Demo account is detected.", 11, MUTED, false);
        balanceCard.addView(balanceHintView);
        gap(content, 12);
        content.addView(balanceCard);

        LinearLayout mode = card();
        mode.addView(label("AUTOMATION", 10, MUTED, true));
        gap(mode, 8);
        mode.addView(label("Automatic trading is locked", 18, AMBER, true));
        gap(mode, 6);
        mode.addView(label("The app does not yet have a verified, supported way to submit Fixed Time orders. No trades will be placed by this build.", 12, MUTED, false));
        gap(mode, 12);
        mode.addView(action("Open trading workspace", GREEN, () -> showPage("Trade")));
        gap(content, 12);
        content.addView(mode);

        LinearLayout shortcuts = card();
        shortcuts.addView(label("QUICK ACCESS", 10, MUTED, true));
        gap(shortcuts, 10);
        shortcuts.addView(action("View signals", Color.rgb(91, 177, 255), () -> showPage("Signals")));
        gap(shortcuts, 8);
        shortcuts.addView(action("Open Telegram", Color.rgb(110, 185, 255), () -> openUrl("https://t.me/Goldflinch_bot")));
        gap(content, 12);
        content.addView(shortcuts);
    }

    private void trade() {
        heading("Trade workspace", "Sign in here; your session stays on this phone");
        LinearLayout controls = card();
        controls.addView(label("OLYMP TRADE", 11, MUTED, true));
        gap(controls, 8);
        controls.addView(action("Open / reload Olymp Trade", GREEN, () -> {
            if (web != null) web.loadUrl("https://olymptrade.com/");
        }));
        gap(controls, 8);
        controls.addView(label("Order mode: Fixed Time (UP / DOWN)", 13, TEXT, true));
        gap(controls, 6);
        controls.addView(label("Execution: Not connected • Live orders disabled", 12, AMBER, false));
        gap(content, 12);
        content.addView(controls);

        if (web == null) {
            web = new WebView(this);
            WebSettings s = web.getSettings();
            s.setJavaScriptEnabled(true);
            s.setDomStorageEnabled(true);
            s.setDatabaseEnabled(true);
            s.setLoadsImagesAutomatically(true);
            s.setSupportMultipleWindows(false);
            web.setWebViewClient(new WebViewClient() {
                @Override public void onPageFinished(WebView view, String url) {
                    super.onPageFinished(view, url);
                    readVisibleAccountBalance();
                }
            });
            web.loadUrl("https://olymptrade.com/");
        }
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, 0, 1);
        content.addView(web, lp);
        balanceHandler.removeCallbacks(balancePoll);
        balanceHandler.postDelayed(balancePoll, 1500);
    }

    // Reads rendered page text only. No cookies, tokens or page storage are accessed.
    private void readVisibleAccountBalance() {
        if (web == null) return;
        web.evaluateJavascript("(function(){return document.body ? document.body.innerText : '';})()", raw -> {
            try {
                String pageText = new JSONArray("[" + raw + "]").getString(0);
                String lower = pageText.toLowerCase();
                int demoAt = lower.indexOf("demo account");
                if (demoAt < 0) demoAt = lower.indexOf("demo");
                if (demoAt < 0) {
                    if (accountStatusView != null) accountStatusView.setText("Demo account not detected");
                    if (balanceView != null) balanceView.setText("—");
                    if (balanceHintView != null) balanceHintView.setText("Select Demo in Olymp Trade to show its balance.");
                    return;
                }

                if (accountStatusView != null) accountStatusView.setText("Demo account detected");

                // Olymp Trade can show the amount beside the account selector without
                // displaying the literal word "Balance". Search the Demo account block.
                int start = Math.max(0, demoAt - 240);
                int end = Math.min(pageText.length(), demoAt + 100);
                String accountBlock = pageText.substring(start, end);
                Pattern money = Pattern.compile("(?i)(?:Đ|D|USD|KES|EUR|GBP|KSh|[$€£])?\\s*(\\d[\\d,]*\\.\\d{2})");
                Matcher m = money.matcher(accountBlock);
                String found = null;
                int bestDistance = Integer.MAX_VALUE;
                while (m.find()) {
                    int amountAt = start + m.start();
                    int distance = Math.abs(amountAt - demoAt);
                    if (distance < bestDistance) {
                        bestDistance = distance;
                        found = m.group().trim();
                    }
                }

                if (found != null) {
                    if (balanceView != null) balanceView.setText(found);
                    if (balanceHintView != null) balanceHintView.setText("Read from the visible Demo account selector · refreshes every 5 seconds");
                } else {
                    if (balanceView != null) balanceView.setText("Unavailable");
                    if (balanceHintView != null) balanceHintView.setText("Demo account found, but no readable amount was found beside its account selector.");
                }
            } catch (Exception ignored) {
                if (balanceView != null) balanceView.setText("Unavailable");
                if (balanceHintView != null) balanceHintView.setText("Could not read account details from the visible page.");
            }
        });
    }

    private void signals() {
        heading("Signals", "Market ideas and strategy status");
        LinearLayout c = card();
        c.addView(label("SIGNAL ENGINE", 10, MUTED, true));
        gap(c, 8);
        c.addView(label("Waiting for a verified market-data feed", 17, TEXT, true));
        gap(c, 6);
        c.addView(label("No fabricated BUY / SELL signals are shown. Connect a permitted data source before enabling signal generation.", 12, MUTED, false));
        gap(content, 12);
        content.addView(c);
        gap(content, 12);
        LinearLayout rules = card();
        rules.addView(label("CURRENT SAFETY RULES", 10, MUTED, true));
        gap(rules, 8);
        rules.addView(label("• No automatic order submission\n• No session or cookie export\n• No live trading\n• Manual sign-in stays on device", 13, TEXT, false));
        content.addView(rules);
    }

    private void activity() {
        heading("Activity", "Recent app and trading events");
        LinearLayout c = card();
        c.addView(label("No trading activity yet", 17, TEXT, true));
        gap(c, 6);
        c.addView(label("This companion build has not submitted any Olymp Trade orders. When a verified execution integration is added, order events and results will appear here.", 12, MUTED, false));
        content.addView(c);
    }

    private void settings() {
        heading("Settings", "App preferences and integrations");
        LinearLayout c = card();
        c.addView(label("ACCOUNT SECURITY", 11, MUTED, true));
        gap(c, 8);
        c.addView(label("Olymp Trade login and browser storage stay on this Android device. Do not share passwords, cookies or session identifiers.", 12, TEXT, false));
        gap(content, 12);
        content.addView(c);

        LinearLayout links = card();
        links.addView(label("CONNECTED SERVICES", 11, MUTED, true));
        gap(links, 10);
        links.addView(action("Open Goldfinch Telegram", GREEN, () -> openUrl("https://t.me/Goldflinch_bot")));
        gap(links, 8);
        links.addView(action("Open Olymp Trade website", Color.rgb(91, 177, 255), () -> openUrl("https://olymptrade.com/")));
        gap(links, 8);
        links.addView(label("ChatGPT authorization / MCP connection: planned for a later update.", 12, MUTED, false));
        content.addView(links);
    }

    private void openUrl(String url) {
        try { startActivity(new Intent(Intent.ACTION_VIEW, Uri.parse(url))); }
        catch (Exception e) { Toast.makeText(this, "Could not open link", Toast.LENGTH_SHORT).show(); }
    }

    @Override protected void onDestroy() {
        balanceHandler.removeCallbacks(balancePoll);
        if (web != null) web.destroy();
        super.onDestroy();
    }

    @Override public void onBackPressed() {
        if ("Trade".equals(current) && web != null && web.canGoBack()) web.goBack();
        else if (!"Home".equals(current)) showPage("Home");
        else super.onBackPressed();
    }
}
