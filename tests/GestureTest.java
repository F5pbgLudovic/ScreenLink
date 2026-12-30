import fr.f5pbg.screenlink.pc.GestureEngine;
import fr.f5pbg.screenlink.pc.ViewTransform;

import java.util.ArrayList;
import java.util.List;
import java.util.Locale;

/** Essais automatiques des gestes et du zoom : tests\run.ps1 */
public class GestureTest {
    static final List<String> log = new ArrayList<>();
    static int failures = 0, passed = 0;
    static boolean zoomed = false;            // l'image du PC est agrandie sur le téléphone

    static String r(float v) { return String.valueOf(Math.round(v)); }

    static final GestureEngine.Out OUT = new GestureEngine.Out() {
        public void pointAt(float x, float y) { log.add("point " + r(x) + "," + r(y)); }
        public void moveBy(float dx, float dy) { log.add("move " + r(dx) + "," + r(dy)); }
        public void click(int b) { log.add("click " + b); }
        public void button(int b, boolean d) { log.add("button " + b + (d ? " down" : " up")); }
        public void scroll(float dx, float dy) { log.add("scroll " + r(dx) + "," + r(dy)); }
        public void zoom(float f, float x, float y) { log.add(String.format(Locale.US, "zoom %.2f", f)); }
        public void pan(float dx, float dy) { log.add("pan " + r(dx) + "," + r(dy)); }
        public boolean zoomed() { return zoomed; }
        public void haptic() { log.add("haptic"); }
    };

    static void expect(String name, String... want) {
        List<String> w = java.util.Arrays.asList(want);
        if (log.equals(w)) passed++;
        else { failures++; System.out.println("ECHEC " + name + "\n   attendu " + w + "\n   obtenu  " + log); }
        log.clear();
    }

    static void check(String name, boolean ok, String detail) {
        if (ok) passed++;
        else { failures++; System.out.println("ECHEC " + name + " : " + detail); }
    }

    static boolean near(float a, float b) { return Math.abs(a - b) < 0.6f; }

    public static void main(String[] args) {
        direct();
        agrandi();
        trackpad();
        transform();
        System.out.println(passed + " essais réussis, " + failures + " échecs");
        System.exit(failures == 0 ? 0 : 1);
    }

    static void direct() {
        GestureEngine g = new GestureEngine(OUT, 1f);

        g.down(0, 100, 100, 1000); g.up(0, 101, 101, 1050);
        expect("toucher", "point 100,100", "click 1");

        g.down(0, 110, 105, 1200); g.up(0, 110, 105, 1250);
        expect("double toucher au même endroit", "point 100,100", "click 1");

        g.down(0, 300, 300, 2000);
        check("échéance appui long", g.nextTimer() == 2000 + GestureEngine.LONG_MS, "" + g.nextTimer());
        g.tick(2500); g.up(0, 301, 300, 2600);
        expect("appui long = clic droit", "haptic", "point 300,300", "click 2");

        g.down(0, 100, 100, 3000); g.tick(3460);
        g.move(0, 150, 100); g.frame(3500);
        g.move(0, 160, 110); g.frame(3520);
        g.up(0, 170, 120, 3560);
        expect("appui long puis glisser", "haptic", "point 100,100", "button 1 down", "point 150,100", "point 160,110", "point 170,120", "button 1 up");

        g.down(0, 200, 400, 4000);
        g.move(0, 202, 430); g.frame(4020);
        g.move(0, 202, 440); g.frame(4040);
        g.up(0, 202, 440, 4060);
        expect("un doigt qui glisse = défilement", "point 200,400", "scroll 2,30", "scroll 0,10");

        g.down(0, 100, 300, 5000); g.down(1, 200, 300, 5010);
        g.move(0, 50, 300); g.move(1, 250, 300); g.frame(5030);
        g.up(0, 50, 300, 5050); g.up(1, 250, 300, 5060);
        expect("pincer = zoom", "zoom 2.00", "pan 0,0");

        g.down(0, 100, 300, 6000); g.down(1, 200, 300, 6005);
        g.move(0, 100, 340); g.move(1, 200, 340); g.frame(6030);
        g.up(0, 100, 340, 6500); g.up(1, 200, 340, 6510);
        expect("deux doigts qui glissent = déplacement de la vue", "zoom 1.00", "pan 0,40");

        g.down(0, 100, 300, 7000); g.down(1, 200, 320, 7040);
        g.up(1, 200, 320, 7120); g.up(0, 100, 300, 7140);
        expect("toucher à deux doigts = clic droit", "point 150,310", "click 2");

        g.down(0, 100, 100, 8000); g.tick(8500);
        g.move(0, 200, 100); g.frame(8520);
        g.cancel();
        expect("annulation pendant un glissement", "haptic", "point 100,100", "button 1 down", "point 200,100", "button 1 up");

        g.down(0, 100, 100, 9000); g.down(1, 120, 100, 9010);
        g.up(0, 100, 100, 9400); g.up(1, 120, 100, 9410);
        expect("deux doigts immobiles longtemps : rien");
    }

