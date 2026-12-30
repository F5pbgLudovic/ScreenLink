package fr.f5pbg.screenlink;

import android.content.Context;
import android.os.Handler;
import android.os.HandlerThread;
import android.util.Log;

import java.io.File;
import java.io.FileWriter;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;

/**
 * Journal de diagnostic de la commande du PC (chiffres : images, débit, latence, pertes, son).
 * Lisible sans rien faire sur le téléphone :
 * adb shell cat /sdcard/Android/data/fr.f5pbg.screenlink/files/diag.log
 */
final class DiagLog {
    private static final long MAX = 512 * 1024;
    private static File file;
    private static Handler handler;

    static synchronized void init(Context c) {
        if (handler != null) return;
        File dir = c.getExternalFilesDir(null);
        file = new File(dir != null ? dir : c.getFilesDir(), "diag.log");
        HandlerThread t = new HandlerThread("SL-diag");
        t.start();
        handler = new Handler(t.getLooper());
    }

    /** Écrit une ligne (et dans logcat, étiquette « ScreenLinkPC »). */
    static void w(final String line) {
        Log.i("ScreenLinkPC", line);
        final Handler h = handler;
        if (h == null) return;
        final String stamp = new SimpleDateFormat("yyyy-MM-dd HH:mm:ss.SSS", Locale.ROOT).format(new Date());
        h.post(new Runnable() { public void run() {
            try {
                if (file.length() > MAX) {
                    File old = new File(file.getParentFile(), "diag.old.log");
                    old.delete();
                    file.renameTo(old);
                }
                try (FileWriter f = new FileWriter(file, true)) { f.write(stamp + "  " + line + "\n"); }
            } catch (Exception e) { Log.w("ScreenLinkPC", "journal : " + e.getMessage()); }
        } });
    }
}
