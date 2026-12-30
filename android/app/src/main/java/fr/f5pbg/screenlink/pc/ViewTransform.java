package fr.f5pbg.screenlink.pc;

/**
 * Zoom et déplacement de l'image du PC sur l'écran du téléphone. Java pur.
 * point écran = point image x scale + (tx, ty)
 */
public final class ViewTransform {
    public float contentW = 1, contentH = 1;     // taille de l'image du PC (pixels)
    public float viewW = 1, viewH = 1;           // taille de la vue du téléphone
    public float insetBottom;                    // hauteur cachée en bas (clavier)
    public float scale = 1, tx, ty;
    private boolean fitted = true;               // l'utilisateur n'a pas zoomé : on suit la taille de la vue

    public void setContent(float w, float h) {
        if (w == contentW && h == contentH) return;
        boolean wasFitted = fitted || contentW <= 1;
        float cx = (viewW / 2 - tx) / (scale * contentW), cy = (visibleH() / 2 - ty) / (scale * contentH);
        float zoom = scale / fitScale();
        contentW = w;
        contentH = h;
        if (wasFitted) fit();
        else {
            scale = clampScale(fitScale() * zoom);
            tx = viewW / 2 - cx * contentW * scale;
            ty = visibleH() / 2 - cy * contentH * scale;
            clamp();
        }
    }

    public void setView(float w, float h) {
        if (w == viewW && h == viewH) return;
        float cx = (viewW / 2 - tx) / scale, cy = (visibleH() / 2 - ty) / scale;
        float zoom = scale / fitScale();
        viewW = Math.max(1, w);
        viewH = Math.max(1, h);
        if (fitted) fit();
        else {
            scale = clampScale(fitScale() * zoom);
            tx = viewW / 2 - cx * scale;
            ty = visibleH() / 2 - cy * scale;
            clamp();
        }
    }

    public void setInsetBottom(float px) {
        if (px == insetBottom) return;
        insetBottom = Math.max(0, px);
        if (fitted) fit(); else clamp();
    }

    public float visibleH() { return Math.max(1, viewH - insetBottom); }

    /** Échelle qui montre tout l'écran du PC. */
    public float fitScale() { return Math.min(viewW / contentW, visibleH() / contentH); }

    public float maxScale() { return Math.max(fitScale() * 8, 3f); }

    private float clampScale(float s) { return Math.max(fitScale(), Math.min(maxScale(), s)); }

    public void fit() {
        fitted = true;
        scale = fitScale();
        clamp();
    }

    public boolean isZoomed() { return scale > fitScale() * 1.01f; }

    /** Zoom autour du point (fx, fy) de l'écran : ce qui est sous les doigts y reste. */
    public void zoom(float factor, float fx, float fy) {
        float s = clampScale(scale * factor);
        float k = s / scale;
        tx = fx - (fx - tx) * k;
        ty = fy - (fy - ty) * k;
        scale = s;
        fitted = s <= fitScale() * 1.001f;
        clamp();
    }

    /** Zoom automatique (clavier ouvert) : l'image reste « ajustée » et le redeviendra à sa fermeture. */
    public void zoomTemporary(float factor, float fx, float fy) {
        boolean was = fitted;
        zoom(factor, fx, fy);
        fitted = was;
    }

    public void pan(float dx, float dy) {
        tx += dx;
        ty += dy;
        clamp();
    }

    /** L'image reste centrée si elle est plus petite que l'écran, sinon elle en touche toujours les bords. */
    public void clamp() {
        float w = contentW * scale, h = contentH * scale, vh = visibleH();
        if (w <= viewW) tx = (viewW - w) / 2;
        else tx = Math.max(viewW - w, Math.min(0, tx));
        if (h <= vh) ty = (vh - h) / 2;
        else ty = Math.max(vh - h, Math.min(0, ty));
    }

    /** Fait en sorte que le point (nx, ny) de l'image (0 à 1) soit visible, avec une marge. */
    public void reveal(float nx, float ny, float margin) {
        float x = screenX(nx), y = screenY(ny);
        float mx = Math.min(margin, viewW / 3), my = Math.min(margin, visibleH() / 3);
        float dx = 0, dy = 0;
        if (x < mx) dx = mx - x; else if (x > viewW - mx) dx = viewW - mx - x;
        if (y < my) dy = my - y; else if (y > visibleH() - my) dy = visibleH() - my - y;
        if (dx != 0 || dy != 0) pan(dx, dy);
    }

    public float screenX(float nx) { return nx * contentW * scale + tx; }
    public float screenY(float ny) { return ny * contentH * scale + ty; }

    /** Position dans l'image, de 0 à 1 (ramenée dans l'image). */
    public float normX(float sx) { return Math.max(0, Math.min(1, (sx - tx) / (contentW * scale))); }
    public float normY(float sy) { return Math.max(0, Math.min(1, (sy - ty) / (contentH * scale))); }
}
