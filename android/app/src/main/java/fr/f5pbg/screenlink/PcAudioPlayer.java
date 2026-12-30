package fr.f5pbg.screenlink;

import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioTrack;
import android.os.Build;

import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.TimeUnit;

/** Joue le son du PC (PCM 16 bits stéréo), sans laisser le retard s'accumuler. */
final class PcAudioPlayer implements Runnable {
    private final ArrayBlockingQueue<byte[]> queue = new ArrayBlockingQueue<>(50);
    private volatile int rate = 48000;
    private volatile boolean quit;
    volatile int underruns, dropped;
    private final Thread thread;

    PcAudioPlayer() {
        thread = new Thread(this, "SL-audio");
        thread.start();
    }

    void config(int sampleRate) {
        if (sampleRate >= 8000 && sampleRate <= 192000) rate = sampleRate;
    }

    void data(byte[] pcm) {
        if (!queue.offer(pcm)) {
            queue.poll();
            queue.offer(pcm);
            dropped++;
        }
    }

    /** Vide ce qui n'est pas encore joué (son coupé, liaison perdue). */
    void flush() { queue.clear(); }

    void release() {
        quit = true;
        thread.interrupt();
        try { thread.join(500); } catch (InterruptedException e) { /* on sort */ }
    }

    @Override public void run() {
        AudioTrack track = null;
        int trackRate = 0;
        try {
            while (!quit) {
                byte[] p = queue.poll(500, TimeUnit.MILLISECONDS);
                if (p == null) continue;
                if (track == null || trackRate != rate) {
                    if (track != null) track.release();
                    trackRate = rate;
                    track = open(trackRate);
                    if (track == null) continue;
                }
                if (queue.size() > 8) {          // plus de 160 ms d'avance : on rattrape
                    while (queue.size() > 3) { queue.poll(); dropped++; }
                }
                if (track.write(p, 0, p.length) < 0) {      // sortie son perdue : on la rouvre au paquet suivant
                    track.release();
                    track = null;
                    continue;
                }
                if (track.getPlayState() != AudioTrack.PLAYSTATE_PLAYING) track.play();
                underruns = track.getUnderrunCount();
            }
        } catch (InterruptedException e) {
            // fin demandée
        } catch (Exception e) {
            DiagLog.w("son : " + e);
        } finally {
            if (track != null) track.release();
        }
    }

    private AudioTrack open(int sampleRate) {
        try {
            AudioAttributes.Builder attrs = new AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MOVIE);
            // jamais recapturé si le téléphone partage en même temps son écran (évite l'écho)
            if (Build.VERSION.SDK_INT >= 29) attrs.setAllowedCapturePolicy(AudioAttributes.ALLOW_CAPTURE_BY_NONE);
            AudioFormat format = new AudioFormat.Builder()
                    .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setSampleRate(sampleRate)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                    .build();
            int min = AudioTrack.getMinBufferSize(sampleRate, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT);
            AudioTrack t = new AudioTrack.Builder()
                    .setAudioAttributes(attrs.build())
                    .setAudioFormat(format)
                    .setTransferMode(AudioTrack.MODE_STREAM)
                    .setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY)
                    .setBufferSizeInBytes(Math.max(min * 2, sampleRate * 4 / 10))
                    .build();
            t.play();
            DiagLog.w("son " + sampleRate + " Hz, tampon " + t.getBufferSizeInFrames() + " échantillons");
            return t;
        } catch (Exception e) {
            DiagLog.w("son impossible : " + e.getMessage());
            return null;
        }
    }
}
