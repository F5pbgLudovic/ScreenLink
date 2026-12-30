import fr.f5pbg.screenlink.pc.Discovery;
import fr.f5pbg.screenlink.pc.PcClient;

import java.awt.image.BufferedImage;
import java.io.DataOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.util.LinkedHashMap;
import java.util.Map;
import javax.imageio.ImageIO;

/**
 * Essai de la liaison avec un serveur ScreenLinkPC (même code Java que l'application Android).
 * Arguments : hôte port code dossier_sortie [secondes] [écran] [commandes]
 */
public class PcLinkTest {
    static final Map<String, String> infos = new LinkedHashMap<>();
    static volatile int frames, keys, configs, audioBytes, audioRate, rtt = -1, cursorMoves, shapes;
    static volatile long bytes;
    static volatile String clip, closedWhy;
    static DataOutputStream video;
    static long firstFrameAt, start;
    static String outDir;

    public static void main(String[] args) throws Exception {
        String host = args[0];
        int port = Integer.parseInt(args[1]);
        String pin = args[2];
        outDir = args[3];
        int seconds = args.length > 4 ? Integer.parseInt(args[4]) : 6;
        int screen = args.length > 5 ? Integer.parseInt(args[5]) : 255;
        boolean commands = args.length > 6 && args[6].equals("commandes");
        new File(outDir).mkdirs();

        for (Discovery.Found f : Discovery.scan(1200)) System.out.println("découvert : " + f.name + " " + f.host + ":" + f.port);

        video = new DataOutputStream(new FileOutputStream(new File(outDir, "video.bin")));
        final PcClient c = new PcClient();
        try {
            c.connect(host, port, pin, 4000);
        } catch (PcClient.Refused r) {
            System.out.println("REFUS " + r.code);
            System.exit(2);
        }
        System.out.println("connecté");
        start = System.currentTimeMillis();
        c.start(new PcClient.Listener() {
            public void onVideoConfig(int w, int h, byte[] csd) {
                configs++;
                System.out.println("config " + w + "x" + h + " (" + csd.length + " o)");
                write(csd, 0, csd.length);
            }
            public void onVideoFrame(byte[] d, int off, int len, boolean key, long pts) {
                if (frames++ == 0) firstFrameAt = System.currentTimeMillis() - start;
                if (key) keys++;
                bytes += len;
                write(d, off, len);
            }
            public void onAudioConfig(int rate, int ch) { audioRate = rate; System.out.println("son " + rate + " Hz " + ch + " voies"); }
            public void onAudio(byte[] pcm) { audioBytes += pcm.length; }
            public void onInfo(String k, String v) { infos.put(k, v); System.out.println("info " + k + "=" + v); }
            public void onCursorShape(int w, int h, int hx, int hy, int[] argb) {
                shapes++;
                try {
                    BufferedImage img = new BufferedImage(w, h, BufferedImage.TYPE_INT_ARGB);
                    img.setRGB(0, 0, w, h, argb, 0, w);
                    ImageIO.write(img, "png", new File(outDir, "curseur.png"));
                } catch (Exception e) { System.out.println(e); }
                System.out.println("curseur " + w + "x" + h + " point " + hx + "," + hy);
            }
            public void onCursorPos(float x, float y, int state) { cursorMoves++; if (cursorMoves < 4) System.out.println("souris " + x + "," + y + " état " + state); }
            public void onClipboard(String t) { clip = t; System.out.println("presse-papiers reçu : " + t.length() + " caractères"); }
            public void onLatency(int ms) { rtt = ms; }
            public void onClosed(String e) { closedWhy = e == null ? "(fermé par nous)" : e; }
        });
        c.hello("Essai JVM");
        c.settings(1920, 30, 8000, true, screen);
        if (commands) {
            Thread.sleep(1500);
            c.mouse(PcClient.MOVE, 0, 0.5f, 0.5f);
            c.mouse(PcClient.CLICK, PcClient.LEFT, 0.25f, 0.75f);
            c.mouse(PcClient.DOWN, PcClient.LEFT, 0.1f, 0.1f);      // jamais relâché : le PC doit le faire à la coupure
            c.wheel(-1, -1, 0, -240);
            c.key(0x43, PcClient.MOD_CTRL);
            c.text("héllo €", 0);
            c.clipboardSet("bonjour", false);
            c.clipboardGet();
            c.command(PcClient.CMD_LOCK);
            c.requestKeyFrame();
        }
        Thread.sleep(seconds * 1000L);
        c.close();
        Thread.sleep(500);
        video.close();
        System.out.println("images " + frames + " dont " + keys + " clés, première après " + firstFrameAt + " ms, "
                + (bytes / 1024) + " Ko, son " + (audioBytes / 1024) + " Ko, latence " + rtt + " ms, curseur " + cursorMoves + " positions / " + shapes + " formes");
        System.out.println("fin : " + closedWhy);
        System.exit(0);
    }

    static synchronized void write(byte[] d, int off, int len) {
        try { video.writeInt(len); video.write(d, off, len); } catch (Exception e) { System.out.println(e); }
    }
}