    /** Image agrandie (tactile) : un doigt la déplace, deux doigts font défiler, l'appui long reste un clic droit. */
    static void agrandi() {
        log.clear();
        GestureEngine g = new GestureEngine(OUT, 1f);
        zoomed = true;

        g.down(0, 200, 400, 1000);
        g.move(0, 230, 400); g.frame(1020);
        g.move(0, 240, 410); g.frame(1040);
        g.up(0, 240, 410, 1060);
        expect("agrandi : un doigt qui glisse déplace l'image, sans molette ni clic", "pan 30,0", "pan 10,10");

        g.down(0, 120, 130, 2000); g.up(0, 120, 130, 2040);
        expect("agrandi : toucher = clic", "point 120,130", "click 1");

        g.down(0, 300, 300, 3000); g.tick(3460);
        g.move(0, 315, 305); g.frame(3480);
        g.up(0, 315, 305, 3500);
        expect("appui long, doigt qui roule en se levant = clic droit", "haptic", "point 300,300", "click 2");

        g.down(0, 200, 400, 4000);
        g.move(0, 230, 400); g.frame(4020);
        g.down(1, 300, 400, 4030);
        g.move(0, 230, 440); g.move(1, 300, 440); g.frame(4050);
        g.move(0, 230, 460); g.move(1, 300, 460); g.frame(4070);
        g.up(0, 230, 460, 4090); g.up(1, 300, 460, 4100);
        expect("agrandi : deux doigts qui glissent = molette", "pan 30,0", "point 265,400", "scroll 0,40", "scroll 0,20");

        g.down(0, 100, 300, 5000); g.down(1, 200, 300, 5005);
        g.move(1, 222, 300); g.frame(5020);
        g.move(1, 250, 300); g.frame(5040);
        g.up(0, 100, 300, 5060); g.up(1, 250, 300, 5070);
        expect("agrandi : pincement avec un doigt immobile = zoom, pas molette", "zoom 1.23", "pan 14,0");

        g.down(0, 100, 300, 6000); g.down(1, 200, 300, 6005);
        g.up(0, 100, 300, 6080); g.up(1, 200, 300, 6090);
        expect("agrandi : toucher à deux doigts = clic droit", "point 150,300", "click 2");

        zoomed = false;
        g.down(0, 200, 400, 7000);
        g.move(0, 200, 430); g.frame(7020);
        g.up(0, 200, 430, 7040);
        expect("image entière : un doigt qui glisse redevient la molette", "point 200,400", "scroll 0,30");
    }

    static void trackpad() {
        GestureEngine g = new GestureEngine(OUT, 1f);
        g.mode = GestureEngine.TRACKPAD;

        g.down(0, 100, 100, 1000); g.up(0, 100, 100, 1050);
        check("échéance relâchement", g.nextTimer() == 1050 + GestureEngine.TAP_RELEASE_MS, "" + g.nextTimer());
        g.tick(1300);
        expect("pavé : toucher", "button 1 down", "button 1 up");

        g.down(0, 100, 100, 2000); g.up(0, 100, 100, 2050);
        g.down(0, 102, 100, 2120); g.up(0, 102, 100, 2170);
        g.tick(2600);
        expect("pavé : double toucher", "button 1 down", "button 1 up", "click 1");

        g.down(0, 100, 100, 3000); g.up(0, 100, 100, 3050);
        g.down(0, 100, 100, 3120);
        g.move(0, 140, 100); g.frame(3300);
        g.up(0, 140, 100, 3350);
        g.tick(4000);
        check("pavé : toucher-glisser = glisser-déposer", log.size() == 3 && log.get(0).equals("button 1 down") && log.get(1).startsWith("move ")
                && log.get(2).equals("button 1 up"), log.toString());
        log.clear();

        g.down(0, 100, 100, 5000);
        g.move(0, 111, 100); g.frame(5100);
        g.move(0, 112, 100); g.frame(5200);
        g.up(0, 112, 100, 5220);
        g.tick(6000);
        expect("pavé : déplacement lent, sans accélération", "move 11,0", "move 1,0");

        g.down(0, 100, 100, 6000);
        g.move(0, 300, 100); g.frame(6040);
        g.up(0, 300, 100, 6050);
        check("pavé : mouvement rapide accéléré", log.size() == 1 && Integer.parseInt(log.get(0).substring(5).split(",")[0]) > 400, log.toString());
        log.clear();

        g.down(0, 100, 300, 7000); g.down(1, 200, 300, 7010);
        g.move(0, 100, 330); g.move(1, 200, 330); g.frame(7050);
        g.move(0, 100, 350); g.move(1, 200, 350); g.frame(7080);
        g.up(0, 100, 350, 7100); g.up(1, 200, 350, 7110);
        expect("pavé : deux doigts qui glissent = défilement", "scroll 0,30", "scroll 0,20");

        g.down(0, 100, 300, 8000); g.down(1, 200, 300, 8010);
        g.move(0, 80, 300); g.move(1, 220, 300); g.frame(8050);
        g.up(0, 80, 300, 8100); g.up(1, 220, 300, 8110);
        expect("pavé : pincer = zoom", "zoom 1.40", "pan 0,0");

        g.down(0, 100, 300, 9000); g.down(1, 200, 300, 9010);
        g.up(0, 100, 300, 9080); g.up(1, 200, 300, 9100);
        expect("pavé : toucher à deux doigts = clic droit", "click 2");

        g.down(0, 100, 100, 10000); g.tick(10500); g.up(0, 100, 100, 10600);
        expect("pavé : appui long = clic droit", "haptic", "click 2");
    }

