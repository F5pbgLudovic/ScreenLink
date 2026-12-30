package fr.f5pbg.screenlink.pc;

/**
 * Gestes sur l'écran du téléphone -> actions sur le PC. Java pur (essayé sur PC, dossier tests).
 * Coordonnées : pixels de la vue du téléphone.
 *
 * Mode tactile : toucher = clic là où l'on touche ; appui long = clic droit (ou glisser pour sélectionner) ;
 * un doigt qui glisse = défilement, ou déplacement de l'image quand elle est agrandie ; pincer = zoom ;
 * toucher à deux doigts = clic droit ; deux doigts qui glissent sur une image agrandie = défilement.
 * Mode pavé tactile : un doigt déplace le curseur ; toucher = clic ; toucher puis glisser = glisser-déposer ;
 * deux doigts qui glissent = défilement ; pincer = zoom.
 */
public final class GestureEngine {
    public static final int DIRECT = 0, TRACKPAD = 1;

    public interface Out {
        void pointAt(float x, float y);       // le curseur du PC va sous ce point de l'écran
        void moveBy(float dx, float dy);      // pavé tactile : déplacement relatif (accélération incluse)
        void click(int button);               // à l'endroit du curseur
        void button(int button, boolean down);
        void scroll(float dx, float dy);      // déplacement des doigts
        void zoom(float factor, float fx, float fy);
        void pan(float dx, float dy);
        boolean zoomed();                     // l'image est agrandie : en tactile, un doigt la déplace
        void haptic();
    }

    private static final int IDLE = 0, PRESSED = 1, LONG = 2, DRAG = 3, SCROLL = 4, TRACK = 5, TWO = 6, WAIT_UP = 7, PAN = 8;
    private static final int UNDECIDED = 0, PINCH = 1, PAN2 = 2;
    public static final long LONG_MS = 450, DOUBLE_MS = 300, TAP_RELEASE_MS = 180, TWO_TAP_MS = 350;

    private final Out out;
    private final float density, slop, holdSlop, tapSlop, pinchSlop;
    public int mode = DIRECT;

    private int state = IDLE;
    private int id1 = -1, id2 = -1;
    private float x1, y1, x2, y2;
    private float startX, startY, lastX, lastY;
    private long startT, lastMoveT;
    private long longAt = -1, releaseAt = -1;
    private boolean tapDrag;                  // pavé : second contact juste après un toucher, bouton resté enfoncé
    private long lastTapT = -100000;
    private float lastTapX, lastTapY;
    private float d0, cx0, cy0, pd, pcx, pcy;
    private long twoT;
    private int twoKind;
    private boolean twoMoved, twoTap;
    private boolean twoZoomed;                // tactile : les deux doigts se sont posés sur une image agrandie

    public GestureEngine(Out out, float density) {
        this.out = out;
        this.density = density;
        slop = 10 * density;
        // après un appui long, seul un départ franc devient un glisser : un doigt qui roule en se levant reste un clic droit
        holdSlop = 22 * density;
        tapSlop = 28 * density;
        pinchSlop = 24 * density;
    }

    public void down(int id, float x, float y, long t) {
        tick(t);
        if (state == IDLE) {
            id1 = id; id2 = -1;
            x1 = startX = lastX = x;
            y1 = startY = lastY = y;
            startT = lastMoveT = t;
            state = PRESSED;
            longAt = t + LONG_MS;
            tapDrag = false;
            if (mode == TRACKPAD && releaseAt >= 0) { tapDrag = true; releaseAt = -1; }
        } else if (id2 < 0 && (state == PRESSED || state == LONG || state == SCROLL || state == PAN || state == TRACK)) {
            if (tapDrag) { out.button(PcClient.LEFT, false); tapDrag = false; }
            twoTap = state == PRESSED && t - startT < 250;
            id2 = id; x2 = x; y2 = y;
            longAt = -1;
            d0 = pd = dist(x1 - x2, y1 - y2);
            cx0 = pcx = (x1 + x2) / 2;
            cy0 = pcy = (y1 + y2) / 2;
            twoT = t;
            twoKind = UNDECIDED;
            twoMoved = false;
            twoZoomed = mode == DIRECT && out.zoomed();
            state = TWO;
        }
    }

    /** Nouvelle position d'un doigt ; appeler frame() quand tous les doigts sont à jour. */
    public void move(int id, float x, float y) {
        if (id == id1) { x1 = x; y1 = y; }
        else if (id == id2) { x2 = x; y2 = y; }
    }

    public void frame(long t) {
        tick(t);
        switch (state) {
            case PRESSED:
                if (dist(x1 - startX, y1 - startY) > slop) {
                    longAt = -1;
                    if (mode == DIRECT && out.zoomed()) {
                        state = PAN;                       // image agrandie : le doigt la fait glisser sur le téléphone
                        out.pan(x1 - startX, y1 - startY);
                    } else if (mode == DIRECT) {
                        state = SCROLL;
                        out.pointAt(startX, startY);
                        out.scroll(x1 - startX, y1 - startY);
                    } else {
                        state = tapDrag ? DRAG : TRACK;
                        accelerate(x1 - startX, y1 - startY, t - startT);
                    }
                }
                break;
            case SCROLL:
                if (x1 != lastX || y1 != lastY) out.scroll(x1 - lastX, y1 - lastY);
                break;
            case PAN:
                if (x1 != lastX || y1 != lastY) out.pan(x1 - lastX, y1 - lastY);
                break;
            case TRACK:
                if (x1 != lastX || y1 != lastY) accelerate(x1 - lastX, y1 - lastY, t - lastMoveT);
                break;
            case DRAG:
                if (x1 != lastX || y1 != lastY) {
                    if (mode == DIRECT) out.pointAt(x1, y1);
                    else accelerate(x1 - lastX, y1 - lastY, t - lastMoveT);
                }
                break;
            case LONG:
                if (dist(x1 - startX, y1 - startY) > holdSlop) {
                    state = DRAG;
                    if (!tapDrag) out.button(PcClient.LEFT, true);
                    if (mode == DIRECT) out.pointAt(x1, y1);
                    else accelerate(x1 - startX, y1 - startY, t - lastMoveT);
                }
                break;
            case TWO:
                two();
                break;
            default:
                break;
        }
        lastX = x1;
        lastY = y1;
        lastMoveT = t;
    }

