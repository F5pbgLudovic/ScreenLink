package fr.f5pbg.screenlink.pc;

import java.io.BufferedInputStream;
import java.io.DataInputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.security.MessageDigest;
import java.util.ArrayDeque;

/**
 * Liaison avec ScreenLinkPC (le téléphone voit et commande le PC).
 * Java pur, sans Android : le même code est essayé sur le PC (dossier tests).
 * Trames [type:1][longueur:4][données].
 */
public final class PcClient {
    public static final int PORT = 27184;
    // PC -> téléphone
    static final int V_CONFIG = 1, V_FRAME = 2, A_CONFIG = 3, A_DATA = 4, INFO = 5, CUR_SHAPE = 6, CUR_POS = 7, CLIP = 8, PONG = 9;
    // téléphone -> PC
    static final int SETTINGS = 20, MOUSE = 21, WHEEL = 22, KEY = 23, TEXT = 24, KEYFRAME = 25, PING = 26, CLIP_SET = 27, CLIP_GET = 28,
            COMMAND = 29, HELLO = 30;
    public static final int MOVE = 0, DOWN = 1, UP = 2, CLICK = 3;
    public static final int LEFT = 1, RIGHT = 2, MIDDLE = 3;
    public static final int MOD_CTRL = 1, MOD_ALT = 2, MOD_SHIFT = 4, MOD_WIN = 8;
    public static final int CMD_LOCK = 1;

    /** Raisons de refus. */
    public static final int REFUSED_PIN = 1, REFUSED_BUSY = 2, REFUSED_LOCKED = 3, NOT_SCREENLINK = 4;

    public static final class Refused extends IOException {
        private static final long serialVersionUID = 1L;
        public final int code;
        Refused(int code) { super("refus " + code); this.code = code; }
    }

    /** Tout ce que le PC envoie ; appelé depuis le fil de réception. */
    public interface Listener {
        void onVideoConfig(int w, int h, byte[] csd);
        void onVideoFrame(byte[] data, int off, int len, boolean key, long ptsUs);
        void onAudioConfig(int rate, int channels);
        void onAudio(byte[] pcm);
        void onInfo(String key, String value);
        void onCursorShape(int w, int h, int hotX, int hotY, int[] argb);
        /** state : 0 absent de cet écran, 1 à dessiner par le téléphone, 2 déjà visible dans l'image. */
        void onCursorPos(float x, float y, int state);
        void onClipboard(String text);
        void onLatency(int ms);
        /** error vaut null si c'est nous qui avons fermé. */
        void onClosed(String error);
    }

    private final Socket socket = new Socket();
    private DataInputStream in;
    private OutputStream out;
    private final ArrayDeque<byte[]> queue = new ArrayDeque<>();
    private volatile boolean closed;
    private volatile String failure;            // panne constatée à l'envoi (sinon la réception croirait à une fermeture voulue)
    private volatile int lastRtt = 0xFFFF;
    private volatile long lastRx = System.nanoTime();   // dernière trame reçue du PC
    private Thread reader, writer;

    /** Ouvre la connexion et s'identifie ; à appeler hors du fil de l'interface. */
    public void connect(String host, int port, String pin, int timeoutMs) throws IOException {
        try {
            socket.connect(new InetSocketAddress(host, port), timeoutMs);
            socket.setTcpNoDelay(true);
            socket.setSoTimeout(6000);
            in = new DataInputStream(new BufferedInputStream(socket.getInputStream(), 1 << 16));
            out = socket.getOutputStream();
            byte[] hdr = new byte[21];
            in.readFully(hdr);
            if (hdr[0] != 'S' || hdr[1] != 'L' || hdr[2] != 'P' || hdr[3] != 'C') throw new Refused(NOT_SCREENLINK);
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            md.update(hdr, 5, 16);
            md.update(pin.getBytes("UTF-8"));
            out.write(md.digest());
            out.flush();
            int r = in.read();
            if (r != 0) throw new Refused(r >= 1 && r <= 3 ? r : NOT_SCREENLINK);
            socket.setSoTimeout(8000);
            lastRx = System.nanoTime();
        } catch (IOException e) {
            close();
            throw e;
        } catch (Exception e) {
            close();
            throw new IOException(e.toString());
        }
    }

