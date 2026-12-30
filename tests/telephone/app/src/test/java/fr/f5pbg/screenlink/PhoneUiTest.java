package fr.f5pbg.screenlink;

import static org.junit.Assert.assertEquals;
import static org.junit.Assert.assertNotNull;
import static org.junit.Assert.assertNull;
import static org.junit.Assert.assertTrue;
import static org.robolectric.Shadows.shadowOf;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.content.pm.ActivityInfo;
import android.os.Looper;
import android.os.SystemClock;
import android.view.InputDevice;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewGroup;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.widget.Button;
import android.widget.EditText;
import android.widget.Spinner;
import android.widget.TextView;

import org.junit.After;
import org.junit.Before;
import org.junit.Test;
import org.junit.runner.RunWith;
import org.robolectric.Robolectric;
import org.robolectric.RobolectricTestRunner;
import org.robolectric.RuntimeEnvironment;
import org.robolectric.android.controller.ActivityController;
import org.robolectric.annotation.Config;
import org.robolectric.shadows.ShadowAlertDialog;
import org.robolectric.shadows.ShadowToast;

import java.io.File;
import java.lang.reflect.Field;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.List;
import java.util.Random;
import java.util.concurrent.TimeUnit;
import java.util.function.BooleanSupplier;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import fr.f5pbg.screenlink.pc.PcClient;
import fr.f5pbg.screenlink.pc.ViewTransform;

/** Les vrais écrans de l'application, face au vrai serveur PC (commandes seulement notées). */
@RunWith(RobolectricTestRunner.class)
@Config(sdk = 34, qualifiers = "fr-rFR-w891dp-h411dp-land-xxhdpi")
public class PhoneUiTest {
    private static final String PIN = "123456";
    private final File exe = new File(System.getProperty("sl.exe"));
    private final File data = new File(System.getProperty("sl.data"));
    private final int port = 27300 + new Random().nextInt(600);
    private Process server;
    private int mark, failures;
    private PcControlActivity a;
    private ActivityController<PcControlActivity> ctl;
    private long downTime;

    // ------------------------------------------------------------------ outils

    @Before public void startServer() throws Exception {
        java.util.Locale.setDefault(java.util.Locale.FRANCE);
        data.mkdirs();
        new File(data, "log.txt").delete();
        Files.write(new File(data, "settings.ini").toPath(),
                ("ServerOn=1\nServerPin=" + PIN + "\nServerPort=" + port + "\nServerAudio=1\nTray=1\n").getBytes(StandardCharsets.US_ASCII));
        runServer();
    }

    private void runServer() throws Exception {
        ProcessBuilder pb = new ProcessBuilder(exe.getPath(), "/tray", "/srv-loopback", "/srv-dryinput");
        pb.environment().put("SCREENLINK_DATA", data.getPath());
        server = pb.start();
        Thread.sleep(1500);
    }

    @After public void stopServer() {
        if (server != null) server.destroyForcibly();
    }

    private void pump(long ms) {
        long start = System.currentTimeMillis(), last = start;
        do {
            try { Thread.sleep(5); } catch (InterruptedException e) { throw new RuntimeException(e); }
            long now = System.currentTimeMillis();
            shadowOf(Looper.getMainLooper()).idleFor(now - last, TimeUnit.MILLISECONDS);
            last = now;
        } while (last - start < ms);
    }

    private boolean waitFor(BooleanSupplier c, long ms) {
        long end = System.currentTimeMillis() + ms;
        while (System.currentTimeMillis() < end) {
            if (c.getAsBoolean()) return true;
            pump(20);
        }
        return c.getAsBoolean();
    }

    private static Object get(Object o, String name) {
        try {
            Field f = o.getClass().getDeclaredField(name);
            f.setAccessible(true);
            return f.get(o);
        } catch (Exception e) { throw new RuntimeException(e); }
    }

    private void call(Object o, String name, Class<?>[] types, Object... args) {
        try {
            java.lang.reflect.Method m = o.getClass().getDeclaredMethod(name, types);
            m.setAccessible(true);
            m.invoke(o, args);
        } catch (Exception e) { throw new RuntimeException(e); }
    }

    private static void set(Object o, String name, Object value) {
        try {
            Field f = o.getClass().getDeclaredField(name);
            f.setAccessible(true);
            f.set(o, value);
        } catch (Exception e) { throw new RuntimeException(e); }
    }

    /** Touche d'un clavier branché au téléphone, telle que l'application la traite. */
    private void key(int action, int code, int meta) {
        long now = SystemClock.uptimeMillis();
        call(a, "physicalKey", new Class<?>[]{PcClient.class, android.view.KeyEvent.class},
                get(a, "client"), new android.view.KeyEvent(now, now, action, code, 0, meta));
    }

    private String banner() { return String.valueOf(get(overlay(), "banner")); }

    private int getInt(String name) { return (Integer) get(a, name); }

    /** Titre de l'écran neutre qui remplace l'image ; null quand l'image est visible. */
    private String cover() { return (String) get(overlay(), "cover"); }

    private List<String> log() {
        List<String> r = new ArrayList<>();
        try {
            File f = new File(data, "log.txt");
            if (f.exists()) r.addAll(Files.readAllLines(f.toPath(), StandardCharsets.UTF_8));
        } catch (Exception e) { throw new RuntimeException(e); }
        return r;
    }

    private void mark() { pump(250); mark = log().size(); }

    /** Commandes reçues par le PC depuis le dernier mark() (sans la date). */
    private List<String> sent() {
        pump(350);
        List<String> l = log(), r = new ArrayList<>();
        for (int i = mark; i < l.size(); i++) {
            int k = l.get(i).indexOf("essai : ");
            if (k >= 0) r.add(l.get(i).substring(k + 8));
        }
        return r;
    }

    private void check(String what, boolean ok, Object detail) {
        System.out.println((ok ? "  ok    " : "  ECHEC ") + what + (ok ? "" : "   -> " + detail));
        if (!ok) failures++;
    }