    private void two() {
        float cx = (x1 + x2) / 2, cy = (y1 + y2) / 2, d = dist(x1 - x2, y1 - y2);
        float travel = dist(cx - cx0, cy - cy0), spread = Math.abs(d - d0);
        if (travel > slop || spread > slop) twoMoved = true;
        float factor = pd > 1 && d > 1 ? d / pd : 1;
        if (mode == DIRECT && !twoZoomed) {
            if (twoMoved) { out.zoom(factor, cx, cy); out.pan(cx - pcx, cy - pcy); }
        } else {
            if (twoKind == UNDECIDED) {
                if (spread > pinchSlop) twoKind = PINCH;
                // deux doigts qui glissent ensemble : leur écart ne change presque pas
                // (un pincement avec un doigt immobile change l'écart plus vite qu'il ne déplace le milieu)
                else if (travel > slop && spread < travel) {
                    twoKind = PAN2;
                    if (mode == DIRECT) out.pointAt(cx0, cy0);       // la molette agit là où sont les doigts
                }
            }
            if (twoKind == PINCH) { out.zoom(factor, cx, cy); out.pan(cx - pcx, cy - pcy); }
            else if (twoKind == PAN2) out.scroll(cx - pcx, cy - pcy);
        }
        pd = d;
        pcx = cx;
        pcy = cy;
    }

    public void up(int id, float x, float y, long t) {
        move(id, x, y);
        tick(t);
        if (state == TWO) {
            if (id != id1 && id != id2) return;
            if (twoMoved || t - twoT > TWO_TAP_MS) twoTap = false;
            if (id == id1) { id1 = id2; x1 = x2; y1 = y2; }
            id2 = -1;
            state = WAIT_UP;
            return;
        }
        if (id != id1) return;
        if (state == WAIT_UP) {
            if (twoTap && t - twoT <= TWO_TAP_MS) {
                if (mode == DIRECT) out.pointAt(cx0, cy0);
                out.click(PcClient.RIGHT);
            }
            reset();
            return;
        }
        switch (state) {
            case PRESSED:
                if (mode == DIRECT) {
                    float px = startX, py = startY;
                    if (t - lastTapT < DOUBLE_MS && dist(startX - lastTapX, startY - lastTapY) < tapSlop) {
                        px = lastTapX;                 // même point : Windows reconnaît le double-clic
                        py = lastTapY;
                        lastTapT = -100000;
                    } else {
                        lastTapT = t; lastTapX = startX; lastTapY = startY;
                    }
                    out.pointAt(px, py);
                    out.click(PcClient.LEFT);
                } else if (tapDrag) {
                    out.button(PcClient.LEFT, false);  // deux touchers rapprochés : double-clic
                    out.click(PcClient.LEFT);
                } else {
                    out.button(PcClient.LEFT, true);   // relâché un peu après, sauf si un glissement suit
                    releaseAt = t + TAP_RELEASE_MS;
                }
                break;
            case LONG:
                if (tapDrag) out.button(PcClient.LEFT, false);
                else out.click(PcClient.RIGHT);
                break;
            case DRAG:
                if (mode == DIRECT) out.pointAt(x1, y1);
                out.button(PcClient.LEFT, false);
                break;
            default:
                break;
        }
        reset();
    }

    /** Geste annulé par Android : on relâche tout. */
    public void cancel() {
        if (state == DRAG || tapDrag || releaseAt >= 0) out.button(PcClient.LEFT, false);
        releaseAt = -1;
        reset();
    }

    private void reset() {
        state = IDLE;
        id1 = id2 = -1;
        longAt = -1;
        tapDrag = false;
    }

    /** À appeler à l'heure donnée par nextTimer(). */
    public void tick(long t) {
        if (releaseAt >= 0 && t >= releaseAt) {
            releaseAt = -1;
            out.button(PcClient.LEFT, false);
        }
        if (state == PRESSED && longAt >= 0 && t >= longAt) {
            longAt = -1;
            state = LONG;
            if (!tapDrag) {
                out.haptic();
                if (mode == DIRECT) out.pointAt(startX, startY);
            }
        }
    }

    /** Prochaine échéance (appui long, relâchement après un toucher), ou -1. */
    public long nextTimer() {
        long a = state == PRESSED ? longAt : -1, b = releaseAt;
        if (a < 0) return b;
        if (b < 0) return a;
        return Math.min(a, b);
    }

    /** Accélération du pavé tactile : un mouvement rapide va plus loin. */
    private void accelerate(float dx, float dy, long dt) {
        float speed = dist(dx, dy) / density / Math.max(8, dt);         // dp par milliseconde
        float gain = 1f + Math.min(2.2f, Math.max(0f, speed - 0.15f) * 1.6f);
        out.moveBy(dx * gain, dy * gain);
    }

    private static float dist(float dx, float dy) { return (float) Math.sqrt(dx * dx + dy * dy); }
}