    static void transform() {
        ViewTransform t = new ViewTransform();
        t.setView(1080, 2000);
        t.setContent(1920, 1080);
        check("ajustement", near(t.scale, 0.5625f) && near(t.tx, 0) && near(t.ty, (2000 - 607.5f) / 2), t.scale + " " + t.tx + " " + t.ty);

        float nx = t.normX(200), ny = t.normY(1000);
        t.zoom(3, 200, 1000);
        check("zoom : le point sous les doigts ne bouge pas", near(t.screenX(nx), 200), "x " + t.screenX(nx));
        check("zoom actif", t.isZoomed(), "");
        t.pan(100000, 100000);
        check("déplacement borné à gauche", near(t.tx, 0), "tx " + t.tx);
        check("déplacement vertical borné en haut", near(t.ty, 0) || t.contentH * t.scale <= t.viewH, "ty " + t.ty);
        t.pan(-100000, 0);
        check("déplacement borné à droite", near(t.tx, t.viewW - t.contentW * t.scale), "tx " + t.tx);
        t.zoom(0.001f, 500, 500);
        check("pas plus petit que l'écran entier", near(t.scale, t.fitScale()), "" + t.scale);
        t.zoom(1000, 540, 1000);
        check("zoom maximal", near(t.scale, t.maxScale()), "" + t.scale);

        t.fit();
        t.setInsetBottom(1400);
        check("clavier : image dans la partie visible", t.ty >= -0.5f && t.ty + t.contentH * t.scale <= 600.5f, "ty " + t.ty);
        t.setInsetBottom(0);

        t.zoom(4, 540, 1000);
        t.reveal(1f, 1f, 80);
        check("suivi du curseur", t.screenX(1f) <= 1080.5f && t.screenY(1f) <= 2000.5f && t.screenX(1f) > 900, t.screenX(1f) + " " + t.screenY(1f));

        float zoom = t.scale / t.fitScale();
        t.setView(2000, 1080);
        check("rotation : zoom conservé", near(t.scale / t.fitScale(), zoom) || near(t.scale, t.maxScale()), t.scale / t.fitScale() + " / " + zoom);
        t.fit();
        t.setView(1080, 2000);
        check("rotation : image entière conservée", near(t.scale, t.fitScale()), "" + t.scale);

        float sx = t.screenX(0.25f), sy = t.screenY(0.75f);
        check("aller-retour des coordonnées", Math.abs(t.normX(sx) - 0.25f) < 0.001f && Math.abs(t.normY(sy) - 0.75f) < 0.001f, "");

        // clavier en paysage : zoom automatique, oublié à la fermeture
        t.setView(2000, 1080);
        t.fit();
        t.setInsetBottom(600);
        t.zoomTemporary(2, 1000, 200);
        t.setInsetBottom(0);
        check("clavier refermé : image entière de nouveau", near(t.scale, t.fitScale()), t.scale + " / " + t.fitScale());
        t.setInsetBottom(200);
        check("barre de touches ensuite : image réduite au-dessus", t.ty + t.contentH * t.scale <= 880.5f, "" + (t.ty + t.contentH * t.scale));
        t.setInsetBottom(0);
        t.zoom(2, 1000, 500);
        t.setInsetBottom(600);
        t.setInsetBottom(0);
        check("zoom choisi par l'utilisateur conservé", near(t.scale, t.fitScale() * 2), t.scale / t.fitScale() + "");
    }
}
