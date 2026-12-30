package fr.f5pbg.screenlink;

import android.media.MediaCodec;
import android.media.MediaFormat;
import android.os.Build;
import android.view.Surface;

import java.nio.ByteBuffer;
import java.util.ArrayDeque;
import java.util.Arrays;

/**
 * Décodage H.264 de l'écran du PC vers la surface, avec le moins de retard possible :
 * une image décodée est affichée aussitôt, et un retard qui s'accumule fait repartir d'une image complète.
 */
final class PcVideoDecoder implements Runnable {
    interface Events {
        /** Demander au PC une image complète (démarrage, surface recréée, perte). */
        void needKeyFrame();
        /** Le décodeur renonce : le dire, plutôt que laisser un écran noir. */
        void videoFailed();
    }

    private static final class Frame {
        final byte[] data;
        final int off, len;
        final boolean key;
        final long pts;
        Frame(byte[] d, int o, int l, boolean k, long p) { data = d; off = o; len = l; key = k; pts = p; }
    }

    private final Events events;
    private final Object lock = new Object();
    private final ArrayDeque<Frame> queue = new ArrayDeque<>();
    private Surface surface;
    private byte[] csd;
    private int width, height;
    private boolean reconfigure, quit, skipToKey;
    private boolean released = true;             // le décodeur a lâché la surface
    private final Thread thread;

    volatile int rendered, dropped;
    volatile String name = "";

    PcVideoDecoder(Events events) {
        this.events = events;
        thread = new Thread(this, "SL-video");
        thread.start();
    }

    /** Surface d'affichage ; null quand elle va disparaître (attend que le décodeur l'ait lâchée). */
    void setSurface(Surface s) {
        synchronized (lock) {
            surface = s;
            reconfigure = true;
            lock.notifyAll();
            if (s != null) return;
            long end = System.currentTimeMillis() + 700;
            while (!released && !quit) {
                long wait = end - System.currentTimeMillis();
                if (wait <= 0) break;
                try { lock.wait(wait); } catch (InterruptedException e) { break; }
            }
        }
    }

    /** Nouveau flux (taille, SPS/PPS). */
    void config(int w, int h, byte[] c) {
        synchronized (lock) {
            width = w;
            height = h;
            csd = c;
            queue.clear();
            skipToKey = false;
            reconfigure = true;
            lock.notifyAll();
        }
    }

    void frame(byte[] data, int off, int len, boolean key, long ptsUs) {
        boolean ask = false;
        synchronized (lock) {
            if (queue.size() >= 12) {            // le téléphone ne suit pas : on jette tout et on repart
                dropped += queue.size();
                queue.clear();
                skipToKey = true;
                ask = true;
            }
            if (skipToKey) {
                if (!key) dropped++;
                else skipToKey = false;
            }
            if (!skipToKey) queue.add(new Frame(data, off, len, key, ptsUs));
            lock.notifyAll();
        }
        if (ask) events.needKeyFrame();
    }

    void release() {
        synchronized (lock) {
            quit = true;
            lock.notifyAll();
        }
        try { thread.join(1000); } catch (InterruptedException e) { /* on sort */ }
    }

    // ------------------------------------------------------------------ fil de décodage