    public void start(final Listener l) {
        reader = new Thread(new Runnable() { public void run() { readLoop(l); } }, "SL-pc-read");
        writer = new Thread(new Runnable() { public void run() { writeLoop(); } }, "SL-pc-write");
        reader.start();
        writer.start();
    }

    public boolean isClosed() { return closed; }

    /** Temps sans rien recevoir du PC ; il répond toutes les 2 s tant que la liaison tient. */
    public long silenceMs() { return (System.nanoTime() - lastRx) / 1000000L; }

    public void close() {
        closed = true;
        try { socket.close(); } catch (IOException e) { /* déjà fermé */ }
        synchronized (queue) { queue.notifyAll(); }
    }

    // ------------------------------------------------------------------ réception

    private void readLoop(Listener l) {
        String error = null;
        try {
            while (!closed) {
                int type = in.readUnsignedByte();
                int len = in.readInt();
                if (len < 0 || len > (32 << 20)) throw new IOException("trame invalide");
                byte[] p = new byte[len];
                in.readFully(p);
                lastRx = System.nanoTime();
                dispatch(type, p, l);
            }
        } catch (Exception e) {
            if (!closed) error = describe(e);
        }
        close();
        l.onClosed(error != null ? error : failure);
    }

    private void dispatch(int type, byte[] p, Listener l) throws IOException {
        ByteBuffer b = ByteBuffer.wrap(p);
        switch (type) {
            case V_CONFIG: {
                int w = b.getShort() & 0xFFFF, h = b.getShort() & 0xFFFF;
                byte[] csd = new byte[b.remaining()];
                b.get(csd);
                l.onVideoConfig(w, h, csd);
                break;
            }
            case V_FRAME:
                if (p.length > 9) {
                    long pts = b.getLong();
                    l.onVideoFrame(p, 9, p.length - 9, p[8] != 0, pts);
                }
                break;
            case A_CONFIG:
                l.onAudioConfig(b.getInt(), b.get() & 0xFF);
                break;
            case A_DATA:
                l.onAudio(p);
                break;
            case INFO:
                for (String line : new String(p, "UTF-8").split("\n")) {
                    int i = line.indexOf('=');
                    if (i > 0) l.onInfo(line.substring(0, i), line.substring(i + 1));
                }
                break;
            case CUR_SHAPE: {
                int w = b.getShort() & 0xFFFF, h = b.getShort() & 0xFFFF, hx = b.getShort() & 0xFFFF, hy = b.getShort() & 0xFFFF;
                if (w <= 0 || h <= 0 || w > 256 || h > 256 || b.remaining() < w * h * 4) break;
                int[] argb = new int[w * h];
                for (int i = 0; i < argb.length; i++) argb[i] = b.getInt();
                l.onCursorShape(w, h, hx, hy, argb);
                break;
            }
            case CUR_POS:
                l.onCursorPos(b.getFloat(), b.getFloat(), b.get());
                break;
            case CLIP:
                l.onClipboard(new String(p, "UTF-8"));
                break;
            case PONG:
                if (p.length >= 8) {
                    int ms = (int) Math.min(65534, (System.nanoTime() - b.getLong()) / 1000000L);
                    lastRtt = ms;
                    l.onLatency(ms);
                }
                break;
            default:
                break;
        }
    }

    // ------------------------------------------------------------------ envoi

    private void writeLoop() {
        long nextPing = 0;
        try {
            while (!closed) {
                byte[] pkt;
                long now = System.nanoTime();
                if (now >= nextPing) {
                    nextPing = now + 2000000000L;
                    ByteBuffer b = ByteBuffer.allocate(10);
                    b.putLong(System.nanoTime()).putShort((short) lastRtt);
                    pkt = frame(PING, b.array());
                } else {
                    synchronized (queue) {
                        pkt = queue.pollFirst();
                        if (pkt == null) {
                            queue.wait(Math.max(1, (nextPing - now) / 1000000L));
                            continue;
                        }
                    }
                }
                out.write(pkt);
                out.flush();
            }
        } catch (Exception e) {
            if (!closed) failure = describe(e);
            close();
        }
    }

