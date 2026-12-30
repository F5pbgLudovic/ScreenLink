package fr.f5pbg.screenlink;

import android.app.Activity;
import android.content.Intent;
import android.content.SharedPreferences;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.InputFilter;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.util.List;

import fr.f5pbg.screenlink.pc.Discovery;
import fr.f5pbg.screenlink.pc.PcClient;

/** Choisir le PC à commander : recherche sur le réseau, adresse, code, câble USB. */
public class PcConnectActivity extends Activity {
    private static final int REQ_CONTROL = 10;
    private static final int GREY = Color.rgb(160, 175, 200);

    private SharedPreferences prefs;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private LinearLayout found;
    private TextView scanState, message;
    private EditText edHost, edPin;
    private CheckBox chkUsb;
    private Button btnScan, btnConnect;
    private boolean scanning;
    private boolean opening;                 // écran de commande demandé : pas deux fois
    private String pickedName = "", pickedHost = "";
    private int pickedPort = PcClient.PORT;

    private static String T(String f, String e) { return MainActivity.T(f, e); }

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        setTitle("ScreenLink");
        prefs = getSharedPreferences("pc", MODE_PRIVATE);
        DiagLog.init(this);
        int pad = dp(16);
        ScrollView sv = new ScrollView(this);
        sv.setBackgroundColor(Color.rgb(18, 22, 30));
        LinearLayout ll = new LinearLayout(this);
        ll.setOrientation(LinearLayout.VERTICAL);
        ll.setPadding(pad, pad, pad, pad);
        sv.addView(ll);

        TextView title = text(ll, 22, Color.WHITE);
        title.setText(T("Commander le PC", "Control the PC"));
        title.setTypeface(Typeface.DEFAULT_BOLD);
        TextView sub = text(ll, 14, GREY);
        sub.setText(T("Voir, entendre et commander votre ordinateur depuis ce téléphone (Wi-Fi ou câble USB).",
                "See, hear and control your computer from this phone (Wi-Fi or USB cable)."));
        message = text(ll, 15, Color.rgb(255, 150, 120));
        message.setVisibility(View.GONE);

        TextView head = text(ll, 16, Color.WHITE);
        head.setText(T("PC trouvés sur le réseau", "PCs found on the network"));
        head.setPadding(0, dp(14), 0, dp(4));
        found = new LinearLayout(this);
        found.setOrientation(LinearLayout.VERTICAL);
        ll.addView(found);
        scanState = text(ll, 13, GREY);
        btnScan = new Button(this);
        btnScan.setText(T("Rechercher à nouveau", "Search again"));
        btnScan.setOnClickListener(v -> scan());
        ll.addView(btnScan);

        TextView lh = text(ll, 14, GREY);
        lh.setText(T("Adresse du PC", "PC address"));
        lh.setPadding(0, dp(14), 0, 0);
        edHost = new EditText(this);
        edHost.setSingleLine(true);
        edHost.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        edHost.setHint("192.168.0.10");
        edHost.setTextColor(Color.WHITE);
        edHost.setHintTextColor(Color.rgb(100, 110, 130));
        edHost.setImeOptions(EditorInfo.IME_ACTION_NEXT);
        ll.addView(edHost);

        TextView lp = text(ll, 14, GREY);
        lp.setText(T("Code affiché sur le PC (6 chiffres)", "Code shown on the PC (6 digits)"));
        edPin = new EditText(this);
        edPin.setSingleLine(true);
        edPin.setInputType(InputType.TYPE_CLASS_NUMBER);
        edPin.setFilters(new InputFilter[]{new InputFilter.LengthFilter(6)});
        edPin.setTextSize(24);
        edPin.setTypeface(Typeface.MONOSPACE, Typeface.BOLD);
        edPin.setLetterSpacing(0.2f);
        edPin.setTextColor(Color.rgb(255, 214, 79));
        edPin.setImeOptions(EditorInfo.IME_ACTION_GO);
        edPin.setOnEditorActionListener((v, action, ev) -> {
            if (action != EditorInfo.IME_ACTION_GO && action != EditorInfo.IME_ACTION_DONE) return false;
            start();
            return true;
        });
        ll.addView(edPin);