    @Override public void run() {
        MediaCodec codec = null;
        MediaCodec.BufferInfo info = new MediaCodec.BufferInfo();
        boolean waitKey = true;
        int inFlight = 0, idle = 0, failures = 0;
        while (true) {
            Frame f = null;
            boolean recreate;
            Surface s;
            byte[] c;
            int w, h;
            synchronized (lock) {
                if (quit) break;
                recreate = reconfigure;
                reconfigure = false;
                if (!recreate) {
                    f = queue.poll();
                    if (f == null && (codec == null || inFlight <= 0)) {
                        try { lock.wait(200); } catch (InterruptedException e) { break; }
                        continue;
                    }
                }
                s = surface;
                c = csd;
                w = width;
                h = height;
            }
            try {
                if (recreate) {
                    codec = close(codec);
                    inFlight = 0;
                    if (s != null && s.isValid() && c != null) {
                        synchronized (lock) { released = false; }
                        codec = create(s, c, w, h);
                        waitKey = true;
                        events.needKeyFrame();
                    }
                    continue;
                }
                if (codec == null) continue;     // pas encore de surface : image ignorée
                if (f != null) {
                    idle = 0;
                    if (waitKey && !f.key) dropped++;
                    else {
                        int in = codec.dequeueInputBuffer(30000);
                        ByteBuffer b = in >= 0 ? codec.getInputBuffer(in) : null;
                        if (b == null || f.len > b.capacity()) {      // décodeur saturé
                            if (in >= 0) codec.queueInputBuffer(in, 0, 0, f.pts, 0);
                            dropped++;
                            waitKey = true;
                            events.needKeyFrame();
                        } else {
                            b.clear();
                            b.put(f.data, f.off, f.len);
                            codec.queueInputBuffer(in, 0, f.len, f.pts, 0);
                            waitKey = false;
                            inFlight++;
                        }
                    }
                }
                int out = codec.dequeueOutputBuffer(info, f == null ? 5000 : 0);
                while (out >= 0 || out == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) {
                    if (out >= 0) {
                        codec.releaseOutputBuffer(out, true);
                        rendered++;
                        idle = 0;
                        failures = 0;
                        if (inFlight > 0) inFlight--;
                    }
                    out = codec.dequeueOutputBuffer(info, 0);
                }
                // certains décodeurs gardent une image d'avance : ne pas tourner en rond pour elle
                if (f == null && ++idle > 40) { inFlight = 0; idle = 0; }
            } catch (Exception e) {
                DiagLog.w("décodeur : " + e);
                codec = close(codec);
                inFlight = 0;
                try { Thread.sleep(300); } catch (InterruptedException ie) { break; }
                // quelques nouveaux essais, puis on attend un nouveau flux ou une nouvelle surface
                if (++failures <= 3) synchronized (lock) { reconfigure = surface != null; }
                else events.videoFailed();
            }
        }
        close(codec);
    }

    private MediaCodec close(MediaCodec codec) {
        if (codec != null) {
            try { codec.stop(); } catch (Exception e) { /* déjà arrêté */ }
            try { codec.release(); } catch (Exception e) { /* déjà libéré */ }
        }
        synchronized (lock) {
            released = true;
            lock.notifyAll();
        }
        return null;
    }

    private MediaCodec create(Surface s, byte[] c, int w, int h) throws Exception {
        byte[] sps = nal(c, 7), pps = nal(c, 8);
        for (int attempt = 0; ; attempt++) {
            MediaCodec codec = MediaCodec.createDecoderByType(MediaFormat.MIMETYPE_VIDEO_AVC);
            try {
                MediaFormat f = MediaFormat.createVideoFormat(MediaFormat.MIMETYPE_VIDEO_AVC, w, h);
                if (sps != null) f.setByteBuffer("csd-0", ByteBuffer.wrap(sps));
                if (pps != null) f.setByteBuffer("csd-1", ByteBuffer.wrap(pps));
                f.setInteger(MediaFormat.KEY_MAX_INPUT_SIZE, Math.max(1 << 20, w * h));
                if (attempt == 0) {              // réglages « faible retard » ; sans eux si le téléphone les refuse
                    f.setInteger(MediaFormat.KEY_PRIORITY, 0);
                    if (Build.VERSION.SDK_INT >= 30) f.setInteger(MediaFormat.KEY_LOW_LATENCY, 1);
                    f.setInteger("vendor.qti-ext-dec-low-latency.enable", 1);     // Qualcomm
                    f.setInteger("vdec-lowlatency", 1);                            // MediaTek
                }
                codec.configure(f, s, null, 0);
                codec.start();
                name = codec.getName();
                DiagLog.w("décodeur " + name + " " + w + "x" + h);
                return codec;
            } catch (Exception e) {
                codec.release();
                if (attempt > 0) throw e;
                DiagLog.w("décodeur sans réglages de faible retard : " + e.getMessage());
            }
        }
    }

    /** Extrait l'unité NAL du type voulu (avec son préfixe), dans un flux Annexe B. */
    static byte[] nal(byte[] d, int type) {
        int start = -1;
        for (int i = 0; i + 3 <= d.length; i++) {
            if (d[i] != 0 || d[i + 1] != 0 || d[i + 2] != 1) continue;
            int prefix = i > 0 && d[i - 1] == 0 ? i - 1 : i;
            if (start >= 0) return Arrays.copyOfRange(d, start, prefix);
            if (i + 3 < d.length && (d[i + 3] & 0x1F) == type) start = prefix;
            i += 2;
        }
        return start >= 0 ? Arrays.copyOfRange(d, start, d.length) : null;
    }
}