    private static List<int[]> mouse(List<String> l) {
        List<int[]> r = new ArrayList<>();
        Pattern p = Pattern.compile("souris (-?\\d+),(-?\\d+)");
        for (String s : l) { Matcher m = p.matcher(s); if (m.matches()) r.add(new int[]{Integer.parseInt(m.group(1)), Integer.parseInt(m.group(2))}); }
        return r;
    }

    private static List<String> without(List<String> l, String prefix) {
        List<String> r = new ArrayList<>();
        for (String s : l) if (!s.startsWith(prefix)) r.add(s);
        return r;
    }

    private View overlay() { return (View) get(a, "overlay"); }
    private ViewTransform vt() { return (ViewTransform) get(a, "vt"); }

    private MotionEvent.PointerProperties props(int id) {
        MotionEvent.PointerProperties p = new MotionEvent.PointerProperties();
        p.id = id;
        p.toolType = MotionEvent.TOOL_TYPE_FINGER;
        return p;
    }

    /** Événement aux coordonnées de la zone de l'image (celle que touche le doigt). */
    private void touch(int action, float... xy) {
        int[] loc = new int[2];
        overlay().getLocationInWindow(loc);
        int n = xy.length / 2;
        MotionEvent.PointerProperties[] pp = new MotionEvent.PointerProperties[n];
        MotionEvent.PointerCoords[] pc = new MotionEvent.PointerCoords[n];
        for (int i = 0; i < n; i++) {
            pp[i] = props(i);
            pc[i] = new MotionEvent.PointerCoords();
            pc[i].x = xy[2 * i] + loc[0];
            pc[i].y = xy[2 * i + 1] + loc[1];
            pc[i].pressure = 1;
            pc[i].size = 1;
        }
        long now = SystemClock.uptimeMillis();
        if (action == MotionEvent.ACTION_DOWN) downTime = now;
        MotionEvent e = MotionEvent.obtain(downTime, now, action, n, pp, pc, 0, 0, 1, 1, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0);
        a.getWindow().getDecorView().dispatchTouchEvent(e);
        e.recycle();
        pump(16);
    }

    private static final int DOWN = MotionEvent.ACTION_DOWN, MOVE = MotionEvent.ACTION_MOVE, UP = MotionEvent.ACTION_UP;
    private static final int DOWN2 = MotionEvent.ACTION_POINTER_DOWN | (1 << MotionEvent.ACTION_POINTER_INDEX_SHIFT);
    private static final int UP2 = MotionEvent.ACTION_POINTER_UP | (1 << MotionEvent.ACTION_POINTER_INDEX_SHIFT);

    private void tap(float x, float y) { touch(DOWN, x, y); pump(40); touch(UP, x, y); }

    private static View find(View root, java.util.function.Predicate<View> p) {
        if (p.test(root)) return root;
        if (root instanceof ViewGroup) {
            ViewGroup g = (ViewGroup) root;
            for (int i = 0; i < g.getChildCount(); i++) {
                View r = find(g.getChildAt(i), p);
                if (r != null) return r;
            }
        }
        return null;
    }

    private TextView byText(View root, String text) {
        return (TextView) find(root, v -> v instanceof TextView && text.contentEquals(((TextView) v).getText()));
    }

    /** Bouton de la barre d'outils, par son libellé ; la barre est ouverte au besoin. */
    private TextView tool(String label) {
        View bar = (View) get(a, "toolbar");
        if (bar.getVisibility() != View.VISIBLE) openToolbar();
        TextView t = (TextView) find(bar, v -> v instanceof TextView && v.getContentDescription() != null && label.contentEquals(v.getContentDescription()));
        if (t == null) throw new AssertionError("bouton introuvable : " + label);
        return t;
    }

    private void openToolbar() {
        View h = (View) get(a, "handle");
        long now = SystemClock.uptimeMillis();
        MotionEvent d = MotionEvent.obtain(now, now, DOWN, h.getWidth() / 2f, h.getHeight() / 2f, 0);
        MotionEvent u = MotionEvent.obtain(now, now + 30, UP, h.getWidth() / 2f, h.getHeight() / 2f, 0);
        h.dispatchTouchEvent(d);
        h.dispatchTouchEvent(u);
        pump(100);
    }

    private PcControlActivity open(String pin) {
        Intent i = new Intent(RuntimeEnvironment.getApplication(), PcControlActivity.class)
                .putExtra("host", "127.0.0.1").putExtra("port", port).putExtra("pin", pin).putExtra("name", "PC d'essai");
        ctl = Robolectric.buildActivity(PcControlActivity.class, i).setup();
        return ctl.get();
    }

    private boolean connected() { return get(a, "client") != null && getInt("videoW") > 0; }

    // ------------------------------------------------------------------ essais

