package fr.f5pbg.screenlink;

import static org.junit.Assert.assertEquals;
import static org.robolectric.Shadows.shadowOf;

import android.app.AlertDialog;
import android.content.DialogInterface;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.os.Looper;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.TextView;

import org.junit.Test;
import org.junit.runner.RunWith;
import org.robolectric.Robolectric;
import org.robolectric.RobolectricTestRunner;
import org.robolectric.RuntimeEnvironment;
import org.robolectric.annotation.Config;
import org.robolectric.shadows.ShadowDialog;
import org.robolectric.shadows.ShadowToast;

import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.util.Arrays;
import java.util.function.BooleanSupplier;

/** Bouton « Mise à jour » du téléphone, face à un faux dépôt sur le PC (rien n'est demandé à GitHub). */
@RunWith(RobolectricTestRunner.class)
@Config(sdk = 34, qualifiers = "fr-rFR-w411dp-h891dp-xxhdpi")
public class UpdateTest {
    private int failures;
    private volatile String tag = "v9.9";
    private volatile int asked;

    private void check(String what, boolean ok, Object detail) {
        System.out.println((ok ? "  ok    " : "  ECHEC ") + what + (ok ? "" : "   -> " + detail));
        if (!ok) failures++;
    }

    /** Faux dépôt : répond à toute demande par la fiche de la version « tag ». */
    private void serve(ServerSocket web, String base) {
        while (!web.isClosed()) {
            try (Socket c = web.accept()) {
                BufferedReader in = new BufferedReader(new InputStreamReader(c.getInputStream(), "ISO-8859-1"));
                String line;
                while ((line = in.readLine()) != null && !line.isEmpty()) { }
                asked++;
                byte[] b = ("{\"tag_name\":\"" + tag + "\",\"assets\":["
                        + "{\"name\":\"ScreenLinkPC.exe\",\"browser_download_url\":\"" + base + "dl/ScreenLinkPC.exe\"},"
                        + "{\"name\":\"ScreenLink-9.9.apk\",\"browser_download_url\":\"" + base + "dl/ScreenLink-9.9.apk\"}]}").getBytes("UTF-8");
                OutputStream o = c.getOutputStream();
                o.write(("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + b.length + "\r\nConnection: close\r\n\r\n").getBytes("ISO-8859-1"));
                o.write(b);
                o.flush();
            } catch (IOException e) {
                if (!web.isClosed()) System.out.println("faux dépôt : " + e);
            }
        }
    }

    private static boolean waitFor(BooleanSupplier c) throws InterruptedException {
        for (int i = 0; i < 500; i++) {
            shadowOf(Looper.getMainLooper()).idle();
            if (c.getAsBoolean()) return true;
            Thread.sleep(10);
        }
        return false;
    }

    private static Button button(View v, String contains) {
        if (v instanceof Button && ((Button) v).getText().toString().contains(contains)) return (Button) v;
        if (v instanceof ViewGroup)
            for (int i = 0; i < ((ViewGroup) v).getChildCount(); i++) {
                Button b = button(((ViewGroup) v).getChildAt(i), contains);
                if (b != null) return b;
            }
        return null;
    }

    private static boolean shows(View v, String contains) {
        if (v instanceof TextView && ((TextView) v).getText().toString().contains(contains)) return true;
        if (v instanceof ViewGroup)
            for (int i = 0; i < ((ViewGroup) v).getChildCount(); i++) if (shows(((ViewGroup) v).getChildAt(i), contains)) return true;
        return false;
    }

    private static AlertDialog dialog() {
        android.app.Dialog d = ShadowDialog.getLatestDialog();
        return d instanceof AlertDialog && d.isShowing() ? (AlertDialog) d : null;
    }

    @Test public void updateButton() throws Exception {
        check("ordre des versions", Update.newer("2.3", "2.2") && Update.newer("2.10", "2.9") && !Update.newer("2.2", "2.2") && !Update.newer("1.3", "2.2"), "ordre");

        ServerSocket web = new ServerSocket(0, 5, InetAddress.getByName("127.0.0.1"));
        String base = "http://127.0.0.1:" + web.getLocalPort() + "/";
        Thread t = new Thread(() -> serve(web, base), "faux-depot");
        t.setDaemon(true);
        t.start();
        Update.api = base + "latest";
        Update.files = base + "dl/";
        try {
            PackageInfo info = RuntimeEnvironment.getApplication().getPackageManager()
                    .getPackageInfo("fr.f5pbg.screenlink", PackageManager.GET_PERMISSIONS);
            String now = info.versionName;
            check("aucun droit d'installer des applications (Google Play Protect)",
                    !Arrays.asList(info.requestedPermissions).contains("android.permission.REQUEST_INSTALL_PACKAGES"), Arrays.toString(info.requestedPermissions));

            MainActivity main = Robolectric.buildActivity(MainActivity.class).setup().get();
            View root = main.getWindow().getDecorView();
            check("au lancement, la nouvelle version est cherchée et signalée sur le bouton",
                    waitFor(() -> button(root, "Version 9.9 disponible") != null), "bouton");
            check("et annoncée par une fenêtre", waitFor(() -> dialog() != null) && shows(dialog().getWindow().getDecorView(), "ScreenLink 9.9 est disponible"), dialog());

            while (shadowOf(main).getNextStartedActivity() != null) { }
            dialog().getButton(DialogInterface.BUTTON_POSITIVE).performClick();
            shadowOf(Looper.getMainLooper()).idle();
            Intent it = shadowOf(main).getNextStartedActivity();
            check("« Télécharger » ouvre l'application dans le navigateur, sans rien installer",
                    it != null && Intent.ACTION_VIEW.equals(it.getAction()) && (base + "dl/ScreenLink-9.9.apk").equals(it.getDataString()), it);

            button(root, "Version 9.9").performClick();
            check("le bouton la repropose", waitFor(() -> dialog() != null), "pas de fenêtre");
            dialog().getButton(DialogInterface.BUTTON_NEGATIVE).performClick();
            shadowOf(Looper.getMainLooper()).idle();
            check("« Plus tard » : rien ne s'ouvre", shadowOf(main).getNextStartedActivity() == null, "activité ouverte");

            Update.ready = null;
            Update.load(main, now);
            check("la version trouvée est retenue pour le lancement suivant", "9.9".equals(Update.ready), Update.ready);
            Update.load(main, "9.9");
            check("une fois installée, elle n'est plus proposée", Update.ready == null, Update.ready);

            // la version publiée n'est pas plus récente
            tag = "v" + now;
            main.getSharedPreferences("maj", 0).edit().clear().commit();
            Update.ready = null;
            MainActivity again = Robolectric.buildActivity(MainActivity.class).setup().get();
            View r2 = again.getWindow().getDecorView();
            waitFor(() -> button(r2, "⬆  Mise à jour") != null);
            ShadowToast.reset();
            int before = asked;
            button(r2, "Mise à jour").performClick();
            check("à jour : le bouton le dit",
                    waitFor(() -> asked > before && ShadowToast.getTextOfLatestToast() != null && ShadowToast.getTextOfLatestToast().contains("est à jour (version " + now + ")")),
                    ShadowToast.getTextOfLatestToast());

            web.close();
            ShadowToast.reset();
            button(r2, "Mise à jour").performClick();
            check("sans réponse de GitHub : message clair",
                    waitFor(() -> ShadowToast.getTextOfLatestToast() != null && ShadowToast.getTextOfLatestToast().startsWith("GitHub ne répond pas")),
                    ShadowToast.getTextOfLatestToast());
        } finally {
            web.close();
        }
        assertEquals("vérifications en échec", 0, failures);
    }
}
