package fr.f5pbg.screenlink;

import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;

/**
 * Nouvelle version : cherchée sur GitHub, annoncée, téléchargée par le navigateur puis ouverte par l'utilisateur.
 * ScreenLink n'installe rien lui-même : pour cette seule raison, Google Play Protect classe une application « dangereuse ».
 * Android refuse une mise à jour signée par quelqu'un d'autre.
 */
final class Update {
    static String api = "https://api.github.com/repos/F5pbgLudovic/ScreenLink/releases/latest";   // remplacés par les essais
    static String files = "https://github.com/F5pbgLudovic/ScreenLink/releases/download/";
    private static final long PAUSE = 6 * 3600000L;   // entre deux recherches automatiques

    static volatile String ready;                     // version plus récente, ou null
    private static volatile String link;              // son fichier

    interface Done { void done(String message); }     // sur le fil principal

    private static SharedPreferences prefs(Context c) { return c.getSharedPreferences("maj", Context.MODE_PRIVATE); }

    static boolean newer(String a, String b) {
        String[] x = a.split("\\."), y = b.split("\\.");
        for (int i = 0; i < Math.max(x.length, y.length); i++) {
            int p = i < x.length ? number(x[i]) : 0, q = i < y.length ? number(y[i]) : 0;
            if (p != q) return p > q;
        }
        return false;
    }

    private static int number(String s) { try { return Integer.parseInt(s.trim()); } catch (NumberFormatException e) { return 0; } }

    /** Au lancement : la version trouvée la fois précédente, si elle reste à installer. */
    static void load(Context c, String current) {
        SharedPreferences p = prefs(c);
        String v = p.getString("version", ""), u = p.getString("url", "");
        boolean ok = !v.isEmpty() && newer(v, current) && u.startsWith(files);
        ready = ok ? v : null;
        link = ok ? u : null;
    }

    static boolean due(Context c) {
        long last = prefs(c).getLong("vue", 0), now = System.currentTimeMillis();
        return now < last || now - last >= PAUSE;
    }

    static void search(Context c, final String current, final Done done) {
        final Context app = c.getApplicationContext();
        new Thread(() -> {
            String message;
            try { message = look(app, current); }
            catch (Exception e) { message = MainActivity.T("GitHub ne répond pas. Vérifiez l'accès à Internet.", "GitHub does not answer. Check the Internet connection."); }
            final String m = message;
            new Handler(Looper.getMainLooper()).post(() -> done.done(m));
        }, "maj").start();
    }

    private static String look(Context c, String current) throws Exception {
        HttpURLConnection h = (HttpURLConnection) new URL(api).openConnection();
        h.setConnectTimeout(10000);
        h.setReadTimeout(20000);
        h.setRequestProperty("User-Agent", "ScreenLink/" + current);
        h.setRequestProperty("Accept", "application/vnd.github+json");
        int code = h.getResponseCode();
        if (code == 404) return MainActivity.T("Aucune version n'est publiée.", "No version is published.");
        if (code != 200) throw new Exception("HTTP " + code);
        ByteArrayOutputStream o = new ByteArrayOutputStream();
        byte[] b = new byte[65536];
        try (InputStream in = h.getInputStream()) {
            for (int n; o.size() < 2000000 && (n = in.read(b)) > 0; ) o.write(b, 0, n);
        }
        JSONObject j = new JSONObject(o.toString("UTF-8"));
        String v = j.getString("tag_name").replaceFirst("^[vV]", ""), u = "";
        SharedPreferences.Editor e = prefs(c).edit().putLong("vue", System.currentTimeMillis());
        if (newer(v, current)) {
            JSONArray a = j.getJSONArray("assets");
            for (int k = 0; k < a.length(); k++) {
                String name = a.getJSONObject(k).optString("name");
                if (name.startsWith("ScreenLink") && name.endsWith(".apk")) u = a.getJSONObject(k).optString("browser_download_url");
            }
        }
        if (!u.startsWith(files)) {
            ready = null;
            link = null;
            e.remove("version").remove("url").apply();
            return newer(v, current)
                    ? MainActivity.T("La version " + v + " existe, mais sans application pour le téléphone.", "Version " + v + " exists, but without a phone application.")
                    : MainActivity.T("ScreenLink est à jour (version " + current + ").", "ScreenLink is up to date (version " + current + ").");
        }
        link = u;
        ready = v;
        e.putString("version", v).putString("url", u).apply();
        return MainActivity.T("Version " + v + " disponible", "Version " + v + " available");
    }

    /** Le navigateur télécharge le fichier ; l'utilisateur l'ouvre ensuite pour l'installer. */
    static Intent download() { return new Intent(Intent.ACTION_VIEW, Uri.parse(link)); }
}
