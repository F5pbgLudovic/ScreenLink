package fr.f5pbg.screenlink;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.RectF;
import android.text.Layout;
import android.text.StaticLayout;
import android.text.TextPaint;
import android.view.View;

/**
 * Au-dessus de l'image du PC : la souris du PC, les messages et les chiffres de diagnostic ;
 * sans liaison, un écran neutre qui cache la dernière image reçue.
 */
final class PcOverlayView extends View {
    private final Paint bitmapPaint = new Paint(Paint.FILTER_BITMAP_FLAG);
    private final Paint box = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final TextPaint bannerPaint = new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final TextPaint statsPaint = new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final TextPaint titlePaint = new TextPaint(Paint.ANTI_ALIAS_FLAG);
    private final float density;
    private final RectF rect = new RectF();

    private Bitmap cursor;
    private float cx, cy, cursorScale;
    private String banner, stats;
    private String cover;                    // null : image visible ; "" : écran neutre sans titre
    private StaticLayout bannerLayout, titleLayout;
    int bottomInset;                        // clavier et barre de touches

    PcOverlayView(Context c) {
        super(c);
        density = c.getResources().getDisplayMetrics().density;
        bannerPaint.setColor(Color.WHITE);
        bannerPaint.setTextSize(15 * density);
        statsPaint.setColor(Color.rgb(140, 255, 160));
        statsPaint.setTextSize(11 * density);
        titlePaint.setColor(Color.WHITE);
        titlePaint.setTextSize(22 * density);
        titlePaint.setFakeBoldText(true);
        box.setColor(Color.argb(190, 15, 20, 30));
    }

    /** bmp = null : pas de souris à dessiner. */
    void setCursor(Bitmap bmp, float x, float y, float scale) {
        if (bmp == null && cursor == null) return;
        cursor = bmp;
        cx = x;
        cy = y;
        cursorScale = scale;
        invalidate();
    }

    void setBanner(String s) {
        if (s == null ? banner == null : s.equals(banner)) return;
        banner = s;
        bannerLayout = null;
        invalidate();
    }

    /** Écran neutre avec ce titre à la place de l'image ; null : l'image revient. */
    void setCover(String title) {
        if (title == null ? cover == null : title.equals(cover)) return;
        cover = title;
        titleLayout = null;
        invalidate();
    }

    void setStats(String s) {
        stats = s;
        invalidate();
    }

    @Override protected void onSizeChanged(int w, int h, int ow, int oh) { bannerLayout = null; titleLayout = null; }

    private StaticLayout centered(String text, TextPaint paint) {
        int width = (int) Math.min(getWidth() - 40 * density, 420 * density);
        return StaticLayout.Builder.obtain(text, 0, text.length(), paint, Math.max(1, width))
                .setAlignment(Layout.Alignment.ALIGN_CENTER).build();
    }

    private void draw(Canvas canvas, StaticLayout l, float y) {
        canvas.save();
        canvas.translate((getWidth() - l.getWidth()) / 2f, y);
        l.draw(canvas);
        canvas.restore();
    }

    @Override protected void onDraw(Canvas canvas) {
        if (cover != null) canvas.drawColor(Color.rgb(16, 20, 28));
        else if (cursor != null) {
            rect.set(cx, cy, cx + cursor.getWidth() * cursorScale, cy + cursor.getHeight() * cursorScale);
            canvas.drawBitmap(cursor, null, rect, bitmapPaint);
        }
        float pad = 10 * density;
        if (getWidth() > 0) {
            boolean titled = cover != null && !cover.isEmpty();
            if (titled && titleLayout == null) titleLayout = centered(cover, titlePaint);
            if (banner != null && bannerLayout == null) bannerLayout = centered(banner, bannerPaint);
            float th = titled ? titleLayout.getHeight() : 0, bh = banner != null ? bannerLayout.getHeight() : 0;
            float gap = titled && banner != null ? 24 * density : 0;
            float y = Math.max(56 * density, (getHeight() - bottomInset - th - gap - bh) / 2);
            if (titled) draw(canvas, titleLayout, y);
            if (banner != null) {
                float top = y + th + gap, x = (getWidth() - bannerLayout.getWidth()) / 2f;
                rect.set(x - pad, top - pad, x + bannerLayout.getWidth() + pad, top + bh + pad);
                canvas.drawRoundRect(rect, pad, pad, box);
                draw(canvas, bannerLayout, top);
            }
        }
        if (stats != null && cover == null) {
            String[] lines = stats.split("\n");
            float lh = statsPaint.getTextSize() * 1.35f, wmax = 0;
            for (String l : lines) wmax = Math.max(wmax, statsPaint.measureText(l));
            float x = pad, y = getHeight() - bottomInset - pad - lh * lines.length;
            rect.set(x - pad / 2, y - pad / 2, x + wmax + pad / 2, y + lh * lines.length + pad / 4);
            canvas.drawRoundRect(rect, pad / 2, pad / 2, box);
            for (int i = 0; i < lines.length; i++) canvas.drawText(lines[i], x, y + lh * i + statsPaint.getTextSize(), statsPaint);
        }
    }
}
