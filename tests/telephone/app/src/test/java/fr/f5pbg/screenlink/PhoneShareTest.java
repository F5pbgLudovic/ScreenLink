package fr.f5pbg.screenlink;

import static org.junit.Assert.assertEquals;
import static org.robolectric.Shadows.shadowOf;

import android.content.Context;
import android.os.PowerManager;

import org.junit.Test;
import org.junit.runner.RunWith;
import org.robolectric.Robolectric;
import org.robolectric.RobolectricTestRunner;
import org.robolectric.annotation.Config;
import org.robolectric.shadows.ShadowPowerManager;

import java.io.DataInputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.security.MessageDigest;
import java.util.function.BooleanSupplier;

/** Le téléphone partagé (sens téléphone → PC) : écran en veille signalé, réveil, « Pas de veille ». */
@RunWith(RobolectricTestRunner.class)
@Config(sdk = 34, qualifiers = "fr-rFR")
public class PhoneShareTest {
    private int failures;
    private DataInputStream in;
    private OutputStream out;

    private void check(String what, boolean ok, Object detail) {
        System.out.println((ok ? "  ok    " : "  ECHEC ") + what + (ok ? "" : "   -> " + detail));
        if (!ok) failures++;
    }

    private static boolean waitFor(BooleanSupplier c) throws InterruptedException {
        for (int i = 0; i < 300 && !c.getAsBoolean(); i++) Thread.sleep(10);
        return c.getAsBoolean();
    }

    private void send(int type, byte... payload) throws Exception {
        ByteBuffer b = ByteBuffer.allocate(5 + payload.length);
        b.put((byte) type).putInt(payload.length).put(payload);
        out.write(b.array());
        out.flush();
    }

    /** Prochain message d'information contenant ce texte (les autres trames sont passées). */
    private String info(String contains) throws Exception {
        for (int i = 0; i < 50; i++) {
            int type = in.readUnsignedByte();
            byte[] p = new byte[in.readInt()];
            in.readFully(p);
            String s = type == Session.INFO ? new String(p, "UTF-8") : "";
            if (s.contains(contains)) return s;
        }
        throw new AssertionError("pas reçu : " + contains);
    }

    @Test public void sleepAndWake() throws Exception {
        CaptureService svc = Robolectric.buildService(CaptureService.class).create().get();
        PowerManager pm = (PowerManager) svc.getSystemService(Context.POWER_SERVICE);
        String pin = svc.pin();
        try (ServerSocket server = new ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"));
             Socket pc = new Socket("127.0.0.1", server.getLocalPort())) {
            pc.setSoTimeout(8000);
            Session session = new Session(svc, server.accept());
            Thread t = new Thread(session, "essai-session");
            t.start();
            in = new DataInputStream(pc.getInputStream());
            out = pc.getOutputStream();
            byte[] hdr = new byte[21];
            in.readFully(hdr);
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            md.update(hdr, 5, 16);
            md.update(pin.getBytes("UTF-8"));
            out.write(md.digest());
            check("connexion acceptée", in.read() == 0, "refus");
            check("à la connexion : écran allumé annoncé", info("name=").contains("awake=1"), "sans awake");

            send(Session.C_PING);
            check("réponse au ping (liaison tenue, son coupé compris)", info("awake=").equals("awake=1\n"), "?");

            shadowOf(pm).setIsInteractive(false);
            session.screenState(false);
            check("écran éteint : annoncé aussitôt", info("awake=").equals("awake=0\n"), "?");
            send(Session.C_PING);
            check("écran éteint : rappelé à chaque ping", info("awake=").equals("awake=0\n"), "?");

            ShadowPowerManager.reset();
            send(Session.C_KEY, (byte) InputService.KEY_WAKE);      // sans service d'accessibilité
            check("réveil demandé par le PC : écran rallumé",
                    waitFor(() -> ShadowPowerManager.getLatestWakeLock() != null && ShadowPowerManager.getLatestWakeLock().isHeld()),
                    ShadowPowerManager.getLatestWakeLock());

            ShadowPowerManager.reset();
            ByteBuffer set = ByteBuffer.allocate(11);
            set.putShort((short) 1280).put((byte) 30).putInt(4000).put((byte) 0).put((byte) 0).put((byte) 0).put((byte) 1);
            send(Session.C_SETTINGS, set.array());
            check("« Pas de veille » : écran gardé allumé",
                    waitFor(() -> ShadowPowerManager.getLatestWakeLock() != null && ShadowPowerManager.getLatestWakeLock().isHeld()),
                    ShadowPowerManager.getLatestWakeLock());
            PowerManager.WakeLock screen = ShadowPowerManager.getLatestWakeLock();

            pc.close();
            t.join(5000);
            check("déconnexion : la veille redevient normale", screen != null && !screen.isHeld() && !t.isAlive(), screen);
        }
        assertEquals("essais en échec", 0, failures);
    }
}