    @Test public void phoneControlsPc() throws Exception {
        a = open(PIN);
        check("connexion et première image annoncée", waitFor(this::connected, 10000), "client=" + get(a, "client") + " video=" + getInt("videoW"));
        if (!connected()) throw new AssertionError("pas de connexion : " + log());
        waitFor(() -> ((String[]) get(a, "screens")).length > 0, 3000);
        pump(1000);
        ViewTransform vt = vt();
        String[] screens = (String[]) get(a, "screens");
        float w = vt.viewW, h = vt.viewH;
        System.out.println("    vue " + (int) w + "x" + (int) h + ", image " + getInt("videoW") + "x" + getInt("videoH") + ", écrans " + String.join(" ", screens)
                + ", capture " + get(a, "captureName") + " / " + get(a, "encoderName"));
        check("vue mise en page", w > 1000 && h > 500, w + "x" + h);
        check("image ajustée à la vue", !vt.isZoomed() && Math.abs(vt.scale - vt.fitScale()) < 0.001, vt.scale + " / " + vt.fitScale());
        String primary = screens[0];
        for (String x : screens) if (x.endsWith("*")) primary = x;
        String[] first = primary.replace("*", "").split("x");
        int mw = Integer.parseInt(first[0]), mh = Integer.parseInt(first[1]);

        // --- toucher = clic à l'endroit touché
        mark();
        tap(w / 2, h / 2);
        List<String> l = sent();
        List<int[]> m = mouse(l);
        check("toucher au centre : clic gauche", l.contains("bouton 1 appuyé") && l.contains("bouton 1 relâché"), l);
        check("toucher au centre : au centre de l'écran du PC", m.size() > 0 && Math.abs(m.get(0)[0] - mw / 2) <= 3 && Math.abs(m.get(0)[1] - mh / 2) <= 3, l);
        pump(500);
        mark();
        tap(vt.screenX(0.25f), vt.screenY(0.75f));
        l = sent(); m = mouse(l);
        check("toucher au quart : bonnes coordonnées", m.size() > 0 && Math.abs(m.get(0)[0] - Math.round(0.25f * (mw - 1))) <= 3
                && Math.abs(m.get(0)[1] - Math.round(0.75f * (mh - 1))) <= 3, l);

        // --- double toucher : même point pour que Windows reconnaisse le double-clic
        pump(500);
        mark();
        tap(w / 2, h / 2);
        pump(60);
        tap(w / 2 + 30, h / 2 + 20);
        l = sent(); m = mouse(l);
        boolean same = m.size() == 4;
        for (int[] q : m) same &= q[0] == m.get(0)[0] && q[1] == m.get(0)[1];
        check("double toucher : deux clics au même point", same, l);

        // --- appui long = clic droit
        pump(500);
        mark();
        touch(DOWN, w / 3, h / 2);
        pump(800);
        touch(UP, w / 3, h / 2);
        l = sent();
        check("appui long : clic droit seulement", l.contains("bouton 2 appuyé") && l.contains("bouton 2 relâché") && !l.contains("bouton 1 appuyé"), l);

        // --- appui long puis glisser = sélection
        mark();
        touch(DOWN, w / 3, h / 2);
        pump(800);
        for (int i = 1; i <= 5; i++) touch(MOVE, w / 3 + 60 * i, h / 2 + 10 * i);
        touch(UP, w / 3 + 300, h / 2 + 50);
        l = sent();
        List<String> buttons = without(l, "souris");
        check("appui long puis glisser : bouton gauche maintenu", buttons.equals(List.of("bouton 1 appuyé", "bouton 1 relâché")) && mouse(l).size() >= 3, l);

        // --- un doigt qui glisse = défilement
        mark();
        touch(DOWN, w / 2, h / 3);
        for (int i = 1; i <= 8; i++) touch(MOVE, w / 2, h / 3 + 45 * i);
        touch(UP, w / 2, h / 3 + 360);
        l = sent();
        int wheel = 0;
        for (String s : l) if (s.startsWith("molette ")) wheel += Integer.parseInt(s.substring(s.indexOf(',') + 1));
        check("glisser vers le bas : molette vers le haut, sans clic", wheel > 120 && without(without(l, "souris"), "molette").isEmpty(), wheel + " " + l);

        // --- deux doigts : toucher = clic droit
        pump(400);
        mark();
        touch(DOWN, w / 2 - 80, h / 2);
        touch(DOWN2, w / 2 - 80, h / 2, w / 2 + 80, h / 2);
        pump(40);
        touch(UP2, w / 2 - 80, h / 2, w / 2 + 80, h / 2);
        touch(UP, w / 2 - 80, h / 2);
        l = sent();
        check("toucher à deux doigts : clic droit", without(l, "souris").equals(List.of("bouton 2 appuyé", "bouton 2 relâché")), l);

        // --- zoom à deux doigts, sans rien envoyer au PC
        pump(400);
        mark();
        float fit = vt.fitScale();
        touch(DOWN, w / 2 - 150, h / 2);
        touch(DOWN2, w / 2 - 150, h / 2, w / 2 + 150, h / 2);
        for (int i = 1; i <= 10; i++) touch(MOVE, w / 2 - 150 - 30 * i, h / 2, w / 2 + 150 + 30 * i, h / 2);
        touch(UP2, w / 2 - 450, h / 2, w / 2 + 450, h / 2);
        touch(UP, w / 2 - 450, h / 2);
        check("écarter deux doigts : zoom x3", Math.abs(vt.scale / fit - 3f) < 0.3f, vt.scale / fit);
        check("zoom : rien n'est envoyé au PC", sent().isEmpty(), sent());

        // --- un doigt dans l'image zoomée la déplace sur le téléphone
        float tx = vt.tx, ty = vt.ty;
        mark();
        touch(DOWN, w / 2 - 100, h / 2);
        for (int i = 1; i <= 6; i++) touch(MOVE, w / 2 - 100 + 40 * i, h / 2 + 25 * i);
        touch(UP, w / 2 + 140, h / 2 + 150);
        check("zoom : un doigt qui glisse déplace l'image", vt.tx > tx + 100 && vt.ty > ty + 60, "tx " + tx + " -> " + vt.tx + ", ty " + ty + " -> " + vt.ty);
        check("zoom : ce glissement n'envoie rien au PC", sent().isEmpty(), sent());
        check("image zoomée toujours dans ses bords", vt.tx <= 0.5f && vt.ty <= 0.5f && vt.tx + vt.contentW * vt.scale >= w - 0.5f, vt.tx + "," + vt.ty);

        // --- deux doigts qui glissent dans l'image zoomée = molette
        pump(300);
        tx = vt.tx; ty = vt.ty;
        float zs = vt.scale;
        mark();
        touch(DOWN, w / 2 - 100, h / 3);
        touch(DOWN2, w / 2 - 100, h / 3, w / 2 + 100, h / 3);
        for (int i = 1; i <= 8; i++) touch(MOVE, w / 2 - 100, h / 3 + 40 * i, w / 2 + 100, h / 3 + 40 * i);
        touch(UP2, w / 2 - 100, h / 3 + 320, w / 2 + 100, h / 3 + 320);
        touch(UP, w / 2 - 100, h / 3 + 320);
        l = sent();
        check("zoom : deux doigts qui glissent = molette, image immobile", l.stream().anyMatch(x -> x.startsWith("molette "))
                && without(without(l, "souris"), "molette").isEmpty() && vt.tx == tx && vt.ty == ty && vt.scale == zs, l + " " + vt.tx + "," + vt.ty);

        // --- appui long dans l'image zoomée = clic droit, même si le doigt roule un peu en se levant
        pump(400);
        mark();
        touch(DOWN, w / 2, h / 2);
        pump(800);
        touch(MOVE, w / 2 + 40, h / 2 + 20);
        touch(UP, w / 2 + 40, h / 2 + 20);
        l = sent();
        check("zoom : appui long = clic droit, doigt qui roule compris", without(l, "souris").equals(List.of("bouton 2 appuyé", "bouton 2 relâché")), l);

        // --- toucher dans l'image zoomée
        pump(400);
        mark();
        float nx = vt.normX(w * 0.6f), ny = vt.normY(h * 0.4f);
        tap(w * 0.6f, h * 0.4f);
        m = mouse(sent());
        check("toucher dans l'image zoomée : bonnes coordonnées", m.size() > 0 && Math.abs(m.get(0)[0] - Math.round(nx * (mw - 1))) <= 3
                && Math.abs(m.get(0)[1] - Math.round(ny * (mh - 1))) <= 3, nx + "," + ny + " " + (m.isEmpty() ? "" : m.get(0)[0] + "," + m.get(0)[1]));

        // --- barre d'outils : tous les boutons visibles
        openToolbar();
        View bar = (View) get(a, "toolbar"), root = (View) get(a, "root");
        check("le bouton ☰ ouvre la barre", bar.getVisibility() == View.VISIBLE, bar.getVisibility());
        @SuppressWarnings("unchecked") List<TextView> tools = (List<TextView>) get(a, "tools");
        int out = 0;
        for (TextView t : tools) {
            int[] p = new int[2], r = new int[2];
            t.getLocationInWindow(p);
            root.getLocationInWindow(r);
            if (t.getWidth() < 100 || t.getHeight() < 100 || p[0] < r[0] || p[1] < r[1] || p[0] + t.getWidth() > r[0] + root.getWidth() || p[1] + t.getHeight() > r[1] + root.getHeight()) out++;
        }
        check("les " + tools.size() + " boutons de la barre tiennent à l'écran (paysage)", out == 0, out + " hors écran");
        tool("Ajuster").performClick();
        pump(100);
        check("« Ajuster » revient à l'image entière", !vt.isZoomed(), vt.scale);

        // --- barre de touches
        tool("Touches").performClick();
        pump(300);
        View keys = (View) get(a, "keyBar");
        check("la barre de touches s'ouvre, la barre d'outils se ferme", keys.getVisibility() == View.VISIBLE && bar.getVisibility() != View.VISIBLE, keys.getVisibility());
        check("l'image se cale au-dessus des touches", vt.insetBottom > 100 && vt.ty + vt.contentH * vt.scale <= h - vt.insetBottom + 1, vt.insetBottom);
        mark();
        byText(keys, "Échap").performClick();
        l = sent();
        check("touche Échap", l.equals(List.of("touche 0x1B appuyée", "touche 0x1B relâchée")), l);
        mark();
        byText(keys, "Ctrl").performClick();
        byText(keys, "Tab").performClick();
        byText(keys, "Tab").performClick();
        l = sent();
        check("Ctrl vaut pour la touche suivante seulement", l.equals(List.of("touche 0x11 appuyée", "touche 0x09 appuyée", "touche 0x09 relâchée", "touche 0x11 relâchée",
                "touche 0x09 appuyée", "touche 0x09 relâchée")), l);
        mark();
        byText(keys, "Maj").performLongClick();
        byText(keys, "Tab").performClick();
        byText(keys, "Tab").performClick();
        byText(keys, "Maj").performClick();
        byText(keys, "Tab").performClick();
        l = sent();
        int shifts = 0;
        for (String s : l) if (s.equals("touche 0x10 appuyée")) shifts++;
        check("Maj verrouillée par appui long, puis libérée", shifts == 2 && l.size() == 10, l);
        mark();
        byText(keys, "Tout sél.").performClick();
        l = sent();
        check("Tout sélectionner = Ctrl+A", l.equals(List.of("touche 0x11 appuyée", "touche 0x41 appuyée", "touche 0x41 relâchée", "touche 0x11 relâchée")), l);

        // --- flèche maintenue = répétition, qui s'arrête au relâchement
        mark();
        TextView left = byText(keys, "←");
        left.performLongClick();
        pump(500);
        MotionEvent up = MotionEvent.obtain(SystemClock.uptimeMillis(), SystemClock.uptimeMillis(), UP, 1, 1, 0);
        left.dispatchTouchEvent(up);
        int n1 = sent().size();
        pump(500);
        int n2 = sent().size();
        check("flèche maintenue : répétée, puis arrêtée au relâchement", n1 >= 8 && n2 == n1, n1 + " puis " + n2);

        // --- clavier du téléphone
        View kb = (View) get(a, "keyboard");
        check("clavier fermé : aucun champ de saisie", kb.onCreateInputConnection(new EditorInfo()) == null, "champ actif");
        tool("Clavier").performClick();
        pump(100);
        InputConnection ic = kb.onCreateInputConnection(new EditorInfo());
        mark();
        ic.setComposingText("bonj", 1);
        ic.setComposingText("bonjour", 1);
        ic.commitText("bonjour ", 1);
        ic.commitText("é\uD83D\uDE00", 1);
        ic.deleteSurroundingText(2, 0);
        l = sent();
        check("texte tapé, accents et émoticône", l.equals(List.of("texte « bonj » mods 0", "texte « our » mods 0", "texte «   » mods 0", "texte « é\uD83D\uDE00 » mods 0",
                "touche 0x08 appuyée", "touche 0x08 relâchée", "touche 0x08 appuyée", "touche 0x08 relâchée")), l);
        mark();
        ic.setComposingText("teh", 1);
        ic.commitText("the ", 1);
        ic.performEditorAction(EditorInfo.IME_ACTION_DONE);
        l = sent();
        check("correction du clavier rejouée au PC", l.equals(List.of("texte « teh » mods 0", "touche 0x08 appuyée", "touche 0x08 relâchée", "touche 0x08 appuyée",
                "touche 0x08 relâchée", "texte « he  » mods 0", "touche 0x0D appuyée", "touche 0x0D relâchée")), l);
        mark();
        byText(keys, "Ctrl").performClick();
        ic.commitText("c", 1);
        l = sent();
        check("Ctrl de la barre + lettre du clavier", l.equals(List.of("texte « c » mods 1")), l);

        // clavier refermé par Retour ou par son propre bouton (même flottant) : plus de champ, il ne revient pas seul
        call(a, "imeChanged", new Class<?>[]{boolean.class}, true);
        call(a, "imeChanged", new Class<?>[]{boolean.class}, false);
        pump(900);
        check("clavier refermé : plus de champ de saisie", kb.onCreateInputConnection(new EditorInfo()) == null, "champ actif");

        tool("Touches").performClick();
        pump(300);
        check("la barre de touches se referme, l'image reprend sa place", keys.getVisibility() != View.VISIBLE && vt.insetBottom == 0, vt.insetBottom);
        tool("Ajuster").performClick();

        // --- clavier du téléphone en paysage : l'image entière revient à sa fermeture
        set(a, "imeHeight", (int) (h * 0.55f));
        call(a, "applyInsets", new Class<?>[0]);
        pump(200);
        check("clavier ouvert : image agrandie pour rester lisible", vt.scale > vt.fitScale() * 1.3f, vt.scale / vt.fitScale());
        set(a, "imeHeight", 0);
        call(a, "applyInsets", new Class<?>[0]);
        pump(200);
        check("clavier refermé : image entière", !vt.isZoomed() && Math.abs(vt.scale - vt.fitScale()) < 0.001, vt.scale / vt.fitScale());

        // --- Maj puis flèche maintenue : toute la répétition reste avec Maj
        tool("Touches").performClick();
        pump(300);
        mark();
        byText(keys, "Maj").performClick();
        TextView arrow = byText(keys, "←");
        arrow.performLongClick();
        pump(400);
        arrow.dispatchTouchEvent(MotionEvent.obtain(SystemClock.uptimeMillis(), SystemClock.uptimeMillis(), UP, 1, 1, 0));
        l = sent();
        int sh = 0, ar = 0;
        for (String x : l) { if (x.equals("touche 0x10 appuyée")) sh++; if (x.equals("touche 0x25 appuyée")) ar++; }
        check("Maj + flèche maintenue : Maj à chaque répétition", ar >= 4 && sh == ar, sh + " Maj pour " + ar + " flèches");

        // --- le bouton ☰ glissé en bas ne cache pas les touches
        View handleView = (View) get(a, "handle");
        a.getSharedPreferences("pc", Context.MODE_PRIVATE).edit().putFloat("handleY", 1f).apply();
        call(a, "placeHandle", new Class<?>[0]);
        check("☰ en bas : au-dessus des touches", handleView.getY() + handleView.getHeight() <= keys.getTop(), handleView.getY() + " / " + keys.getTop());
        a.getSharedPreferences("pc", Context.MODE_PRIVATE).edit().putFloat("handleY", 0f).apply();
        tool("Touches").performClick();
        pump(300);
        call(a, "placeHandle", new Class<?>[0]);

        // --- clavier branché au téléphone
        int dn = android.view.KeyEvent.ACTION_DOWN, rel = android.view.KeyEvent.ACTION_UP;
        int ctrl = android.view.KeyEvent.META_CTRL_ON | android.view.KeyEvent.META_CTRL_LEFT_ON;
        mark();
        key(dn, android.view.KeyEvent.KEYCODE_A, 0);
        key(rel, android.view.KeyEvent.KEYCODE_A, 0);
        l = sent();
        check("clavier branché : lettre envoyée comme texte", l.equals(List.of("texte « a » mods 0")), l);
        mark();
        key(dn, android.view.KeyEvent.KEYCODE_CTRL_LEFT, ctrl);
        key(dn, android.view.KeyEvent.KEYCODE_C, ctrl);
        key(rel, android.view.KeyEvent.KEYCODE_CTRL_LEFT, 0);
        key(rel, android.view.KeyEvent.KEYCODE_C, 0);
        l = sent();
        check("Ctrl lâché avant la lettre : la lettre est quand même relâchée", l.equals(List.of("touche 0xA2 appuyée", "touche 0x43 appuyée",
                "touche 0xA2 relâchée", "touche 0x43 relâchée")), l);
        mark();
        key(dn, android.view.KeyEvent.KEYCODE_CTRL_LEFT, ctrl);
        key(dn, android.view.KeyEvent.KEYCODE_MINUS, ctrl);
        key(rel, android.view.KeyEvent.KEYCODE_MINUS, ctrl);
        key(rel, android.view.KeyEvent.KEYCODE_CTRL_LEFT, 0);
        l = sent();
        check("Ctrl + ponctuation : envoyé, Ctrl reste tenu", l.equals(List.of("touche 0xA2 appuyée", "texte « - » mods 1", "touche 0xA2 appuyée",
                "touche 0xA2 relâchée")), l);

        // --- mode pavé tactile
        tool("Tactile").performClick();
        pump(100);
        check("mode pavé tactile", "Pavé".contentEquals(tool("Pavé").getContentDescription()), "");
        ((View) get(a, "toolbar")).setVisibility(View.GONE);
        float startX = (Float) get(a, "curX");
        mark();
        touch(DOWN, w / 2, h / 2);
        for (int i = 1; i <= 6; i++) { pump(30); touch(MOVE, w / 2 + 20 * i, h / 2); }
        touch(UP, w / 2 + 120, h / 2);
        l = sent(); m = mouse(l);
        check("pavé : le curseur se déplace sans clic", m.size() >= 3 && m.get(m.size() - 1)[0] > m.get(0)[0] && without(l, "souris").isEmpty()
                && (Float) get(a, "curX") > startX, l);
        pump(600);
        mark();
        tap(w / 4, h / 4);
        pump(400);
        l = sent();
        check("pavé : toucher = clic à l'endroit du curseur", without(l, "souris").equals(List.of("bouton 1 appuyé", "bouton 1 relâché")), l);
        pump(600);
        mark();
        touch(DOWN, w / 2 - 80, h / 3);
        touch(DOWN2, w / 2 - 80, h / 3, w / 2 + 80, h / 3);
        for (int i = 1; i <= 8; i++) touch(MOVE, w / 2 - 80, h / 3 + 40 * i, w / 2 + 80, h / 3 + 40 * i);
        touch(UP2, w / 2 - 80, h / 3 + 320, w / 2 + 80, h / 3 + 320);
        touch(UP, w / 2 - 80, h / 3 + 320);
        l = sent();
        check("pavé : deux doigts qui glissent = molette", l.size() > 0 && l.stream().allMatch(s -> s.startsWith("molette ")), l);
        tool("Pavé").performClick();
        pump(100);

        // --- presse-papiers et verrouillage
        ClipboardManager cm = (ClipboardManager) a.getSystemService(Context.CLIPBOARD_SERVICE);
        cm.setPrimaryClip(ClipData.newPlainText("x", "avant"));
        tool("Copier du PC").performClick();
        check("copier du PC vers le téléphone", waitFor(() -> "essai presse-papiers".contentEquals(cm.getPrimaryClip().getItemAt(0).getText()), 3000),
                cm.getPrimaryClip().getItemAt(0).getText());
        cm.setPrimaryClip(ClipData.newPlainText("x", "à coller"));
        mark();
        tool("Coller au PC").performClick();
        l = sent();
        check("coller au PC", l.equals(List.of("presse-papiers « à coller » coller=1")), l);
        mark();
        tool("Verrouiller").performClick();
        pump(200);
        AlertDialog dlg = ShadowAlertDialog.getLatestAlertDialog();
        check("verrouiller demande confirmation", dlg != null && dlg.isShowing() && sent().isEmpty(), dlg);
        dlg.getButton(AlertDialog.BUTTON_POSITIVE).performClick();
        l = sent();
        check("verrouillage après confirmation", l.equals(List.of("verrouillage")), l);

        // --- écrans du PC
        if (screens.length > 1) {
            for (int s = 1; s <= screens.length; s++) {
                int want = (getInt("screen") + 1) % screens.length;
                String[] d = screens[want].replace("*", "").split("x");
                boolean portrait = Integer.parseInt(d[1]) > Integer.parseInt(d[0]);
                String label = "Écran " + (getInt("screen") + 1);
                tool(label).performClick();
                boolean ok = waitFor(() -> getInt("screen") == want && (getInt("videoH") > getInt("videoW")) == portrait && get(a, "linkMessage") == null, 6000);
                check("écran " + (want + 1) + " (" + screens[want] + ") : image " + getInt("videoW") + "x" + getInt("videoH"), ok, getInt("screen"));
                pump(500);
                check("écran " + (want + 1) + " : image entière à l'écran", !vt().isZoomed() && vt.contentW == getInt("videoW") && vt.contentH == getInt("videoH"), vt.scale);
            }
        } else System.out.println("    (un seul écran : changement d'écran non essayé)");

        // --- bouton 🖥 sous ☰ : écran suivant d'un toucher, liste par appui long
        if (screens.length > 1) {
            call(a, "showToolbar", new Class<?>[]{boolean.class}, false);
            View knob = (View) get(a, "screenKnob"), menu = (View) get(a, "handle");
            check("bouton 🖥 visible sous ☰", knob.getVisibility() == View.VISIBLE && knob.getX() == menu.getX() && knob.getY() > menu.getY(),
                    knob.getVisibility() + " " + knob.getX() + "," + knob.getY());
            openToolbar();
            check("bouton 🖥 caché quand la barre est ouverte", knob.getVisibility() != View.VISIBLE, knob.getVisibility());
            openToolbar();                       // le même toucher sur ☰ la referme
            int want = (getInt("screen") + 1) % screens.length;
            knob.performClick();
            boolean ok = waitFor(() -> getInt("screen") == want && get(a, "linkMessage") == null, 6000);
            check("un toucher sur 🖥 : écran " + (want + 1), ok && ((TextView) knob).getText().toString().endsWith(String.valueOf(want + 1)), ((TextView) knob).getText());
            pump(500);
            knob.performLongClick();
            pump(200);
            AlertDialog list = ShadowAlertDialog.getLatestAlertDialog();
            boolean shown = list != null && list.isShowing() && list.getListView().getAdapter().getCount() == screens.length;
            check("appui long sur 🖥 : la liste des " + screens.length + " écrans", shown, list);
            if (shown) {
                list.getListView().performItemClick(null, 0, 0);
                ok = waitFor(() -> getInt("screen") == 0 && get(a, "linkMessage") == null, 6000);
                check("choix dans la liste : écran 1", ok, getInt("screen"));
                pump(500);
            }
        }

        // --- qualité de l'image
        ((View) get(a, "toolbar")).setVisibility(View.GONE);
        tool("Image").performClick();
        pump(200);
        dlg = ShadowAlertDialog.getLatestAlertDialog();
        check("réglage de qualité ouvert", dlg != null && dlg.isShowing(), dlg);
        List<Spinner> spinners = new ArrayList<>();
        find(dlg.getWindow().getDecorView(), v -> { if (v instanceof Spinner) spinners.add((Spinner) v); return false; });
        check("trois listes (netteté, fluidité, débit)", spinners.size() == 3, spinners.size());
        spinners.get(0).setSelection(0);
        pump(100);
        dlg.getButton(AlertDialog.BUTTON_POSITIVE).performClick();
        check("netteté 720p appliquée par le PC", waitFor(() -> getInt("videoW") == 1280, 6000), getInt("videoW"));

        // --- son, orientation, infos
        ((View) get(a, "toolbar")).setVisibility(View.GONE);
        tool("Son").performClick();
        pump(100);
        check("son coupé", !(Boolean) get(a, "sound") && tool("Muet") != null, get(a, "sound"));
        tool("Muet").performClick();
        check("son rétabli", (Boolean) get(a, "sound"), get(a, "sound"));
        tool("Auto").performClick();
        check("orientation : paysage", a.getRequestedOrientation() == ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE, a.getRequestedOrientation());
        tool("Paysage").performClick();
        check("orientation : portrait", a.getRequestedOrientation() == ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT, a.getRequestedOrientation());
        tool("Portrait").performClick();
        check("orientation : auto", a.getRequestedOrientation() == ActivityInfo.SCREEN_ORIENTATION_FULL_USER, a.getRequestedOrientation());
        tool("Infos").performClick();
        pump(2500);
        String stats = (String) get(overlay(), "stats");
        check("cadre d'informations", stats != null && stats.contains("Mbit/s"), stats);
        System.out.println("    " + String.valueOf(stats).replace("\n", " | "));
        tool("Infos").performClick();

        // --- touche Retour du téléphone
        ((View) get(a, "toolbar")).setVisibility(View.GONE);
        openToolbar();
        a.onBackPressed();
        check("Retour ferme la barre d'abord", ((View) get(a, "toolbar")).getVisibility() != View.VISIBLE && !a.isFinishing(), a.isFinishing());
        a.onBackPressed();
        check("Retour : un deuxième appui est demandé", !a.isFinishing() && ShadowToast.getTextOfLatestToast().contains("Retour"), ShadowToast.getTextOfLatestToast());

        // --- messages : PC verrouillé avant la première image, décodeur en échec
        set(a, "linkMessage", "En attente de l'image du PC…");
        call(a, "info", new Class<?>[]{String.class, String.class}, "locked", "1");
        check("PC verrouillé : expliqué même sans image", banner().contains("verrouillé"), banner());
        call(a, "info", new Class<?>[]{String.class, String.class}, "locked", "0");
        check("déverrouillé : retour au message précédent", banner().contains("En attente"), banner());
        a.videoFailed();
        pump(100);
        check("décodeur en échec : message avec la marche à suivre", banner().contains("Fluide (720p)"), banner());

        // --- PC muet (Wi-Fi coupé) : écran neutre, et les touchers ne sont pas mis en attente
        a.onSurfaceTextureUpdated(null);
        set(get(a, "client"), "lastRx", System.nanoTime() - 10_000_000_000L);
        ((Runnable) get(a, "everySecond")).run();
        check("PC muet : « Liaison interrompue » à la place de l'image", "Liaison interrompue".equals(cover()) && banner().contains("ne répond plus"), cover() + " / " + banner());
        List<String> before = log();
        tap(vt.viewW / 2, vt.viewH / 2);
        check("PC muet : le toucher n'est pas envoyé", log().stream().skip(before.size()).noneMatch(x -> x.contains("bouton")), log());
        check("PC de nouveau là : l'image revient", waitFor(() -> cover() == null, 5000), cover());

        // --- appli en arrière-plan puis de retour
        ctl.pause().stop();
        pump(300);
        check("arrière-plan : liaison fermée", get(a, "client") == null, get(a, "client"));
        check("arrière-plan : la dernière image est cachée", cover() != null, cover());
        ctl.restart().start().resume();
        check("de retour : reconnecté", waitFor(this::connected, 8000) && waitFor(() -> get(a, "linkMessage") == null, 5000), get(a, "linkMessage"));
        check("de retour : écran neutre jusqu'à la première image affichée", "".equals(cover()), cover());
        a.onSurfaceTextureUpdated(null);
        check("première image affichée : écran neutre retiré", cover() == null, cover());

        // --- PC arrêté puis relancé (comme « Relancer en administrateur »)
        server.destroyForcibly();
        server.waitFor();
        check("PC disparu : signalé", waitFor(() -> get(a, "client") == null && String.valueOf(get(a, "linkMessage")).contains("injoignable"), 8000), get(a, "linkMessage"));
        check("PC disparu : « Liaison interrompue », pas la dernière image", "Liaison interrompue".equals(cover()), cover());
        runServer();
        check("PC revenu : reconnexion automatique", waitFor(() -> get(a, "client") != null && get(a, "linkMessage") == null, 12000), get(a, "linkMessage"));
        mark();
        tap(vt.viewW / 2, vt.viewH / 2);
        l = sent();
        check("la commande repart après la reconnexion", l.contains("bouton 1 appuyé"), l);

        tool("Quitter").performClick();
        check("« Quitter » ferme l'écran de commande", a.isFinishing(), a.isFinishing());
        ctl.pause().stop().destroy();
        pump(500);

        // --- mauvais code
        RuntimeEnvironment.getApplication().getSharedPreferences("pc", Context.MODE_PRIVATE).edit().putString("pin:127.0.0.1", "000000").commit();
        a = open("000000");
        check("mauvais code : écran fermé avec le motif", waitFor(() -> a.isFinishing(), 8000)
                && shadowOf(a).getResultCode() == PcControlActivity.RESULT_REFUSED + PcClient.REFUSED_PIN, shadowOf(a).getResultCode());
        check("code refusé : oublié, pas renvoyé tout seul", !a.getSharedPreferences("pc", Context.MODE_PRIVATE).contains("pin:127.0.0.1"), "toujours enregistré");
        ctl.pause().stop().destroy();

        assertEquals("essais en échec", 0, failures);
    }

