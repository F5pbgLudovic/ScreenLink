package fr.f5pbg.screenlink;

import android.content.Context;
import android.text.InputType;
import android.view.KeyEvent;
import android.view.View;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputConnection;
import android.view.inputmethod.InputMethodManager;

/**
 * Récepteur du clavier du téléphone : tout ce qui est tapé part directement au PC,
 * y compris les corrections que le clavier fait sur le mot en cours.
 */
final class PcKeyboardView extends View {
    interface Typing {
        /** Texte tapé (accents, symboles, émoticônes compris). */
        void text(String s);
        /** Touche spéciale (code virtuel Windows). */
        void key(int vk);
    }

    private final Typing typing;
    private boolean editing;                 // champ de saisie seulement tant que le clavier est ouvert

    PcKeyboardView(Context c, Typing typing) {
        super(c);
        this.typing = typing;
        setFocusable(true);
        setFocusableInTouchMode(true);
    }

    /**
     * Ouvre ou ferme la saisie. Fermée, le clavier n'a plus de champ : sans cela Gboard, en mode
     * flottant, se rouvre tout seul à chaque rotation de l'écran.
     */
    void setEditing(boolean on) {
        if (editing == on) return;
        editing = on;
        ((InputMethodManager) getContext().getSystemService(Context.INPUT_METHOD_SERVICE)).restartInput(this);
    }

    @Override public boolean onCheckIsTextEditor() { return editing; }

    /** Claviers qui passent par les touches ordinaires plutôt que par la saisie de texte. */
    @Override public boolean onKeyDown(int code, KeyEvent e) {
        int vk = KeyMap.special(code);
        if (vk != 0) {
            typing.key(vk);
            return true;
        }
        int u = e.getUnicodeChar();
        if (u < 32) return super.onKeyDown(code, e);      // Retour, volume…
        typing.text(new String(Character.toChars(u)));
        return true;
    }

    @Override public InputConnection onCreateInputConnection(EditorInfo out) {
        if (!editing) return null;
        // « mot de passe visible » : le clavier envoie les lettres une à une, sans correction automatique
        out.inputType = InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
                | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS;
        out.imeOptions = EditorInfo.IME_FLAG_NO_FULLSCREEN | EditorInfo.IME_FLAG_NO_EXTRACT_UI
                | EditorInfo.IME_ACTION_NONE;
        return new Connection();
    }

    private final class Connection extends BaseInputConnection {
        private String composing = "";

        Connection() { super(PcKeyboardView.this, false); }

        /** Remplace le mot en cours (déjà envoyé au PC) par s : retour arrière puis la suite. */
        private void replace(String s) {
            int common = 0, max = Math.min(composing.length(), s.length());
            while (common < max && composing.charAt(common) == s.charAt(common)) common++;
            if (common > 0 && Character.isHighSurrogate(composing.charAt(common - 1))) common--;
            for (int i = composing.codePointCount(common, composing.length()); i > 0; i--) typing.key(KeyMap.BACKSPACE);
            if (s.length() > common) typing.text(s.substring(common));
        }

        @Override public boolean commitText(CharSequence text, int newCursorPosition) {
            replace(text.toString());
            composing = "";
            return true;
        }

        @Override public boolean setComposingText(CharSequence text, int newCursorPosition) {
            replace(text.toString());
            composing = text.toString();
            return true;
        }

        @Override public boolean finishComposingText() {
            composing = "";
            return true;
        }

        @Override public boolean setComposingRegion(int start, int end) { return true; }

        @Override public boolean deleteSurroundingText(int before, int after) {
            composing = "";
            for (int i = 0; i < Math.min(before, 200); i++) typing.key(KeyMap.BACKSPACE);
            for (int i = 0; i < Math.min(after, 200); i++) typing.key(KeyMap.DELETE);
            return true;
        }

        @Override public boolean deleteSurroundingTextInCodePoints(int before, int after) {
            return deleteSurroundingText(before, after);
        }

        @Override public boolean performEditorAction(int action) {
            composing = "";
            typing.key(KeyMap.ENTER);
            return true;
        }

        @Override public boolean sendKeyEvent(KeyEvent e) {
            if (e.getAction() != KeyEvent.ACTION_DOWN) return true;
            composing = "";
            int vk = KeyMap.special(e.getKeyCode());
            if (vk != 0) typing.key(vk);
            else {
                int u = e.getUnicodeChar();
                if (u >= 32) typing.text(new String(Character.toChars(u)));
            }
            return true;
        }
    }
}