        chkUsb = new CheckBox(this);
        chkUsb.setText(T("Par câble USB (débogage USB activé, « Aussi par câble USB » coché sur le PC)",
                "Through the USB cable (USB debugging on, “Also over USB cable” ticked on the PC)"));
        chkUsb.setTextColor(Color.WHITE);
        chkUsb.setOnCheckedChangeListener((v, on) -> edHost.setEnabled(!on));
        ll.addView(chkUsb);

        btnConnect = new Button(this);
        btnConnect.setText(T("Connecter", "Connect"));
        btnConnect.setTextSize(18);
        btnConnect.setAllCaps(false);
        btnConnect.setTextColor(Color.WHITE);
        GradientDrawable red = new GradientDrawable();
        red.setColor(Color.rgb(200, 35, 35));
        red.setCornerRadius(dp(8));
        btnConnect.setBackground(red);
        btnConnect.setOnClickListener(v -> start());
        LinearLayout.LayoutParams bp = new LinearLayout.LayoutParams(LinearLayout.LayoutParams.MATCH_PARENT, dp(52));
        bp.setMargins(0, dp(10), 0, 0);
        ll.addView(btnConnect, bp);

        TextView help = text(ll, 13, GREY);
        help.setPadding(0, pad, 0, 0);
        help.setText(T(
                "Sur le PC : lancez ScreenLinkPC → « Commander ce PC depuis le téléphone » → cochez « Autoriser le téléphone à voir et commander ce PC », puis recopiez ici le code affiché.\n\n"
              + "Si aucun PC n'apparaît en Wi-Fi, touchez « Autoriser dans le pare-feu Windows » dans la même fenêtre, et vérifiez que le téléphone est sur le même réseau.\n\n"
              + "Une fois connecté : toucher = clic, appui long = clic droit, pincer = zoom. Un doigt qui glisse fait défiler ; quand l'image est agrandie, il la déplace et ce sont deux doigts qui font défiler. Le bouton ☰ ouvre le clavier et les autres commandes. PC à plusieurs écrans : le bouton 🖥 sous ☰ passe au suivant (appui long : la liste).",
                "On the PC: run ScreenLinkPC → “Control this PC from the phone” → tick “Let the phone view and control this PC”, then type the code shown.\n\n"
              + "If no PC shows up over Wi-Fi, press “Allow in Windows Firewall” in the same window and check the phone is on the same network.\n\n"
              + "Once connected: tap = click, long press = right click, pinch = zoom. One finger drag scrolls; when the picture is enlarged it moves it, and two fingers scroll. The ☰ button opens the keyboard and other commands. PC with several screens: the 🖥 button under ☰ shows the next one (long press: the list)."));
        setContentView(sv);