    @Test public void noPcAtAll() throws Exception {
        server.destroyForcibly();
        server.waitFor();
        a = open(PIN);
        check("aucun PC : « Absence de liaison »", waitFor(() -> "Absence de liaison".equals(cover()), 8000) && banner().contains("injoignable"), cover() + " / " + banner());
        ctl.pause().stop().destroy();
        assertEquals("essais en échec", 0, failures);
    }

    @Test public void portraitToolbarAndConnectScreen() throws Exception {
        RuntimeEnvironment.setQualifiers("+w411dp-h891dp-port");
        a = open(PIN);
        check("portrait : connexion", waitFor(this::connected, 10000), getInt("videoW"));
        pump(1000);
        openToolbar();
        @SuppressWarnings("unchecked") List<TextView> tools = (List<TextView>) get(a, "tools");
        View root = (View) get(a, "root");
        int out = 0;
        for (TextView t : tools) {
            int[] p = new int[2], r = new int[2];
            t.getLocationInWindow(p);
            root.getLocationInWindow(r);
            if (t.getWidth() < 100 || p[0] < r[0] || p[0] + t.getWidth() > r[0] + root.getWidth() || p[1] + t.getHeight() > r[1] + root.getHeight()) out++;
        }
        check("portrait (" + root.getWidth() + "x" + root.getHeight() + ") : les " + tools.size() + " boutons tiennent à l'écran", out == 0, out + " hors écran");
        ctl.pause().stop().destroy();

        a = open(PIN);
        waitFor(this::connected, 10000);
        pump(800);
        ViewTransform pv = vt();
        float w = pv.viewW, ht = pv.viewH;
        System.out.println("    portrait : image de y=" + (int) pv.screenY(0) + " à " + (int) pv.screenY(1) + " sur " + (int) ht);
        mark();
        tap(w * 0.3f, pv.screenY(0) - 300);
        tap(w * 0.3f, pv.screenY(1) + 300);
        pump(300);
        touch(DOWN, w * 0.3f, pv.screenY(1) + 300);
        pump(800);
        touch(UP, w * 0.3f, pv.screenY(1) + 300);
        List<String> l = sent();
        check("portrait : toucher la bande noire ne clique pas", l.isEmpty(), l);
        pump(400);
        mark();
        tap(w / 2, ht / 2);
        l = sent();
        check("portrait : toucher l'image clique", l.contains("bouton 1 appuyé"), l);
        pump(400);
        mark();
        float fit = pv.fitScale();
        touch(DOWN, w / 2 - 100, pv.screenY(1) + 200);
        touch(DOWN2, w / 2 - 100, pv.screenY(1) + 200, w / 2 + 100, pv.screenY(1) + 200);
        float y = pv.screenY(1) + 200;
        for (int i = 1; i <= 8; i++) touch(MOVE, w / 2 - 100 - 25 * i, y, w / 2 + 100 + 25 * i, y);
        touch(UP2, w / 2 - 300, y, w / 2 + 300, y);
        touch(UP, w / 2 - 300, y);
        check("portrait : zoom à deux doigts depuis la bande noire", pv.scale > fit * 2 && sent().isEmpty(), pv.scale / fit);
        pv.fit();

        // rotation avec la barre ouverte
        openToolbar();
        View r2 = (View) get(a, "root");
        r2.getLayoutParams().width = 2673;          // nouvelle taille de fenêtre, comme à la rotation
        r2.getLayoutParams().height = 1233;
        r2.requestLayout();
        pump(500);
        @SuppressWarnings("unchecked") List<TextView> t2 = (List<TextView>) get(a, "tools");
        View bar = (View) get(a, "toolbar");
        int out2 = 0;
        for (TextView t : t2) {
            int[] tp = new int[2], rp = new int[2];
            t.getLocationInWindow(tp);
            r2.getLocationInWindow(rp);
            if (t.getWidth() < 100 || tp[0] < rp[0] || tp[0] + t.getWidth() > rp[0] + r2.getWidth() || tp[1] + t.getHeight() > rp[1] + r2.getHeight()) out2++;
        }
        check("rotation barre ouverte (" + r2.getWidth() + "x" + r2.getHeight() + ", " + ((ViewGroup) bar).getChildCount() + " ligne) : tout tient",
                bar.getVisibility() == View.VISIBLE && r2.getWidth() > r2.getHeight() && ((ViewGroup) bar).getChildCount() == 1 && out2 == 0, out2 + " hors écran");
        ctl.pause().stop().destroy();

        // --- écran principal puis écran de connexion
        Update.api = "http://127.0.0.1:1/";      // essais sans Internet (la mise à jour a son propre essai)
        MainActivity main = Robolectric.buildActivity(MainActivity.class).setup().get();
        TextView go = (TextView) find(main.getWindow().getDecorView(), v -> v instanceof Button && ((Button) v).getText().toString().contains("Commander le PC"));
        check("accueil : bouton « Commander le PC »", go != null, "");
        go.performClick();
        Intent next = shadowOf(main).getNextStartedActivity();
        check("il ouvre l'écran de connexion", next != null && next.getComponent().getClassName().endsWith("PcConnectActivity"), next);

        PcConnectActivity c = Robolectric.buildActivity(PcConnectActivity.class).setup().get();
        pump(2000);
        EditText host = (EditText) get(c, "edHost"), pin = (EditText) get(c, "edPin");
        Button connect = (Button) get(c, "btnConnect");
        connect.performClick();
        TextView msg = (TextView) get(c, "message");
        host.setText("");
        pin.setText("");
        connect.performClick();
        check("adresse vide : message", msg.getVisibility() == View.VISIBLE && msg.getText().toString().contains("adresse"), msg.getText());
        host.setText("127.0.0.1:" + port);
        pin.setText("12");
        connect.performClick();
        check("code incomplet : message", msg.getText().toString().contains("6 chiffres"), msg.getText());
        while (shadowOf(c).getNextStartedActivity() != null) { }
        pin.setText(PIN);
        connect.performClick();
        Intent ctrl = shadowOf(c).getNextStartedActivity();
        check("« Connecter » ouvre la commande avec l'adresse, le port et le code", ctrl != null && "127.0.0.1".equals(ctrl.getStringExtra("host"))
                && ctrl.getIntExtra("port", 0) == port && PIN.equals(ctrl.getStringExtra("pin")), ctrl == null ? "rien" : ctrl.getExtras());
        shadowOf(c).receiveResult(ctrl, PcControlActivity.RESULT_REFUSED + PcClient.REFUSED_PIN, null);
        check("code refusé : expliqué, champ vidé", msg.getText().toString().contains("Code refusé") && pin.getText().length() == 0, msg.getText());

        assertEquals("essais en échec", 0, failures);
    }
}
