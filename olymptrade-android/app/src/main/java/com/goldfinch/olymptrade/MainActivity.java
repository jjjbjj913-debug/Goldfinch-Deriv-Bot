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
import android.content.SharedPreferences;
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
    private ScrollView pageScroll;
    private WebView web;
    private String current = "Home";
    private TextView accountStatusView, balanceView, balanceHintView, chartReadoutView;
    private SharedPreferences prefs;
    private EditText stakeInput, noteInput, marketInput, directionInput, lossLimitInput;
    private static final String PREFS = "goldfinch_local";
    private final Handler balanceHandler = new Handler(Looper.getMainLooper());
    private final Runnable balancePoll = new Runnable() {
        @Override public void run() {
            readVisibleAccountBalance();
            balanceHandler.postDelayed(this, 5000);
        }
    };

    @Override public void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        buildShell();
        showPage("Home");
    }

    private int dp(int value) { return (int) (value * getResources().getDisplayMetrics().density + 0.5f); }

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
        c.setPadding(dp(14), dp(12), dp(14), dp(12));
        c.setBackground(shape(PANEL, dp(16)));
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
        root.setPadding(dp(12), dp(8), dp(12), dp(6));

        LinearLayout header = new LinearLayout(this);
        header.setGravity(Gravity.CENTER_VERTICAL);
        TextView brand = label("GOLDFINCH", 20, TEXT, true);
        header.addView(brand, new LinearLayout.LayoutParams(0, -2, 1));
        TextView tag = label("OLYMP TRADE  •  COMPANION", 10, MUTED, true);
        header.addView(tag);
        root.addView(header);
        gap(root, 8);

        pageScroll = new ScrollView(this);
        pageScroll.setFillViewport(false);
        pageScroll.setVerticalScrollBarEnabled(true);
        pageScroll.setOverScrollMode(View.OVER_SCROLL_IF_CONTENT_SCROLLS);
        content = column();
        content.setPadding(0, 0, 0, dp(10));
        pageScroll.addView(content, new ScrollView.LayoutParams(-1, -2));
        root.addView(pageScroll, new LinearLayout.LayoutParams(-1, 0, 1));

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
        if (pageScroll != null) pageScroll.scrollTo(0, 0);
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
        content.addView(label(title, 22, TEXT, true));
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

        LinearLayout journalCard = card();
        journalCard.addView(label("MANUAL TRADE RECORD", 10, MUTED, true));
        gap(journalCard, 8);
        stakeInput = new EditText(this);
        stakeInput.setSingleLine(true);
        stakeInput.setHint("Stake amount (e.g. 1.00)");
        stakeInput.setTextColor(TEXT);
        stakeInput.setHintTextColor(MUTED);
        stakeInput.setTextSize(14);
        stakeInput.setText(prefs.getString("last_stake", "1.00"));
        journalCard.addView(stakeInput);
        noteInput = new EditText(this);
        noteInput.setSingleLine(false);
        noteInput.setHint("Asset / notes (e.g. EUR/USD, reason)");
        noteInput.setTextColor(TEXT);
        noteInput.setHintTextColor(MUTED);
        noteInput.setTextSize(14);
        journalCard.addView(noteInput);
        gap(journalCard, 6);
        journalCard.addView(action("Record manually confirmed trade", GREEN, () -> recordManualTrade()));
        gap(journalCard, 5);
        journalCard.addView(label("This records your own confirmed activity only. It does not submit an order.", 11, MUTED, false));
        gap(content, 10);
        content.addView(journalCard);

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
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, dp(520));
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
        heading("Signals & scanner", "Olymp Trade dashboard chart inspection");

        LinearLayout reader = card();
        reader.addView(label("DASHBOARD CHART READER", 10, MUTED, true));
        gap(reader, 8);
        reader.addView(label("Reads only chart labels and accessibility text exposed by the visible Olymp Trade page. It does not inspect cookies, hidden app state, private network messages, or account credentials.", 12, MUTED, false));
        gap(reader, 10);
        reader.addView(action("Inspect visible chart data", GREEN, () -> inspectVisibleChart()));
        gap(reader, 8);
        chartReadoutView = label("No chart inspection yet. Open a market in the Trade tab, then return here and inspect it.", 12, TEXT, false);
        chartReadoutView.setTextIsSelectable(true);
        reader.addView(chartReadoutView);
        gap(content, 12);
        content.addView(reader);

        LinearLayout status = card();
        status.addView(label("SCANNER STATUS", 10, MUTED, true));
        gap(status, 8);
        status.addView(label("Waiting for verifiable candle values", 17, AMBER, true));
        gap(status, 6);
        status.addView(label("A graphical canvas may expose no OHLC values to Android. Until exact candle values and market symbols are available, Goldfinch will not invent BUY / SELL signals or claim to scan every market.", 12, MUTED, false));
        gap(status, 8);
        status.addView(action("Open Olymp Trade dashboard", GREEN, () -> showPage("Trade")));
        gap(content, 12);
        content.addView(status);

        LinearLayout record = card();
        record.addView(label("SAVE A SIGNAL IDEA", 10, MUTED, true));
        gap(record, 8);
        marketInput = new EditText(this);
        marketInput.setSingleLine(true);
        marketInput.setHint("Asset / market");
        marketInput.setTextColor(TEXT);
        marketInput.setHintTextColor(MUTED);
        record.addView(marketInput);
        directionInput = new EditText(this);
        directionInput.setSingleLine(true);
        directionInput.setHint("Direction and expiry (e.g. UP · 1 minute)");
        directionInput.setTextColor(TEXT);
        directionInput.setHintTextColor(MUTED);
        record.addView(directionInput);
        gap(record, 6);
        record.addView(action("Save signal idea", GREEN, () -> {
            String market = marketInput.getText().toString().trim();
            String idea = directionInput.getText().toString().trim();
            if (market.isEmpty() || idea.isEmpty()) {
                Toast.makeText(this, "Enter the market and your signal idea", Toast.LENGTH_SHORT).show();
                return;
            }
            saveEvent("SIGNAL IDEA", market + " · " + idea);
            marketInput.setText("");
            directionInput.setText("");
            Toast.makeText(this, "Signal idea saved", Toast.LENGTH_SHORT).show();
        }));
        gap(record, 6);
        record.addView(label("Saved ideas are notes, not generated predictions or broker orders.", 11, MUTED, false));
        gap(content, 12);
        content.addView(record);
    }

    // Inspects rendered, visible chart labels only. No private APIs or hidden page state.
    private void inspectVisibleChart() {
        if (web == null) {
            if (chartReadoutView != null) chartReadoutView.setText("Open the Trade tab and load Olymp Trade first.");
            return;
        }
        String script = "(function(){"
            + "var nodes=[].slice.call(document.querySelectorAll('[aria-label],[title],[role=img],canvas,svg'));"
            + "var out=[];"
            + "nodes.forEach(function(e){"
            + "var r=e.getBoundingClientRect();"
            + "if(r.width<2||r.height<2||r.bottom<0||r.right<0||r.top>innerHeight||r.left>innerWidth)return;"
            + "var s=((e.getAttribute('aria-label')||'')+' '+(e.getAttribute('title')||'')+' '+(e.getAttribute('role')||'')).trim();"
            + "if(e.tagName==='CANVAS')s+=' [canvas chart; pixels only]';"
            + "if(e.tagName==='SVG'&&!s)s='[visible SVG chart element]';"
            + "if(s&&out.indexOf(s)<0)out.push(s);"
            + "});"
            + "return JSON.stringify(out.slice(0,80));"
            + "})()";
        web.evaluateJavascript(script, raw -> {
            try {
                String json = new JSONArray("[" + raw + "]").getString(0);
                JSONArray items = new JSONArray(json);
                StringBuilder result = new StringBuilder();
                result.append("Visible chart-related labels found: ").append(items.length()).append("\n\n");
                for (int i = 0; i < items.length(); i++) {
                    result.append("• ").append(items.getString(i)).append("\n");
                }
                if (items.length() == 0) {
                    result.append("No accessible chart labels found. The chart may be rendered only as pixels.");
                } else {
                    result.append("\nThis is a diagnostic only. Labels are not candle OHLC data unless they explicitly contain numeric open, high, low and close values.");
                }
                if (chartReadoutView != null) chartReadoutView.setText(result.toString());
            } catch (Exception e) {
                if (chartReadoutView != null) chartReadoutView.setText("Could not read visible chart labels from this page.");
            }
        });
    }

    private void activity() {
        heading("Activity", "Locally saved signal ideas and trade records");
        LinearLayout c = card();
        c.addView(label("SESSION JOURNAL", 10, MUTED, true));
        gap(c, 8);
        TextView entries = label(journalText(), 12, TEXT, false);
        entries.setTextIsSelectable(true);
        c.addView(entries);
        gap(c, 10);
        c.addView(action("Mark latest record WIN", GREEN, () -> markLatest("WIN")));
        gap(c, 6);
        c.addView(action("Mark latest record LOSS", AMBER, () -> markLatest("LOSS")));
        gap(c, 6);
        c.addView(action("Clear local journal", Color.rgb(230, 105, 105), () -> {
            prefs.edit().remove("journal").apply();
            showPage("Activity");
        }));
        gap(c, 6);
        c.addView(label("WIN / LOSS labels are your manual outcome notes. They are not verified by Olymp Trade.", 11, MUTED, false));
        content.addView(c);
    }

    private void saveEvent(String type, String details) {
        try {
            JSONArray arr = new JSONArray(prefs.getString("journal", "[]"));
            org.json.JSONObject item = new org.json.JSONObject();
            item.put("time", java.text.DateFormat.getDateTimeInstance().format(new java.util.Date()));
            item.put("type", type);
            item.put("details", details);
            item.put("result", "PENDING");
            arr.put(item);
            while (arr.length() > 100) arr.remove(0);
            prefs.edit().putString("journal", arr.toString()).apply();
        } catch (Exception ignored) { }
    }

    private String journalText() {
        try {
            JSONArray arr = new JSONArray(prefs.getString("journal", "[]"));
            if (arr.length() == 0) return "No records yet. Save a signal idea or record a manually confirmed trade.";
            StringBuilder b = new StringBuilder();
            for (int i = arr.length() - 1; i >= 0; i--) {
                org.json.JSONObject item = arr.getJSONObject(i);
                b.append(item.optString("time")).append("\\n")
                 .append(item.optString("type")).append(" · ").append(item.optString("result"))
                 .append("\\n").append(item.optString("details")).append("\\n\\n");
            }
            return b.toString().trim();
        } catch (Exception e) { return "Journal could not be read."; }
    }

    private void recordManualTrade() {
        if (stakeInput == null || noteInput == null) return;
        String stake = stakeInput.getText().toString().trim();
        String note = noteInput.getText().toString().trim();
        try {
            double amount = Double.parseDouble(stake);
            if (amount <= 0 || amount > 1000000) throw new NumberFormatException();
        } catch (Exception e) {
            Toast.makeText(this, "Enter a valid positive stake", Toast.LENGTH_SHORT).show();
            return;
        }
        if (note.isEmpty()) {
            Toast.makeText(this, "Enter the asset and trade details", Toast.LENGTH_SHORT).show();
            return;
        }
        prefs.edit().putString("last_stake", stake).apply();
        saveEvent("MANUAL TRADE", "Stake " + stake + " · " + note);
        noteInput.setText("");
        Toast.makeText(this, "Manual record saved — no order was sent", Toast.LENGTH_LONG).show();
    }

    private void markLatest(String result) {
        try {
            JSONArray arr = new JSONArray(prefs.getString("journal", "[]"));
            if (arr.length() == 0) {
                Toast.makeText(this, "No journal entries yet", Toast.LENGTH_SHORT).show();
                return;
            }
            arr.getJSONObject(arr.length() - 1).put("result", result);
            prefs.edit().putString("journal", arr.toString()).apply();
            showPage("Activity");
        } catch (Exception e) {
            Toast.makeText(this, "Could not update journal", Toast.LENGTH_SHORT).show();
        }
    }


    private void settings() {
        heading("Settings", "Local preferences and risk reminders");
        LinearLayout risk = card();
        risk.addView(label("DAILY LOSS LIMIT REMINDER", 10, MUTED, true));
        gap(risk, 8);
        lossLimitInput = new EditText(this);
        lossLimitInput.setSingleLine(true);
        lossLimitInput.setHint("Daily loss limit (e.g. 10.00)");
        lossLimitInput.setTextColor(TEXT);
        lossLimitInput.setHintTextColor(MUTED);
        lossLimitInput.setTextSize(14);
        lossLimitInput.setInputType(8194);
        lossLimitInput.setText(prefs.getString("daily_loss_limit", ""));
        risk.addView(lossLimitInput);
        gap(risk, 8);
        risk.addView(action("Save daily loss reminder", GREEN, () -> {
            String value = lossLimitInput.getText().toString().trim();
            if (!value.isEmpty()) {
                try {
                    double amount = Double.parseDouble(value);
                    if (amount <= 0 || amount > 1000000) throw new NumberFormatException();
                } catch (Exception e) {
                    Toast.makeText(this, "Enter a valid positive limit", Toast.LENGTH_SHORT).show();
                    return;
                }
            }
            prefs.edit().putString("daily_loss_limit", value).apply();
            Toast.makeText(this, value.isEmpty() ? "Reminder cleared" : "Reminder saved on this phone", Toast.LENGTH_SHORT).show();
        }));
        gap(risk, 8);
        risk.addView(label("Reminder only: this app does not monitor broker losses or stop trading automatically.", 11, MUTED, false));
        gap(content, 12);
        content.addView(risk);

        LinearLayout info = card();
        info.addView(label("APP INFORMATION", 10, MUTED, true));
        gap(info, 8);
        info.addView(label("Goldfinch Olymp Trade Companion\nBalance reading uses visible page text. Signal ideas and trade records are stored locally on this device. Broker order execution is not connected.", 12, TEXT, false));
        gap(content, 12);
        content.addView(info);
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