        pickedHost = prefs.getString("host", "");
        pickedName = prefs.getString("name:" + pickedHost, "");
        pickedPort = prefs.getInt("port:" + pickedHost, PcClient.PORT);
        edHost.setText(pickedPort == PcClient.PORT || pickedHost.isEmpty() ? pickedHost : pickedHost + ":" + pickedPort);
        chkUsb.setChecked(prefs.getBoolean("usb", false));
        edPin.setText(prefs.getString("pin:" + (chkUsb.isChecked() ? "127.0.0.1" : pickedHost), ""));
        edHost.clearFocus();
        ll.setFocusableInTouchMode(true);
        ll.requestFocus();
    }

    @Override protected void onResume() {
        super.onResume();
        opening = false;
        scan();
    }

    private void scan() {
        if (scanning) return;
        scanning = true;
        btnScan.setEnabled(false);
        scanState.setText(T("Recherche…", "Searching…"));
        new Thread(() -> {
            final List<Discovery.Found> list = Discovery.scan(1500);
            ui.post(() -> showFound(list));
        }, "SL-scan").start();
    }

    private void showFound(List<Discovery.Found> list) {
        scanning = false;
        btnScan.setEnabled(true);
        found.removeAllViews();
        for (final Discovery.Found f : list) {
            Button b = new Button(this);
            b.setAllCaps(false);
            b.setText("🖥  " + f.name + "   " + f.host);
            b.setGravity(Gravity.CENTER_VERTICAL | Gravity.START);
            b.setOnClickListener(v -> pick(f));
            found.addView(b);
        }
        scanState.setText(list.isEmpty()
                ? T("Aucun PC trouvé : activez « Commander ce PC » dans ScreenLinkPC, ou saisissez son adresse.",
                    "No PC found: enable “Control this PC” in ScreenLinkPC, or type its address.")
                : "");
    }

    private void pick(Discovery.Found f) {
        pickedHost = f.host;
        pickedName = f.name;
        pickedPort = f.port;
        chkUsb.setChecked(false);
        edHost.setText(f.port == PcClient.PORT ? f.host : f.host + ":" + f.port);
        String pin = prefs.getString("pin:" + f.host, "");
        edPin.setText(pin);
        if (pin.length() == 6) start();
        else {
            edPin.requestFocus();
            ((InputMethodManager) getSystemService(INPUT_METHOD_SERVICE)).showSoftInput(edPin, 0);
        }
    }

    private void start() {
        String host = edHost.getText().toString().trim();
        String pin = edPin.getText().toString().trim();
        int port = PcClient.PORT;
        boolean usb = chkUsb.isChecked();
        if (usb) host = "127.0.0.1";
        else {
            int i = host.lastIndexOf(':');
            if (i > 0 && host.indexOf(':') == i) {
                try { port = Integer.parseInt(host.substring(i + 1)); } catch (NumberFormatException e) { port = PcClient.PORT; }
                host = host.substring(0, i);
            }
        }
        if (host.isEmpty()) { say(T("Saisissez l'adresse du PC ou touchez un PC trouvé.", "Type the PC address or tap a PC found.")); return; }
        if (pin.length() != 6) { say(T("Saisissez le code à 6 chiffres affiché sur le PC.", "Type the 6-digit code shown on the PC.")); edPin.requestFocus(); return; }
        String name = usb ? T("PC (USB)", "PC (USB)") : host.equals(pickedHost) && !pickedName.isEmpty() ? pickedName : prefs.getString("name:" + host, host);
        SharedPreferences.Editor e = prefs.edit().putBoolean("usb", usb).putString("pin:" + host, pin);
        if (!usb) e.putString("host", host).putString("name:" + host, name).putInt("port:" + host, port);
        e.apply();
        say(null);
        ((InputMethodManager) getSystemService(INPUT_METHOD_SERVICE)).hideSoftInputFromWindow(edPin.getWindowToken(), 0);
        if (opening) return;
        opening = true;
        startActivityForResult(new Intent(this, PcControlActivity.class)
                .putExtra(PcControlActivity.EXTRA_HOST, host)
                .putExtra(PcControlActivity.EXTRA_PORT, port)
                .putExtra(PcControlActivity.EXTRA_PIN, pin)
                .putExtra(PcControlActivity.EXTRA_NAME, name), REQ_CONTROL);
    }

    @Override protected void onActivityResult(int req, int result, Intent data) {
        if (req != REQ_CONTROL || result < PcControlActivity.RESULT_REFUSED) return;
        int code = result - PcControlActivity.RESULT_REFUSED;
        if (code == PcClient.REFUSED_PIN) {
            say(T("Code refusé : recopiez le code affiché actuellement sur le PC.", "Code refused: type the code currently shown on the PC."));
            edPin.setText("");
            edPin.requestFocus();
        } else if (code == PcClient.NOT_SCREENLINK) {
            say(T("À cette adresse, ce n'est pas un PC ScreenLink (version 2.0 ou plus).", "This address is not a ScreenLink PC (version 2.0 or later)."));
        }
    }

    private void say(String s) {
        message.setText(s == null ? "" : s);
        message.setVisibility(s == null ? View.GONE : View.VISIBLE);
    }

    private TextView text(LinearLayout ll, int sp, int color) {
        TextView t = new TextView(this);
        t.setTextSize(sp);
        t.setTextColor(color);
        t.setPadding(0, dp(3), 0, dp(3));
        ll.addView(t);
        return t;
    }

    private int dp(float v) { return Math.round(v * getResources().getDisplayMetrics().density); }
}