    private static String describe(Exception e) { return e.getMessage() == null ? e.getClass().getSimpleName() : e.getMessage(); }

    private static byte[] frame(int type, byte[] payload) {
        ByteBuffer b = ByteBuffer.allocate(5 + payload.length);
        b.put((byte) type).putInt(payload.length).put(payload);
        return b.array();
    }

    private void send(int type, byte[] payload) {
        if (closed) return;
        byte[] pkt = frame(type, payload);
        synchronized (queue) {
            // les déplacements successifs non encore partis sont remplacés par le dernier (pas de retard qui s'accumule)
            if (type == MOUSE && payload[0] == MOVE) {
                byte[] last = queue.peekLast();
                if (last != null && last[0] == MOUSE && last[5] == MOVE) queue.pollLast();
            }
            if (queue.size() < 500) queue.addLast(pkt);
            queue.notifyAll();
        }
    }

    public void hello(String name) { send(HELLO, utf8(name)); }

    /** screen = numéro de l'écran à voir (255 : écran principal). */
    public void settings(int maxSize, int fps, int kbps, boolean audio, int screen) {
        ByteBuffer b = ByteBuffer.allocate(10);
        b.putShort((short) maxSize).put((byte) fps).putInt(kbps).put((byte) (audio ? 1 : 0)).put((byte) screen).put((byte) 0);
        send(SETTINGS, b.array());
    }

    public void mouse(int action, int button, float x, float y) {
        ByteBuffer b = ByteBuffer.allocate(10);
        b.put((byte) action).put((byte) button).putFloat(x).putFloat(y);
        send(MOUSE, b.array());
    }

    /** Molette : 120 = un cran ; x négatif = à la position actuelle du curseur. */
    public void wheel(float x, float y, int dx, int dy) {
        ByteBuffer b = ByteBuffer.allocate(12);
        b.putFloat(x).putFloat(y).putShort((short) dx).putShort((short) dy);
        send(WHEEL, b.array());
    }

    /** Touche Windows (code virtuel) avec modificateurs MOD_*. */
    public void key(int vk, int mods) {
        ByteBuffer b = ByteBuffer.allocate(4);
        b.putShort((short) vk).put((byte) 0).put((byte) mods);
        send(KEY, b.array());
    }

    /** Appui ou relâchement seul (clavier branché sur le téléphone) ; le PC relâche tout à la déconnexion. */
    public void keyState(int vk, boolean down) {
        ByteBuffer b = ByteBuffer.allocate(4);
        b.putShort((short) vk).put((byte) (down ? 1 : 2)).put((byte) 0);
        send(KEY, b.array());
    }

    public void text(String s, int mods) {
        byte[] t = utf8(s);
        ByteBuffer b = ByteBuffer.allocate(1 + t.length);
        b.put((byte) mods).put(t);
        send(TEXT, b.array());
    }

    public void requestKeyFrame() { send(KEYFRAME, new byte[0]); }

    public void clipboardSet(String s, boolean paste) {
        byte[] t = utf8(s.length() > 200000 ? s.substring(0, 200000) : s);
        ByteBuffer b = ByteBuffer.allocate(1 + t.length);
        b.put((byte) (paste ? 1 : 0)).put(t);
        send(CLIP_SET, b.array());
    }

    public void clipboardGet() { send(CLIP_GET, new byte[0]); }

    public void command(int c) { send(COMMAND, new byte[]{(byte) c}); }

    private static byte[] utf8(String s) {
        try { return s.getBytes("UTF-8"); } catch (java.io.UnsupportedEncodingException e) { return new byte[0]; }
    }
}
