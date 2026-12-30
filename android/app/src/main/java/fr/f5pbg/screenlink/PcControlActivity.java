package fr.f5pbg.screenlink;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.DialogInterface;
import android.content.SharedPreferences;
import android.content.pm.ActivityInfo;
import android.content.res.ColorStateList;
import android.content.res.Configuration;
import android.graphics.Bitmap;
import android.graphics.Color;
import android.graphics.Matrix;
import android.graphics.Rect;
import android.graphics.SurfaceTexture;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.RippleDrawable;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.HapticFeedbackConstants;
import android.view.InputDevice;
import android.view.KeyCharacterMap;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.Surface;
import android.view.TextureView;
import android.view.View;
import android.view.ViewConfiguration;
import android.view.ViewGroup;
import android.view.ViewTreeObserver;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.view.inputmethod.InputMethodManager;
import android.widget.FrameLayout;
import android.widget.HorizontalScrollView;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.io.IOException;
import java.util.Locale;

import fr.f5pbg.screenlink.pc.GestureEngine;
import fr.f5pbg.screenlink.pc.PcClient;
import fr.f5pbg.screenlink.pc.ViewTransform;

/** Voir, entendre et commander le PC depuis le téléphone. */
public class PcControlActivity extends Activity
        implements GestureEngine.Out, PcKeyboardView.Typing, PcVideoDecoder.Events, TextureView.SurfaceTextureListener {
    static final String EXTRA_HOST = "host", EXTRA_PORT = "port", EXTRA_PIN = "pin", EXTRA_NAME = "name";
    /** Résultat renvoyé à l'écran de connexion : RESULT_REFUSED + code de refus. */
    static final int RESULT_REFUSED = RESULT_FIRST_USER;

    private static final int[] ORIENTATIONS = {
            ActivityInfo.SCREEN_ORIENTATION_FULL_USER,
            ActivityInfo.SCREEN_ORIENTATION_SENSOR_LANDSCAPE,
            ActivityInfo.SCREEN_ORIENTATION_SENSOR_PORTRAIT};

    private String host, pin, name;
    private int port;
    private SharedPreferences prefs;
    private final Handler ui = new Handler(Looper.getMainLooper());

    // liaison
    private volatile PcClient client;
    private volatile int generation;
    private boolean connecting, visible;

    // affichage
    private float density;
    private FrameLayout root;
    private TextureView texture;
    private Surface surface;
    private PcOverlayView overlay;
    private PcKeyboardView keyboard;
    private PcVideoDecoder decoder;
    private PcAudioPlayer audio;
    private final ViewTransform vt = new ViewTransform();
    private GestureEngine gestures;

    // barre d'outils et barre de touches
    private LinearLayout toolbar, keyBar;
    private View handle;
    private TextView screenKnob;             // PC à plusieurs écrans : changer d'écran d'un toucher
    private final java.util.ArrayList<TextView> tools = new java.util.ArrayList<>();
    private TextView btnMode, btnScreen, btnSound, btnStats, btnKeys, btnRotate;
    private TextView btnCtrl, btnAlt, btnShift, btnWin;
    private int mods, locked;
    private int imeHeight, insetLeft, insetTop, insetRight;
    private boolean imeShown;                // clavier à l'écran, même flottant (hauteur nulle)
    /** Le clavier a été refermé (touche Retour, son propre bouton…) : plus de champ de saisie. */
    private final Runnable releaseKeyboard = () -> { if (!imeShown) keyboard.setEditing(false); };

    // PC
    private int videoW, videoH, screen;
    private String[] screens = new String[0];
    private String captureName = "", encoderName = "", pcName = "";
    private volatile boolean pcError;
    private boolean pcLocked, pcBlocked;
    private String linkMessage;              // message de la liaison (connexion, perte…)
    // jamais la dernière image quand la liaison est coupée : un écran neutre la remplace
    private String linkDown;                 // titre de cet écran : « Absence de liaison » ou « Liaison interrompue »
    private boolean hadLink;                 // déjà connecté depuis l'ouverture de l'écran
    private boolean stale;                   // plus rien reçu du PC depuis quelques secondes
    private boolean expectPicture, fresh;    // flux de la liaison en cours annoncé, puis image à l'écran

    // souris
    private float curX = 0.5f, curY = 0.5f;
    private int curState;
    private Bitmap curBitmap;
    private int hotX, hotY;
    private long localMoveAt;
    private float wheelX, wheelY;
    private int mouseButtons;
    private boolean offImage;                // geste tactile parti de la bande noire : il ne clique pas

    // clavier branché au téléphone
    private final android.util.SparseIntArray held = new android.util.SparseIntArray();   // touche Android -> touche enfoncée sur le PC
    private int deadAccent;                  // ^ ¨ ´ ` en attente de sa lettre

    // réglages
    private int maxSize, fps, kbps, wantScreen = 255;
    private boolean sound, showStats;

    // chiffres
    private volatile long rxBytes;
    private long lastBytes, lastTick;
    private volatile int rtt = -1;
    private int lastRendered, shownFps, ticks;
    private float shownMbit;

    private static String T(String f, String e) { return MainActivity.T(f, e); }

    // ================================================================== cycle de vie

    @Override protected void onCreate(Bundle b) {
        super.onCreate(b);
        DiagLog.init(this);
        host = getIntent().getStringExtra(EXTRA_HOST);
        port = getIntent().getIntExtra(EXTRA_PORT, PcClient.PORT);
        pin = getIntent().getStringExtra(EXTRA_PIN);
        name = getIntent().getStringExtra(EXTRA_NAME);
        if (host == null || pin == null) { finish(); return; }
        if (name == null || name.isEmpty()) name = host;

        prefs = getSharedPreferences("pc", MODE_PRIVATE);
        maxSize = prefs.getInt("maxSize", 1920);
        fps = prefs.getInt("fps", 30);
        kbps = prefs.getInt("kbps", 8000);
        sound = prefs.getBoolean("sound", true);
        showStats = prefs.getBoolean("stats", false);
        wantScreen = prefs.getInt("screen:" + host, 255);
        if (b != null) wantScreen = b.getInt("screen", wantScreen);
        setRequestedOrientation(ORIENTATIONS[prefs.getInt("orientation", 0) % ORIENTATIONS.length]);
        setVolumeControlStream(android.media.AudioManager.STREAM_MUSIC);

        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        if (Build.VERSION.SDK_INT >= 28) {
            WindowManager.LayoutParams lp = getWindow().getAttributes();
            lp.layoutInDisplayCutoutMode = WindowManager.LayoutParams.LAYOUT_IN_DISPLAY_CUTOUT_MODE_SHORT_EDGES;
            getWindow().setAttributes(lp);
        }

        density = getResources().getDisplayMetrics().density;
        gestures = new GestureEngine(this, density);
        gestures.mode = prefs.getInt("mode", GestureEngine.DIRECT);
        decoder = new PcVideoDecoder(this);
        audio = new PcAudioPlayer();
        buildLayout();
        immersive();
        DiagLog.w("commande du PC " + host + ":" + port + " (" + Build.MANUFACTURER + " " + Build.MODEL + ", Android " + Build.VERSION.RELEASE + ")");
    }

    @Override protected void onStart() {
        super.onStart();
        visible = true;
        connect();
        ui.removeCallbacks(everySecond);
        ui.postDelayed(everySecond, 1000);
    }

    @Override protected void onStop() {
        super.onStop();
        visible = false;
        ui.removeCallbacks(everySecond);
        ui.removeCallbacks(reconnect);
        closeLink();
    }

    @Override protected void onDestroy() {
        super.onDestroy();
        if (decoder != null) decoder.release();
        if (audio != null) audio.release();
    }

    @Override protected void onSaveInstanceState(Bundle b) {
        super.onSaveInstanceState(b);
        b.putInt("screen", wantScreen);
    }

    @Override public void onWindowFocusChanged(boolean has) {
        super.onWindowFocusChanged(has);
        if (has) immersive();
    }

    @Override public void onConfigurationChanged(Configuration c) {
        super.onConfigurationChanged(c);
        immersive();                         // le reste suit la nouvelle mise en page (voir buildLayout)
    }

    @SuppressWarnings("deprecation")
    private void immersive() {
        Window w = getWindow();
        if (Build.VERSION.SDK_INT >= 30) {
            w.setDecorFitsSystemWindows(false);
            WindowInsetsController c = w.getDecorView().getWindowInsetsController();
            if (c != null) {
                c.hide(WindowInsets.Type.statusBars() | WindowInsets.Type.navigationBars());
                c.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            }
        } else {
            w.getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY | View.SYSTEM_UI_FLAG_FULLSCREEN
                    | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION | View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                    | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
        }
    }

    // ================================================================== interface

    private void buildLayout() {
        root = new FrameLayout(this);
        root.setBackgroundColor(Color.BLACK);

        texture = new TextureView(this);
        texture.setSurfaceTextureListener(this);
        texture.addOnLayoutChangeListener((v, l, t, r, btm, ol, ot, or, ob) -> {
            vt.setView(r - l, btm - t);
            updateInset();
            applyTransform();
        });
        root.addView(texture, match());

        overlay = new PcOverlayView(this);
        overlay.setOnTouchListener(this::onTouch);
        overlay.setOnGenericMotionListener(this::onMouseMotion);
        root.addView(overlay, match());

        keyboard = new PcKeyboardView(this, this);
        root.addView(keyboard, new FrameLayout.LayoutParams(1, 1));

        keyBar = buildKeyBar();
        keyBar.setVisibility(View.GONE);
        root.addView(keyBar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.BOTTOM));
        keyBar.addOnLayoutChangeListener((v, l, t, r, btm, ol, ot, or, ob) -> updateInset());

        toolbar = buildToolbar();
        createTools();
        toolbar.setVisibility(View.GONE);
        root.addView(toolbar, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT,
                ViewGroup.LayoutParams.WRAP_CONTENT, Gravity.TOP | Gravity.CENTER_HORIZONTAL));

        screenKnob = buildScreenKnob();
        screenKnob.setVisibility(View.GONE);
        root.addView(screenKnob, new FrameLayout.LayoutParams(dp(44), dp(44)));

        handle = buildHandle();
        root.addView(handle, new FrameLayout.LayoutParams(dp(44), dp(44)));
        root.addOnLayoutChangeListener((v, l, t, r, btm, ol, ot, or, ob) -> {
            // rotation : replacer le bouton et ranger la barre selon la nouvelle largeur
            if (r - l != or - ol || btm - t != ob - ot) handle.post(() -> {
                placeHandle();
                if (toolbar.getVisibility() == View.VISIBLE) { fillToolbar(); placeToolbar(); refreshButtons(); }
            });
        });

        if (Build.VERSION.SDK_INT >= 30) {
            root.setOnApplyWindowInsetsListener((v, insets) -> {
                imeHeight = insets.getInsets(WindowInsets.Type.ime()).bottom;
                // barre de navigation comprise : Android la montre tant que le clavier est ouvert
                android.graphics.Insets cut = insets.getInsets(WindowInsets.Type.displayCutout()
                        | WindowInsets.Type.navigationBars());
                insetLeft = cut.left;
                insetTop = cut.top;
                insetRight = cut.right;
                imeChanged(insets.isVisible(WindowInsets.Type.ime()));
                applyInsets();
                return insets;
            });
        } else {
            root.getViewTreeObserver().addOnGlobalLayoutListener(new ViewTreeObserver.OnGlobalLayoutListener() {
                private final Rect r = new Rect();
                @Override public void onGlobalLayout() {
                    root.getWindowVisibleDisplayFrame(r);
                    int h = root.getRootView().getHeight(), hidden = h - r.bottom;
                    int ime = hidden > h * 0.15 ? hidden : 0;
                    if (ime != imeHeight) { imeHeight = ime; imeChanged(ime > 0); applyInsets(); }
                }
            });
        }
        setContentView(root);
    }

    private void imeChanged(boolean shown) {
        if (imeShown && !shown) {            // un court délai : il disparaît aussi le temps d'une rotation
            root.removeCallbacks(releaseKeyboard);
            root.postDelayed(releaseKeyboard, 600);
        }
        imeShown = shown;
    }

    private void applyInsets() {
        FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) keyBar.getLayoutParams();
        lp.bottomMargin = imeHeight;
        keyBar.setLayoutParams(lp);
        keyBar.setPadding(insetLeft, 0, insetRight, 0);
        toolbar.setPadding(insetLeft, 0, insetRight, 0);
        updateInset();
        handle.post(this::placeHandle);
    }

    /** L'image se cale au-dessus du clavier et de la barre de touches. */
    private void updateInset() {
        int bottom = imeHeight + (keyBar.getVisibility() == View.VISIBLE ? keyBar.getHeight() : 0);
        overlay.bottomInset = bottom;
        if (bottom != (int) vt.insetBottom) {
            float before = vt.scale;
            vt.setInsetBottom(bottom);
            if (bottom > 0) {
                // clavier en paysage : garder une image lisible autour du curseur plutôt qu'une vignette
                // (zoom provisoire : l'image entière revient à la fermeture du clavier)
                if (vt.scale < before * 0.75f) vt.zoomTemporary(before / vt.scale, vt.screenX(curX), vt.screenY(curY));
                if (vt.isZoomed()) vt.reveal(curX, curY, dp(48));
            }
            applyTransform();
        }
        overlay.invalidate();
    }

    private View buildHandle() {
        TextView h = new TextView(this);
        h.setText("☰");
        h.setTextSize(20);
        h.setTextColor(Color.WHITE);
        h.setGravity(Gravity.CENTER);
        h.setBackground(round(Color.argb(150, 37, 99, 235), dp(22)));
        h.setContentDescription(T("Menu", "Menu"));
        final int slop = ViewConfiguration.get(this).getScaledTouchSlop();
        h.setOnTouchListener(new View.OnTouchListener() {
            private float dx, dy, x0, y0;
            private boolean moved;
            @Override public boolean onTouch(View v, MotionEvent e) {
                switch (e.getActionMasked()) {
                    case MotionEvent.ACTION_DOWN:
                        x0 = e.getRawX(); y0 = e.getRawY(); dx = v.getX() - x0; dy = v.getY() - y0; moved = false;
                        return true;
                    case MotionEvent.ACTION_MOVE:
                        if (!moved && Math.hypot(e.getRawX() - x0, e.getRawY() - y0) > slop) moved = true;
                        if (moved) {
                            v.setX(clamp(e.getRawX() + dx, 0, root.getWidth() - v.getWidth()));
                            v.setY(clamp(e.getRawY() + dy, 0, root.getHeight() - v.getHeight()));
                            placeScreenKnob();
                        }
                        return true;
                    case MotionEvent.ACTION_UP:
                        if (moved) {   // position mémorisée en proportion de l'écran
                            prefs.edit().putFloat("handleX", v.getX() / Math.max(1, root.getWidth() - v.getWidth()))
                                    .putFloat("handleY", v.getY() / Math.max(1, root.getHeight() - v.getHeight())).apply();
                        } else toggleToolbar();
                        return true;
                    default:
                        return true;
                }
            }
        });
        return h;
    }

    private void placeHandle() {
        int w = root.getWidth() - handle.getWidth(), h = root.getHeight() - handle.getHeight();
        if (w <= 0 || h <= 0) return;
        float x = prefs.getFloat("handleX", 1f) * w, y = prefs.getFloat("handleY", 0f) * h;
        handle.setX(clamp(x, insetLeft + dp(4), w - insetRight - dp(4)));
        int bar = keyBar.getVisibility() == View.VISIBLE ? keyBar.getHeight() : 0;     // le bouton ne cache pas de touches
        handle.setY(clamp(y, insetTop + dp(4), h - imeHeight - bar - dp(4)));
        placeScreenKnob();
    }

    /** Petit bouton sous le ☰ : un toucher passe à l'écran suivant du PC, un appui long les liste. */
    private TextView buildScreenKnob() {
        TextView k = new TextView(this);
        k.setTextColor(Color.WHITE);
        k.setTextSize(14);
        k.setGravity(Gravity.CENTER);
        k.setIncludeFontPadding(false);
        k.setBackground(round(Color.argb(150, 37, 99, 235), dp(22)));
        k.setOnClickListener(v -> nextScreen());
        k.setOnLongClickListener(v -> { chooseScreen(); return true; });
        return k;
    }

    private void updateScreenKnob() {
        boolean show = client != null && screens.length > 1 && toolbar.getVisibility() != View.VISIBLE;
        screenKnob.setVisibility(show ? View.VISIBLE : View.GONE);
        if (!show) return;
        screenKnob.setText("🖥" + (screen + 1));
        screenKnob.setContentDescription(screenName(screen));
        placeScreenKnob();
    }

    private void placeScreenKnob() {
        if (screenKnob == null || handle == null) return;
        int bar = keyBar.getVisibility() == View.VISIBLE ? keyBar.getHeight() : 0;
        float y = handle.getY() + handle.getHeight() + dp(8);
        if (y + handle.getHeight() > root.getHeight() - imeHeight - bar) y = handle.getY() - handle.getHeight() - dp(8);
        screenKnob.setX(handle.getX());
        screenKnob.setY(y);
    }

    private void showToolbar(boolean show) {
        toolbar.setVisibility(show ? View.VISIBLE : View.GONE);
        updateScreenKnob();                  // caché sous la barre ouverte, qui a son propre bouton « Écran »
    }

    private void toggleToolbar() {
        boolean show = toolbar.getVisibility() != View.VISIBLE;
        showToolbar(show);
        if (!show) return;
        fillToolbar();
        placeToolbar();
        toolbar.bringToFront();
        handle.bringToFront();
        refreshButtons();
    }

    /** La barre s'ouvre sous le bouton (ou au-dessus s'il a été glissé vers le bas), sans le recouvrir. */
    private void placeToolbar() {
        toolbar.measure(View.MeasureSpec.makeMeasureSpec(root.getWidth(), View.MeasureSpec.AT_MOST),
                View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED));
        float h = toolbar.getMeasuredHeight();
        toolbar.setTranslationY(handle.getY() < root.getHeight() / 2f ? handle.getY() + handle.getHeight() + dp(4)
                : Math.max(insetTop, handle.getY() - h - dp(4)));
    }

    private LinearLayout buildToolbar() {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setClickable(true);                  // un toucher entre deux boutons ne doit pas cliquer sur le PC
        return box;
    }

    /** Range les boutons sur une à trois lignes selon la largeur disponible : tous restent visibles. */
    private void fillToolbar() {
        for (View b : tools) if (b.getParent() != null) ((ViewGroup) b.getParent()).removeView(b);
        toolbar.removeAllViews();
        float width = (root.getWidth() - insetLeft - insetRight) / density;
        int n = tools.size(), fits = Math.max(4, (int) (width / 68));
        int perRow = fits >= n ? n : fits >= (n + 1) / 2 ? (n + 1) / 2 : Math.min(fits, (n + 2) / 3);
        LinearLayout row = null;
        for (int i = 0; i < n; i++) {
            if (i % perRow == 0) {
                row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                row.setPadding(dp(2), dp(2), dp(2), dp(2));
                LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                rp.gravity = Gravity.CENTER_HORIZONTAL;
                toolbar.addView(row, rp);
            }
            // même hauteur sur toute une ligne : celle du libellé le plus long
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(dp(64), ViewGroup.LayoutParams.MATCH_PARENT);
            lp.setMargins(dp(2), 0, dp(2), 0);
            row.addView(tools.get(i), lp);
        }
    }

    private void createTools() {
        tool("⌨", T("Clavier", "Keyboard"), v -> toggleKeyboard());
        btnKeys = tool("⌘", T("Touches", "Keys"), v -> toggleKeyBar());
        btnMode = tool("👆", "", v -> toggleMode());
        tool("⤢", T("Ajuster", "Fit"), v -> { vt.fit(); applyTransform(); });
        btnScreen = tool("🖥", "", v -> nextScreen());
        btnScreen.setOnLongClickListener(v -> { chooseScreen(); return true; });
        btnSound = tool("🔊", "", v -> toggleSound());
        tool("📋", T("Copier\ndu PC", "Copy\nfrom PC"), v -> { PcClient c = client; if (c != null) c.clipboardGet(); });
        tool("📥", T("Coller\nau PC", "Paste\nto PC"), v -> pasteToPc());
        tool("⚙️", T("Image", "Picture"), v -> qualityDialog());
        btnRotate = tool("🔄", "", v -> rotate());
        btnStats = tool("ⓘ", T("Infos", "Info"), v -> {
            showStats = !showStats;
            prefs.edit().putBoolean("stats", showStats).apply();
            if (!showStats) overlay.setStats(null); else updateStats();
            refreshButtons();
        });
        tool("🔒", T("Verrouiller", "Lock PC"), v -> confirmLock());
        tool("✕", T("Quitter", "Quit"), v -> finish());
    }

    private TextView tool(String icon, String label, View.OnClickListener l) {
        TextView b = new TextView(this);
        b.setGravity(Gravity.CENTER_HORIZONTAL | Gravity.TOP);     // icônes alignées, même sur deux lignes de libellé
        b.setTextColor(Color.WHITE);
        b.setTextSize(11);
        b.setMaxLines(3);
        b.setEllipsize(TextUtils.TruncateAt.END);
        label(b, icon, label);
        b.setIncludeFontPadding(false);
        b.setMinHeight(dp(58));
        b.setPadding(dp(2), dp(7), dp(2), dp(5));
        b.setBackground(round(Color.argb(225, 25, 32, 45), dp(10)));
        b.setOnClickListener(l);
        tools.add(b);
        return b;
    }

    private static void label(TextView b, String icon, String label) {
        android.text.SpannableString s = new android.text.SpannableString(icon + "\n" + label);
        s.setSpan(new android.text.style.RelativeSizeSpan(1.7f), 0, icon.length(), 0);
        b.setText(s);
        b.setContentDescription(label.replace('\n', ' '));
    }

    private void refreshButtons() {
        boolean trackpad = gestures.mode == GestureEngine.TRACKPAD;
        label(btnMode, trackpad ? "🖱" : "👆", trackpad ? T("Pavé", "Trackpad") : T("Tactile", "Touch"));
        label(btnSound, sound ? "🔊" : "🔇", sound ? T("Son", "Sound") : T("Muet", "Muted"));
        label(btnScreen, "🖥", screens.length > 1 ? T("Écran ", "Screen ") + (screen + 1) : T("Écran", "Screen"));
        int o = prefs.getInt("orientation", 0) % ORIENTATIONS.length;
        label(btnRotate, "🔄", o == 0 ? T("Auto", "Auto") : o == 1 ? T("Paysage", "Landscape") : T("Portrait", "Portrait"));
        highlight(btnStats, showStats);
        highlight(btnKeys, keyBar.getVisibility() == View.VISIBLE);
    }

    private void highlight(TextView b, boolean on) {
        b.setBackground(round(on ? Color.rgb(37, 99, 235) : Color.argb(225, 25, 32, 45), dp(10)));
    }

    // ------------------------------------------------------------------ barre de touches

    private LinearLayout buildKeyBar() {
        LinearLayout bar = new LinearLayout(this);
        bar.setClickable(true);                  // un toucher entre deux touches ne doit pas cliquer sur le PC
        bar.setOrientation(LinearLayout.VERTICAL);
        bar.setBackgroundColor(Color.argb(225, 12, 16, 24));

        LinearLayout r1 = keyRow(bar);
        key(r1, T("Échap", "Esc"), KeyMap.ESCAPE, 0, false);
        key(r1, "Tab", KeyMap.TAB, 0, false);
        btnCtrl = modifier(r1, "Ctrl", PcClient.MOD_CTRL);
        btnAlt = modifier(r1, "Alt", PcClient.MOD_ALT);
        btnShift = modifier(r1, T("Maj", "Shift"), PcClient.MOD_SHIFT);
        btnWin = modifier(r1, "Win", PcClient.MOD_WIN);
        key(r1, "←", KeyMap.LEFT, 0, true);
        key(r1, "↑", KeyMap.UP, 0, true);
        key(r1, "↓", KeyMap.DOWN, 0, true);
        key(r1, "→", KeyMap.RIGHT, 0, true);
        key(r1, "⌫", KeyMap.BACKSPACE, 0, true);
        key(r1, T("Suppr", "Del"), KeyMap.DELETE, 0, true);
        key(r1, T("Entrée", "Enter"), KeyMap.ENTER, 0, false);

        LinearLayout r2 = keyRow(bar);
        key(r2, T("⊞ Démarrer", "⊞ Start"), KeyMap.WIN, 0, false);
        key(r2, T("Copier", "Copy"), 'C', PcClient.MOD_CTRL, false);
        key(r2, T("Coller", "Paste"), 'V', PcClient.MOD_CTRL, false);
        key(r2, T("Couper", "Cut"), 'X', PcClient.MOD_CTRL, false);
        key(r2, T("Annuler", "Undo"), 'Z', PcClient.MOD_CTRL, false);
        key(r2, T("Tout sél.", "Select all"), 'A', PcClient.MOD_CTRL, false);
        key(r2, T("Enreg.", "Save"), 'S', PcClient.MOD_CTRL, false);
        key(r2, "Alt+Tab", KeyMap.TAB, PcClient.MOD_ALT, false);
        key(r2, "Alt+F4", KeyMap.F1 + 3, PcClient.MOD_ALT, false);
        key(r2, T("Bureau", "Desktop"), 'D', PcClient.MOD_WIN, false);
        key(r2, T("Explorateur", "Explorer"), 'E', PcClient.MOD_WIN, false);
        key(r2, T("Tâches", "Tasks"), KeyMap.ESCAPE, PcClient.MOD_CTRL | PcClient.MOD_SHIFT, false);
        key(r2, T("Début", "Home"), KeyMap.HOME, 0, false);
        key(r2, T("Fin", "End"), KeyMap.END, 0, false);
        key(r2, T("Page ↑", "Page ↑"), KeyMap.PAGE_UP, 0, true);
        key(r2, T("Page ↓", "Page ↓"), KeyMap.PAGE_DOWN, 0, true);
        key(r2, T("Inser", "Ins"), KeyMap.INSERT, 0, false);
        key(r2, T("Impr", "PrtSc"), KeyMap.PRINT, 0, false);
        key(r2, "Menu", KeyMap.APPS, 0, false);
        for (int i = 0; i < 12; i++) key(r2, "F" + (i + 1), KeyMap.F1 + i, 0, false);
        return bar;
    }

    private LinearLayout keyRow(LinearLayout bar) {
        HorizontalScrollView sc = new HorizontalScrollView(this);
        sc.setHorizontalScrollBarEnabled(false);
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setPadding(dp(2), dp(2), dp(2), dp(2));
        sc.addView(row);
        bar.addView(sc);
        return row;
    }

    private TextView keyButton(LinearLayout row, String label) {
        TextView b = new TextView(this);
        b.setText(label);
        b.setTextColor(Color.WHITE);
        b.setTextSize(14);
        b.setGravity(Gravity.CENTER);
        b.setMinWidth(dp(46));
        b.setPadding(dp(10), 0, dp(10), 0);
        b.setBackground(round(Color.rgb(40, 50, 68), dp(7)));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, dp(40));
        lp.setMargins(dp(2), 0, dp(2), 0);
        row.addView(b, lp);
        return b;
    }

    private void key(LinearLayout row, String label, final int vk, final int with, boolean repeat) {
        TextView b = keyButton(row, label);
        b.setOnClickListener(v -> sendKey(vk, with));
        if (!repeat) return;
        final int[] combo = new int[1];
        final Runnable again = new Runnable() {
            @Override public void run() {
                PcClient c = client;
                if (c != null) c.key(vk, combo[0]);
                ui.postDelayed(this, 70);
            }
        };
        b.setOnLongClickListener(v -> {
            v.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS);
            combo[0] = mods | with;                                     // Maj, Ctrl… valent pour toute la répétition
            usedModifiers();
            v.getParent().requestDisallowInterceptTouchEvent(true);     // le doigt qui bouge un peu ne fait pas défiler la barre
            ui.post(again);
            return true;
        });
        b.setOnTouchListener((v, e) -> {
            int a = e.getActionMasked();
            if (a == MotionEvent.ACTION_UP || a == MotionEvent.ACTION_CANCEL) ui.removeCallbacks(again);
            return false;
        });
    }

    /** Ctrl, Alt, Maj, Win : un toucher pour la touche suivante, appui long pour verrouiller. */
    private TextView modifier(LinearLayout row, String label, final int mod) {
        TextView b = keyButton(row, label);
        b.setOnClickListener(v -> {
            if ((mods & mod) != 0) { mods &= ~mod; locked &= ~mod; } else mods |= mod;
            showModifiers();
        });
        b.setOnLongClickListener(v -> {
            v.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS);
            mods |= mod;
            locked |= mod;
            showModifiers();
            return true;
        });
        return b;
    }

    private void showModifiers() {
        TextView[] b = {btnCtrl, btnAlt, btnShift, btnWin};
        int[] m = {PcClient.MOD_CTRL, PcClient.MOD_ALT, PcClient.MOD_SHIFT, PcClient.MOD_WIN};
        for (int i = 0; i < b.length; i++)
            b[i].setBackground(round((locked & m[i]) != 0 ? Color.rgb(217, 119, 6)
                    : (mods & m[i]) != 0 ? Color.rgb(37, 99, 235) : Color.rgb(40, 50, 68), dp(7)));
    }

    private void usedModifiers() {
        if (mods == locked) return;
        mods = locked;
        showModifiers();
    }

    private void sendKey(int vk, int with) {
        PcClient c = client;
        if (c == null) return;
        c.key(vk, mods | with);
        usedModifiers();
    }

    // ------------------------------------------------------------------ actions

    private void toggleKeyboard() {
        InputMethodManager imm = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
        if (imeShown) {
            imm.hideSoftInputFromWindow(keyboard.getWindowToken(), 0);
            keyboard.setEditing(false);
        } else {
            root.removeCallbacks(releaseKeyboard);
            keyboard.setEditing(true);
            keyboard.requestFocus();
            imm.showSoftInput(keyboard, 0);
        }
        showToolbar(false);
    }

    private void toggleKeyBar() {
        keyBar.setVisibility(keyBar.getVisibility() == View.VISIBLE ? View.GONE : View.VISIBLE);
        showToolbar(false);
        keyBar.post(() -> { updateInset(); placeHandle(); });
    }

    private void toggleMode() {
        gestures.cancel();
        gestures.mode = gestures.mode == GestureEngine.DIRECT ? GestureEngine.TRACKPAD : GestureEngine.DIRECT;
        prefs.edit().putInt("mode", gestures.mode).apply();
        refreshButtons();
        toast(gestures.mode == GestureEngine.TRACKPAD
                ? T("Pavé tactile : glissez pour déplacer le curseur, touchez pour cliquer", "Trackpad: slide to move the pointer, tap to click")
                : T("Tactile : touchez directement ce que vous voulez cliquer", "Touch: tap what you want to click"));
    }

    private void toggleSound() {
        sound = !sound;
        prefs.edit().putBoolean("sound", sound).apply();
        if (!sound) audio.flush();
        sendSettings();
        refreshButtons();
    }

    private void nextScreen() {
        if (screens.length < 2) { toast(T("Le PC n'a qu'un écran", "The PC has a single screen")); return; }
        showScreen((screen + 1) % screens.length);
    }

    private void chooseScreen() {
        if (screens.length < 2) { toast(T("Le PC n'a qu'un écran", "The PC has a single screen")); return; }
        String[] names = new String[screens.length];
        for (int i = 0; i < names.length; i++) names[i] = screenName(i);
        new AlertDialog.Builder(this)
                .setTitle(T("Écran du PC à afficher", "PC screen to show"))
                .setSingleChoiceItems(names, screen, (d, which) -> { d.dismiss(); showScreen(which); })
                .show();
    }

    private void showScreen(int n) {
        screen = n;                          // tout de suite : deux touchers rapides avancent de deux écrans
        wantScreen = n;
        prefs.edit().putInt("screen:" + host, n).apply();
        vt.fit();
        sendSettings();
        toast(screenName(n));
        updateScreenKnob();
        if (toolbar.getVisibility() == View.VISIBLE) refreshButtons();
    }

    /** « Écran 3 : 1440 × 2560, vertical ». */
    private String screenName(int i) {
        if (i < 0 || i >= screens.length) return T("Écran ", "Screen ") + (i + 1);
        String size = screens[i].replace("*", "");
        int x = size.indexOf('x');
        boolean upright = false;
        if (x > 0) try { upright = Integer.parseInt(size.substring(x + 1)) > Integer.parseInt(size.substring(0, x)); }
        catch (NumberFormatException e) { /* taille illisible : sans précision */ }
        return T("Écran ", "Screen ") + (i + 1) + " : " + size.replace("x", " × ") + (upright ? T(", vertical", ", portrait") : "")
                + (screens[i].endsWith("*") ? T(" (principal)", " (main)") : "");
    }

    private void rotate() {
        int o = (prefs.getInt("orientation", 0) + 1) % ORIENTATIONS.length;
        prefs.edit().putInt("orientation", o).apply();
        setRequestedOrientation(ORIENTATIONS[o]);
        refreshButtons();
    }

    private void pasteToPc() {
        ClipboardManager cm = (ClipboardManager) getSystemService(Context.CLIPBOARD_SERVICE);
        ClipData d = cm.getPrimaryClip();
        CharSequence s = d != null && d.getItemCount() > 0 ? d.getItemAt(0).coerceToText(this) : null;
        if (s == null || s.length() == 0) { toast(T("Le presse-papiers du téléphone est vide", "The phone clipboard is empty")); return; }
        PcClient c = client;
        if (c != null) c.clipboardSet(s.toString(), true);
    }

    private void confirmLock() {
        new AlertDialog.Builder(this)
                .setMessage(T("Verrouiller le PC ? Il faudra le déverrouiller sur place (Windows interdit de le faire à distance).",
                        "Lock the PC? It will have to be unlocked at the PC (Windows does not allow it remotely)."))
                .setPositiveButton(T("Verrouiller", "Lock"), (d, w) -> { PcClient c = client; if (c != null) c.command(PcClient.CMD_LOCK); })
                .setNegativeButton(T("Annuler", "Cancel"), null)
                .show();
    }

    private void qualityDialog() {
        final int[] sizes = {1280, 1920, 2560, 4096};
        final String[] sizeNames = {T("Fluide (720p)", "Smooth (720p)"), "1080p", "1440p", T("Taille du PC", "PC size")};
        final int[] rates = {15, 30, 60};
        final int[] bits = {2000, 4000, 8000, 16000, 30000};
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(20), dp(8), dp(20), dp(8));
        final android.widget.Spinner s1 = spinner(box, T("Netteté", "Sharpness"), sizeNames, indexOf(sizes, maxSize));
        String[] rn = new String[rates.length];
        for (int i = 0; i < rates.length; i++) rn[i] = rates[i] + T(" images/s", " fps");
        final android.widget.Spinner s2 = spinner(box, T("Fluidité", "Frame rate"), rn, indexOf(rates, fps));
        String[] bn = new String[bits.length];
        for (int i = 0; i < bits.length; i++) bn[i] = bits[i] / 1000 + " Mbit/s";
        final android.widget.Spinner s3 = spinner(box, T("Débit", "Bit rate"), bn, indexOf(bits, kbps));
        new AlertDialog.Builder(this)
                .setTitle(T("Qualité de l'image", "Picture quality"))
                .setView(box)
                .setPositiveButton("OK", (DialogInterface d, int which) -> {
                    maxSize = sizes[s1.getSelectedItemPosition()];
                    fps = rates[s2.getSelectedItemPosition()];
                    kbps = bits[s3.getSelectedItemPosition()];
                    prefs.edit().putInt("maxSize", maxSize).putInt("fps", fps).putInt("kbps", kbps).apply();
                    sendSettings();
                })
                .setNegativeButton(T("Annuler", "Cancel"), null)
                .show();
    }

    private android.widget.Spinner spinner(LinearLayout box, String title, String[] items, int selected) {
        TextView t = new TextView(this);
        t.setText(title);
        t.setPadding(0, dp(8), 0, 0);
        box.addView(t);
        android.widget.Spinner s = new android.widget.Spinner(this);
        android.widget.ArrayAdapter<String> a = new android.widget.ArrayAdapter<>(this, android.R.layout.simple_spinner_item, items);
        a.setDropDownViewResource(android.R.layout.simple_spinner_dropdown_item);
        s.setAdapter(a);
        s.setSelection(selected);
        box.addView(s);
        return s;
    }

    static int indexOf(int[] a, int v) {
        for (int i = 0; i < a.length; i++) if (a[i] == v) return i;
        return 1;
    }

    private void toast(String s) { Toast.makeText(this, s, Toast.LENGTH_SHORT).show(); }

    // ================================================================== liaison

    private final Runnable reconnect = this::connect;

    private void connect() {
        ui.removeCallbacks(reconnect);
        if (connecting || client != null || !visible) return;
        connecting = true;
        final int gen = ++generation;
        linkMessage = T("Connexion à ", "Connecting to ") + name + "…";
        updateBanner();
        new Thread(() -> {
            final PcClient c = new PcClient();
            try {
                c.connect(host, port, pin, 4000);
                ui.post(() -> connected(gen, c));
            } catch (PcClient.Refused r) {
                ui.post(() -> refused(gen, r.code));
            } catch (IOException e) {
                ui.post(() -> lost(gen, e.getMessage() == null ? e.getClass().getSimpleName() : e.getMessage()));
            }
        }, "SL-connect").start();
    }

    private void connected(int gen, PcClient c) {
        if (gen != generation || !visible) { c.close(); return; }
        connecting = false;
        client = c;
        DiagLog.w("connecté à " + name);
        curBitmap = null;
        curState = 0;
        pcLocked = pcBlocked = false;
        pcError = false;
        linkDown = null;
        hadLink = true;
        linkMessage = T("En attente de l'image du PC…", "Waiting for the PC picture…");
        updateBanner();
        c.start(new Link(gen));
        c.hello(Build.MANUFACTURER + " " + Build.MODEL);
        sendSettings();
    }

    private void refused(int gen, int code) {
        if (gen != generation) return;
        connecting = false;
        DiagLog.w("refus " + code);
        if (code == PcClient.REFUSED_PIN || code == PcClient.NOT_SCREENLINK) {
            // ne pas renvoyer tout seul un code refusé (au bout de 5, le PC se bloque une minute)
            if (code == PcClient.REFUSED_PIN) prefs.edit().remove("pin:" + host).apply();
            setResult(RESULT_REFUSED + code);
            finish();
            return;
        }
        linkMessage = code == PcClient.REFUSED_BUSY
                ? T("Le PC est déjà commandé par un autre téléphone.", "Another phone is already controlling the PC.")
                : T("Trop de codes faux : le PC attend une minute.", "Too many wrong codes: the PC waits one minute.");
        linkDown = noLink();
        updateBanner();
        ui.postDelayed(reconnect, code == PcClient.REFUSED_LOCKED ? 30000 : 4000);
    }

    private void lost(int gen, String why) {
        if (gen != generation) return;
        connecting = false;
        DiagLog.w("liaison perdue : " + why);
        closeLink();
        if (!visible) return;
        linkMessage = T("PC injoignable, nouvel essai dans 3 s…\nVérifiez que « Commander ce PC » est activé dans ScreenLinkPC.",
                "PC unreachable, retrying in 3 s…\nCheck that “Control this PC” is enabled in ScreenLinkPC.");
        linkDown = noLink();
        updateBanner();
        ui.postDelayed(reconnect, 3000);
    }

    private void closeLink() {
        generation++;
        connecting = false;
        gestures.cancel();
        held.clear();                        // le PC relâche tout de lui-même à la coupure
        deadAccent = 0;
        PcClient c = client;
        client = null;
        if (c != null) c.close();
        audio.flush();
        stale = expectPicture = fresh = false;
        updateBanner();                      // écran neutre aussitôt : la dernière image ne reste pas
        updateScreenKnob();
    }

    private String noLink() {
        return hadLink ? T("Liaison interrompue", "Connection lost") : T("Absence de liaison", "No connection");
    }

    private void sendSettings() {
        PcClient c = client;
        if (c != null) c.settings(maxSize, fps, kbps, sound, wantScreen);
    }

    /** Ce que le PC envoie (fil de réception). */
    private final class Link implements PcClient.Listener {
        private final int gen;
        Link(int gen) { this.gen = gen; }

        private boolean current() { return gen == generation; }

        @Override public void onVideoConfig(final int w, final int h, byte[] csd) {
            if (!current()) return;
            decoder.config(w, h, csd);
            ui.post(() -> {
                if (!current()) return;
                videoW = w;
                videoH = h;
                vt.setContent(w, h);
                linkMessage = null;
                pcError = false;
                expectPicture = true;
                updateBanner();
                applyTransform();
            });
        }

        @Override public void onVideoFrame(byte[] data, int off, int len, boolean key, long ptsUs) {
            if (!current()) return;
            rxBytes += len;
            decoder.frame(data, off, len, key, ptsUs);
            if (pcError) {
                pcError = false;
                ui.post(() -> { linkMessage = null; updateBanner(); });
            }
        }

        @Override public void onAudioConfig(int rate, int channels) { audio.config(rate); }

        @Override public void onAudio(byte[] pcm) {
            if (!current()) return;
            rxBytes += pcm.length;
            if (sound) audio.data(pcm);
        }

        @Override public void onInfo(final String k, final String v) { ui.post(() -> { if (current()) info(k, v); }); }

        @Override public void onCursorShape(final int w, final int h, final int hx, final int hy, final int[] argb) {
            ui.post(() -> {
                if (!current()) return;
                curBitmap = Bitmap.createBitmap(argb, w, h, Bitmap.Config.ARGB_8888);
                hotX = hx;
                hotY = hy;
                updateCursor();
            });
        }

        @Override public void onCursorPos(final float x, final float y, final int state) {
            ui.post(() -> {
                if (!current()) return;
                curState = state;
                // pendant qu'on le déplace, la position du téléphone fait foi (celle du PC arrive avec du retard)
                if (state != 0 && SystemClock.uptimeMillis() - localMoveAt > 350) { curX = x; curY = y; }
                updateCursor();
            });
        }

        @Override public void onClipboard(final String text) {
            ui.post(() -> {
                if (!current()) return;
                if (text.isEmpty()) { toast(T("Le presse-papiers du PC ne contient pas de texte", "No text in the PC clipboard")); return; }
                ClipboardManager cm = (ClipboardManager) getSystemService(Context.CLIPBOARD_SERVICE);
                cm.setPrimaryClip(ClipData.newPlainText("PC", text));
                toast(T("Copié sur le téléphone : ", "Copied to the phone: ") + text.length() + T(" caractères", " characters"));
            });
        }

        @Override public void onLatency(int ms) { rtt = ms; }

        @Override public void onClosed(final String error) {
            ui.post(() -> {
                if (current() && client != null) lost(gen, error == null ? "?" : error);
            });
        }
    }

    private void info(String k, String v) {
        switch (k) {
            case "name": pcName = v; break;
            case "screens": screens = v.split(","); break;
            case "screen":
                try { screen = Integer.parseInt(v); } catch (NumberFormatException e) { screen = 0; }
                break;
            case "capture": captureName = v; break;
            case "encoder": encoderName = v; break;
            case "locked": pcLocked = v.equals("1"); updateBanner(); break;
            case "blocked": pcBlocked = v.equals("1"); updateBanner(); break;
            case "bye":
                // coupé volontairement depuis le PC : ne pas se reconnecter tout seul
                DiagLog.w("déconnecté par le PC");
                toast(T("Déconnecté depuis le PC", "Disconnected from the PC"));
                closeLink();
                finish();
                return;
            case "error":
                pcError = true;
                linkMessage = T("Le PC n'arrive pas à filmer son écran : ", "The PC cannot capture its screen: ") + v;
                updateBanner();
                break;
            default: break;
        }
        if (k.equals("screens") || k.equals("screen")) updateScreenKnob();
        if (toolbar.getVisibility() == View.VISIBLE) refreshButtons();
    }

    private void updateBanner() {
        String s = linkMessage;
        // prioritaire : un PC déjà verrouillé n'envoie aucune image, « en attente » n'expliquerait rien
        if (pcLocked && client != null)
            s = T("Le PC est verrouillé ou affiche une demande d'autorisation Windows : il faut agir sur le PC.",
                    "The PC is locked or shows a Windows permission prompt: act at the PC.");
        if (s == null && pcBlocked)
            s = T("Une fenêtre administrateur est au premier plan : Windows bloque la commande.\nSur le PC : « Commander ce PC » → « Relancer en administrateur ».",
                    "An administrator window is in front: Windows blocks control.\nOn the PC: “Control this PC” → “Restart as administrator”.");
        if (stale)
            s = T("Le PC ne répond plus : vérifiez le Wi-Fi.\nNouvelle connexion dans quelques secondes…",
                    "The PC is no longer answering: check the Wi-Fi.\nReconnecting in a few seconds…");
        overlay.setBanner(s);
        overlay.setCover(linkDown != null ? linkDown
                : stale ? T("Liaison interrompue", "Connection lost") : fresh ? null : "");
    }

    // ================================================================== affichage

    @Override public void onSurfaceTextureAvailable(SurfaceTexture st, int w, int h) {
        surface = new Surface(st);
        decoder.setSurface(surface);
        applyTransform();
    }

    @Override public void onSurfaceTextureSizeChanged(SurfaceTexture st, int w, int h) { applyTransform(); }

    @Override public boolean onSurfaceTextureDestroyed(SurfaceTexture st) {
        decoder.setSurface(null);
        if (surface != null) surface.release();
        surface = null;
        return true;
    }

    @Override public void onSurfaceTextureUpdated(SurfaceTexture st) {
        // la première image de cette liaison est à l'écran : l'écran neutre s'efface
        if (!fresh && expectPicture && client != null) { fresh = true; updateBanner(); }
    }

    @Override public void needKeyFrame() {
        PcClient c = client;
        if (c != null) c.requestKeyFrame();
    }

    @Override public void videoFailed() {
        ui.post(() -> {
            if (client == null) return;
            linkMessage = T("Ce téléphone n'arrive pas à afficher l'image du PC.\nEssayez ☰ puis ⚙ Image : « Fluide (720p) ».",
                    "This phone cannot display the PC picture.\nTry ☰ then ⚙ Picture: “Smooth (720p)”.");
            updateBanner();
        });
    }

    private void applyTransform() {
        if (vt.viewW <= 1 || videoW <= 0) return;
        Matrix m = new Matrix();
        m.setScale(vt.contentW * vt.scale / vt.viewW, vt.contentH * vt.scale / vt.viewH);
        m.postTranslate(vt.tx, vt.ty);
        texture.setTransform(m);
        texture.invalidate();
        updateCursor();
    }

    /** Largeur réelle de l'écran du PC regardé (l'image reçue peut être réduite). */
    private int monitorWidth() {
        if (screen >= 0 && screen < screens.length) {
            String s = screens[screen];
            int x = s.indexOf('x');
            if (x > 0) try { return Integer.parseInt(s.substring(0, x)); } catch (NumberFormatException e) { /* voir ci-dessous */ }
        }
        return videoW;
    }

    private void updateCursor() {
        if (curState != 1 || curBitmap == null || videoW <= 0) { overlay.setCursor(null, 0, 0, 1); return; }
        float s = vt.scale * videoW / Math.max(1, monitorWidth());
        s = Math.max(s, 26 * density / curBitmap.getHeight());           // toujours visible
        overlay.setCursor(curBitmap, vt.screenX(curX) - hotX * s, vt.screenY(curY) - hotY * s, s);
    }

    // ================================================================== gestes et souris

    private final Runnable gestureTick = () -> { gestures.tick(SystemClock.uptimeMillis()); armTimer(); };

    private void armTimer() {
        ui.removeCallbacks(gestureTick);
        long next = gestures.nextTimer();
        if (next >= 0) ui.postAtTime(gestureTick, next);
    }

    private boolean onTouch(View v, MotionEvent e) {
        // sans réponse du PC, les gestes ne sont pas mis en attente : ils partiraient d'un coup au retour
        if (client == null || stale) { gestures.cancel(); return true; }
        if (e.getToolType(0) == MotionEvent.TOOL_TYPE_MOUSE) return mouse(e);
        long t = e.getEventTime();
        int a = e.getActionMasked(), i = e.getActionIndex();
        switch (a) {
            case MotionEvent.ACTION_DOWN:
                // en tactile, un geste parti de la bande noire ne doit pas cliquer au bord de l'écran du PC
                // (le zoom et le déplacement à deux doigts restent possibles partout)
                offImage = gestures.mode == GestureEngine.DIRECT && !onImage(e.getX(), e.getY());
                gestures.down(e.getPointerId(i), e.getX(i), e.getY(i), t);
                break;
            case MotionEvent.ACTION_POINTER_DOWN:
                gestures.down(e.getPointerId(i), e.getX(i), e.getY(i), t);
                break;
            case MotionEvent.ACTION_MOVE:
                for (int k = 0; k < e.getPointerCount(); k++) gestures.move(e.getPointerId(k), e.getX(k), e.getY(k));
                gestures.frame(t);
                break;
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_POINTER_UP:
                gestures.up(e.getPointerId(i), e.getX(i), e.getY(i), t);
                break;
            case MotionEvent.ACTION_CANCEL:
                gestures.cancel();
                break;
            default:
                break;
        }
        armTimer();
        return true;
    }

    /** Vrai si le point touche l'image du PC (avec une petite tolérance pour viser ses bords). */
    private boolean onImage(float x, float y) {
        float m = dp(16);
        return x >= vt.screenX(0) - m && x <= vt.screenX(1) + m && y >= vt.screenY(0) - m && y <= vt.screenY(1) + m;
    }

    /** Souris branchée au téléphone : boutons et position transmis tels quels. */
    private boolean mouse(MotionEvent e) {
        offImage = false;
        pointAt(e.getX(), e.getY());
        int a = e.getActionMasked();
        int now = a == MotionEvent.ACTION_UP || a == MotionEvent.ACTION_CANCEL ? 0 : e.getButtonState();
        if (a == MotionEvent.ACTION_DOWN && now == 0) now = MotionEvent.BUTTON_PRIMARY;
        int[] android = {MotionEvent.BUTTON_PRIMARY, MotionEvent.BUTTON_SECONDARY, MotionEvent.BUTTON_TERTIARY};
        int[] pc = {PcClient.LEFT, PcClient.RIGHT, PcClient.MIDDLE};
        for (int i = 0; i < 3; i++) {
            boolean was = (mouseButtons & android[i]) != 0, is = (now & android[i]) != 0;
            if (was != is) button(pc[i], is);
        }
        mouseButtons = now;
        return true;
    }

    private boolean onMouseMotion(View v, MotionEvent e) {
        if (client == null || stale || !e.isFromSource(InputDevice.SOURCE_MOUSE)) return false;
        offImage = false;
        switch (e.getActionMasked()) {
            case MotionEvent.ACTION_HOVER_MOVE:
                pointAt(e.getX(), e.getY());
                return true;
            case MotionEvent.ACTION_SCROLL: {
                pointAt(e.getX(), e.getY());
                PcClient c = client;
                if (c != null) c.wheel(-1, -1, Math.round(e.getAxisValue(MotionEvent.AXIS_HSCROLL) * 120),
                        Math.round(e.getAxisValue(MotionEvent.AXIS_VSCROLL) * 120));
                return true;
            }
            default:
                return false;
        }
    }

    // ------------------------------------------------------------------ actions demandées par les gestes

    @Override public void pointAt(float x, float y) {
        if (offImage) return;
        curX = vt.normX(x);
        curY = vt.normY(y);
        moved();
    }

    @Override public void moveBy(float dx, float dy) {
        curX = clamp(curX + dx / (vt.contentW * vt.scale), 0, 1);
        curY = clamp(curY + dy / (vt.contentH * vt.scale), 0, 1);
        if (vt.isZoomed()) {
            vt.reveal(curX, curY, dp(56));
            applyTransform();
        }
        moved();
    }

    private void moved() {
        localMoveAt = SystemClock.uptimeMillis();
        PcClient c = client;
        if (c != null) c.mouse(PcClient.MOVE, 0, curX, curY);
        updateCursor();
    }

    @Override public void click(int button) {
        if (offImage) return;
        PcClient c = client;
        if (c != null) c.mouse(PcClient.CLICK, button, curX, curY);
        localMoveAt = SystemClock.uptimeMillis();
    }

    @Override public void button(int button, boolean down) {
        if (offImage && down) return;        // un relâchement passe toujours
        PcClient c = client;
        if (c != null) c.mouse(down ? PcClient.DOWN : PcClient.UP, button, curX, curY);
        localMoveAt = SystemClock.uptimeMillis();
    }

    @Override public void scroll(float dx, float dy) {
        if (offImage) return;
        // l'image suit le doigt, comme sur le téléphone (120 = un cran, environ 100 points de l'écran du PC)
        float k = 1.2f * monitorWidth() / Math.max(1, videoW) / Math.max(0.05f, vt.scale);
        wheelX -= dx * k;
        wheelY += dy * k;
        int sx = (int) (wheelX / 30) * 30, sy = (int) (wheelY / 30) * 30;
        if (sx == 0 && sy == 0) return;
        wheelX -= sx;
        wheelY -= sy;
        PcClient c = client;
        if (c != null) c.wheel(-1, -1, sx, sy);
    }

    @Override public void zoom(float factor, float fx, float fy) {
        vt.zoom(factor, fx, fy);
        applyTransform();
    }

    @Override public void pan(float dx, float dy) {
        vt.pan(dx, dy);
        applyTransform();
    }

    @Override public boolean zoomed() { return vt.isZoomed(); }

    @Override public void haptic() { if (!offImage) overlay.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS); }

    // ================================================================== clavier

    @Override public void text(String s) {
        PcClient c = client;
        if (c == null) return;
        c.text(s, mods);
        usedModifiers();
    }

    @Override public void key(int vk) { sendKey(vk, 0); }

    /** Clavier branché au téléphone (USB, Bluetooth). */
    @Override public boolean dispatchKeyEvent(KeyEvent e) {
        InputDevice d = e.getDevice();
        int code = e.getKeyCode();
        boolean physical = d != null && !d.isVirtual() && (d.getSources() & InputDevice.SOURCE_KEYBOARD) == InputDevice.SOURCE_KEYBOARD
                && d.getKeyboardType() == InputDevice.KEYBOARD_TYPE_ALPHABETIC;
        if (code == KeyEvent.KEYCODE_BACK && e.isFromSource(InputDevice.SOURCE_MOUSE)) return true;
        PcClient c = client;
        if (!physical || c == null || code == KeyEvent.KEYCODE_BACK || code == KeyEvent.KEYCODE_VOLUME_UP
                || code == KeyEvent.KEYCODE_VOLUME_DOWN || code == KeyEvent.KEYCODE_HOME) return super.dispatchKeyEvent(e);
        physicalKey(c, e);
        return true;
    }

    private void physicalKey(PcClient c, KeyEvent e) {
        int code = e.getKeyCode();
        boolean down = e.getAction() == KeyEvent.ACTION_DOWN;
        if (!down && e.getAction() != KeyEvent.ACTION_UP) return;
        // une touche enfoncée sur le PC est toujours relâchée, même si Ctrl a été lâché avant elle
        if (!down && held.indexOfKey(code) >= 0) {
            c.keyState(held.get(code), false);
            held.delete(code);
            return;
        }
        // un caractère imprimable est envoyé tel quel (la disposition du clavier du PC ne compte pas)
        boolean altGr = (e.getMetaState() & KeyEvent.META_ALT_RIGHT_ON) != 0;
        int u = e.getUnicodeChar(altGr ? e.getMetaState() : e.getMetaState() & ~(KeyEvent.META_CTRL_MASK | KeyEvent.META_ALT_MASK | KeyEvent.META_META_MASK));
        boolean shortcut = (e.isCtrlPressed() || e.isMetaPressed() || e.isAltPressed()) && !altGr;
        if (!shortcut && u < 0) {            // ^ ¨ ´ ` : se combine avec la lettre suivante
            if (down) deadAccent = u & KeyCharacterMap.COMBINING_ACCENT_MASK;
            return;
        }
        if (!shortcut && u >= 32 && !Character.isISOControl(u)) {
            if (down) c.text(accented(u), 0);
            return;
        }
        if (code == KeyEvent.KEYCODE_ALT_RIGHT) return;           // AltGr : déjà compris dans le caractère
        int vk = KeyMap.any(code);
        if (vk != 0) {
            c.keyState(vk, down);
            if (down) {
                held.put(code, vk);
                if (!KeyEvent.isModifierKey(code)) deadAccent = 0;
            }
        } else if (down && shortcut) {
            // ponctuation avec Ctrl/Alt/Windows (Ctrl et -, Ctrl et =…) : le PC cherche la touche qui donne ce caractère
            int plain = e.getUnicodeChar(0);
            if (plain < 32) return;
            c.text(new String(Character.toChars(plain)), (e.isCtrlPressed() ? PcClient.MOD_CTRL : 0) | (e.isAltPressed() ? PcClient.MOD_ALT : 0)
                    | (e.isShiftPressed() ? PcClient.MOD_SHIFT : 0) | (e.isMetaPressed() ? PcClient.MOD_WIN : 0));
            // le PC vient de relâcher ces modificateurs : les renfoncer s'ils sont toujours tenus
            for (int i = 0; i < held.size(); i++) {
                int k = held.valueAt(i);
                if (k >= 0xA0 && k <= 0xA5 || k == KeyMap.WIN || k == 0x5C) c.keyState(k, true);
            }
        }
    }

    private String accented(int u) {
        int accent = deadAccent;
        deadAccent = 0;
        if (accent == 0) return new String(Character.toChars(u));
        int both = KeyCharacterMap.getDeadChar(accent, u);
        return both != 0 ? new String(Character.toChars(both)) : new String(Character.toChars(accent)) + new String(Character.toChars(u));
    }

    @Override public void onBackPressed() {
        if (toolbar.getVisibility() == View.VISIBLE) showToolbar(false);
        else if (keyBar.getVisibility() == View.VISIBLE) toggleKeyBar();
        else if (SystemClock.uptimeMillis() - backAt < 2500) finish();
        else {
            backAt = SystemClock.uptimeMillis();
            toast(T("Appuyez encore sur Retour pour quitter la commande du PC", "Press Back again to leave PC control"));
        }
    }
    private long backAt = -10000;

    // ================================================================== chiffres

    private final Runnable everySecond = new Runnable() {
        @Override public void run() {
            ui.postDelayed(this, 1000);
            long now = SystemClock.uptimeMillis();
            long bytes = rxBytes;
            int rendered = decoder.rendered;
            if (lastTick > 0) {
                float dt = Math.max(1, now - lastTick) / 1000f;
                shownFps = Math.round((rendered - lastRendered) / dt);
                shownMbit = (bytes - lastBytes) * 8 / dt / 1e6f;
            }
            lastTick = now;
            lastBytes = bytes;
            lastRendered = rendered;
            PcClient c = client;
            boolean quiet = c != null && c.silenceMs() > 4500;
            if (quiet != stale) {
                stale = quiet;
                if (quiet) { DiagLog.w("plus de réponse du PC"); gestures.cancel(); }
                updateBanner();
            }
            if (showStats) updateStats();
            if (++ticks % 10 == 0 && client != null)
                DiagLog.w(String.format(Locale.ROOT, "diag : %dx%d, %d i/s, %.2f Mbit/s, latence %d ms, images perdues %d, son perdu %d, coupures son %d, zoom %.2f",
                        videoW, videoH, shownFps, shownMbit, rtt, decoder.dropped, audio.dropped, audio.underruns, vt.scale / vt.fitScale()));
        }
    };

    private void updateStats() {
        if (client == null) { overlay.setStats(null); return; }
        overlay.setStats(String.format(Locale.ROOT, "%s  %dx%d  %d i/s  %.1f Mbit/s  %d ms\n%s, %s\n%s  " + T("perdues ", "dropped ") + "%d/%d",
                pcName, videoW, videoH, shownFps, shownMbit, rtt, captureName, encoderName, decoder.name, decoder.dropped, audio.dropped));
    }

    // ================================================================== outils

    private int dp(float v) { return Math.round(v * density); }

    private static float clamp(float v, float min, float max) { return Math.max(min, Math.min(Math.max(min, max), v)); }

    /** Fond arrondi d'un bouton, avec l'effet d'appui. */
    private static RippleDrawable round(int color, float radius) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(radius);
        return new RippleDrawable(ColorStateList.valueOf(Color.argb(110, 255, 255, 255)), d, null);
    }

    private static FrameLayout.LayoutParams match() {
        return new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT);
    }
}
