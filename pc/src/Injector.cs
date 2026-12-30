using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace ScreenLinkPC
{
    /// <summary>Exécute sur le PC la souris et le clavier envoyés par le téléphone (SendInput).</summary>
    static class Injector
    {
        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public uint type; public InputUnion u; }

        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint type);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern short VkKeyScan(char ch);
        [DllImport("user32.dll")] static extern bool LockWorkStation();

        public const int LEFT = 1, RIGHT = 2, MIDDLE = 3;
        public const int MOD_CTRL = 1, MOD_ALT = 2, MOD_SHIFT = 4, MOD_WIN = 8;

        /// <summary>Essais : les commandes sont notées dans le journal au lieu d'être exécutées.</summary>
        public static bool DryRun;

        static readonly object lk = new object();
        static readonly List<int> keysDown = new List<int>();
        static readonly List<int> buttonsDown = new List<int>();

        static void Send(INPUT i)
        {
            INPUT[] a = new INPUT[] { i };
            SendInput(1, a, Marshal.SizeOf(typeof(INPUT)));
        }

        static INPUT Mouse(uint flags, int dx, int dy, int data)
        {
            INPUT i = new INPUT();
            i.type = 0;
            i.u.mi.dwFlags = flags; i.u.mi.dx = dx; i.u.mi.dy = dy; i.u.mi.mouseData = (uint)data;
            return i;
        }

        /// <summary>Position du curseur : (nx, ny) de 0 à 1 sur l'écran donné.</summary>
        public static void Move(MonitorDesc m, float nx, float ny)
        {
            int x = m.X + (int)Math.Round(Clamp(nx) * (m.W - 1)), y = m.Y + (int)Math.Round(Clamp(ny) * (m.H - 1));
            if (DryRun) { Log.W("essai : souris " + x + "," + y); return; }
            int vx = GetSystemMetrics(76), vy = GetSystemMetrics(77), vw = GetSystemMetrics(78), vh = GetSystemMetrics(79);
            int ax = (int)Math.Ceiling((x - vx) * 65535.0 / Math.Max(1, vw - 1));
            int ay = (int)Math.Ceiling((y - vy) * 65535.0 / Math.Max(1, vh - 1));
            Send(Mouse(0x0001 | 0x8000 | 0x4000, ax, ay, 0));             // MOVE | ABSOLUTE | VIRTUALDESK
        }

        static float Clamp(float f) { return float.IsNaN(f) ? 0 : f < 0 ? 0 : f > 1 ? 1 : f; }

        public static void Button(int button, bool down)
        {
            lock (lk)
            {
                if (down) { if (buttonsDown.Contains(button)) return; buttonsDown.Add(button); }
                else { if (!buttonsDown.Contains(button)) return; buttonsDown.Remove(button); }
            }
            if (DryRun) { Log.W("essai : bouton " + button + (down ? " appuyé" : " relâché")); return; }
            int b = button;
            // boutons inversés (gaucher) : « toucher » doit rester le clic principal
            if (GetSystemMetrics(23) != 0) b = b == LEFT ? RIGHT : b == RIGHT ? LEFT : b;
            uint f = b == LEFT ? (down ? 0x0002u : 0x0004u) : b == RIGHT ? (down ? 0x0008u : 0x0010u) : (down ? 0x0020u : 0x0040u);
            Send(Mouse(f, 0, 0, 0));
        }

        /// <summary>Molette : 120 = un cran ; dy positif = vers le haut, dx positif = vers la droite.</summary>
        public static void Wheel(int dx, int dy)
        {
            if (DryRun) { Log.W("essai : molette " + dx + "," + dy); return; }
            if (dy != 0) Send(Mouse(0x0800, 0, 0, dy));
            if (dx != 0) Send(Mouse(0x1000, 0, 0, dx));
        }

        static bool Extended(int vk)
        {
            return (vk >= 0x21 && vk <= 0x28) || vk == 0x2D || vk == 0x2E || vk == 0x5B || vk == 0x5C || vk == 0x5D
                   || vk == 0x2C || vk == 0x6F || vk == 0x90 || vk == 0xA3 || vk == 0xA5;
        }

        static void RawKey(int vk, bool down)
        {
            INPUT i = new INPUT();
            i.type = 1;
            i.u.ki.wVk = (ushort)vk;
            i.u.ki.wScan = (ushort)MapVirtualKey((uint)vk, 0);
            i.u.ki.dwFlags = (Extended(vk) ? 1u : 0u) | (down ? 0u : 2u);
            Send(i);
        }

        public static void Key(int vk, bool down)
        {
            lock (lk)
            {
                if (down) { if (!keysDown.Contains(vk)) keysDown.Add(vk); }
                else keysDown.Remove(vk);
            }
            if (DryRun) { Log.W("essai : touche 0x" + vk.ToString("X2") + (down ? " appuyée" : " relâchée")); return; }
            RawKey(vk, down);
        }

        static readonly int[] ModKeys = { 0x11, 0x12, 0x10, 0x5B };      // Ctrl, Alt, Maj, Windows

        /// <summary>Frappe complète d'une touche, avec d'éventuels modificateurs.</summary>
        public static void Press(int vk, int mods)
        {
            for (int i = 0; i < 4; i++) if ((mods & (1 << i)) != 0) Key(ModKeys[i], true);
            Key(vk, true);
            Key(vk, false);
            for (int i = 3; i >= 0; i--) if ((mods & (1 << i)) != 0) Key(ModKeys[i], false);
        }

        /// <summary>Texte tapé sur le clavier du téléphone. Avec Ctrl/Alt/Windows, chaque caractère devient un raccourci.</summary>
        public static void Text(string s, int mods)
        {
            if (DryRun) { Log.W("essai : texte « " + s + " » mods " + mods); return; }
            foreach (char c in s)
            {
                if (c == '\n') { Press(0x0D, mods); continue; }
                if (c == '\t') { Press(0x09, mods); continue; }
                if ((mods & (MOD_CTRL | MOD_ALT | MOD_WIN)) != 0)
                {
                    short k = VkKeyScan(char.ToLower(c));
                    if (k != -1) { Press(k & 0xFF, mods); continue; }
                }
                INPUT d = new INPUT();
                d.type = 1; d.u.ki.wScan = c; d.u.ki.dwFlags = 4;                 // KEYEVENTF_UNICODE
                Send(d);
                d.u.ki.dwFlags = 4 | 2;
                Send(d);
            }
        }

        /// <summary>Relâche tout ce qui est resté enfoncé (connexion coupée en plein glissement, par exemple).</summary>
        public static void ReleaseAll()
        {
            int[] k, b;
            lock (lk) { k = keysDown.ToArray(); b = buttonsDown.ToArray(); }
            foreach (int x in b) Button(x, false);
            foreach (int x in k) Key(x, false);
        }

        /// <summary>Petit mouvement : réveille l'écran s'il est éteint.</summary>
        public static void Nudge()
        {
            if (DryRun) return;
            Send(Mouse(0x0001, 1, 0, 0));
            Send(Mouse(0x0001, -1, 0, 0));
        }

        public static void Lock() { if (DryRun) Log.W("essai : verrouillage"); else LockWorkStation(); }
    }

    /// <summary>Presse-papiers de Windows (nécessite un fil STA).</summary>
    static class Clip
    {
        static void Sta(ThreadStart f)
        {
            Thread t = new Thread(f);
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join(3000);
        }

        public static string Get()
        {
            string r = "";
            Sta(delegate { try { if (Clipboard.ContainsText()) r = Clipboard.GetText(); } catch (Exception e) { Log.W("Presse-papiers : " + e.Message); } });
            return r;
        }

        public static void Set(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            Sta(delegate { try { Clipboard.SetDataObject(s, true, 8, 60); } catch (Exception e) { Log.W("Presse-papiers : " + e.Message); } });
        }
    }

    /// <summary>État du bureau : écran verrouillé ou demande d'autorisation (UAC), fenêtre administrateur au premier plan.</summary>
    static class Desktop
    {
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder info, int len, out int needed);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int cls, out int info, int len, out int ret);
        [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);

        /// <summary>Vrai sur l'écran de verrouillage, l'écran de connexion ou une demande UAC : ni image ni commande possibles.</summary>
        public static bool Secure()
        {
            IntPtr d = OpenInputDesktop(0, false, 0x0001);
            if (d == IntPtr.Zero) return true;
            StringBuilder name = new StringBuilder(128);
            int n;
            bool ok = GetUserObjectInformation(d, 2, name, name.Capacity * 2, out n);
            CloseDesktop(d);
            return ok && !string.Equals(name.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        }

        public static readonly bool Elevated = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        /// <summary>La fenêtre active appartient à un programme administrateur : Windows bloquera la souris et le clavier.</summary>
        public static bool ForegroundBlocksInput()
        {
            if (Elevated) return false;
            IntPtr w = GetForegroundWindow();
            if (w == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(w, out pid);
            if (pid == 0) return false;
            IntPtr p = OpenProcess(0x1000, false, pid);                       // PROCESS_QUERY_LIMITED_INFORMATION
            if (p == IntPtr.Zero) return true;
            try
            {
                IntPtr token;
                if (!OpenProcessToken(p, 0x0008, out token)) return true;     // TOKEN_QUERY
                try
                {
                    int elevated, len;
                    return GetTokenInformation(token, 20, out elevated, 4, out len) && elevated != 0;   // TokenElevation
                }
                finally { CloseHandle(token); }
            }
            finally { CloseHandle(p); }
        }
    }

    sealed class CursorShape
    {
        public int W, H, HotX, HotY;
        public int[] Argb;
    }

    /// <summary>Suit le curseur de la souris pour le dessiner sur le téléphone (il n'est pas dans l'image capturée).</summary>
    sealed class CursorTracker
    {
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] struct CURSORINFO { public int cbSize, flags; public IntPtr hCursor; public POINT pos; }
        [StructLayout(LayoutKind.Sequential)] struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [StructLayout(LayoutKind.Sequential)] struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CURSORINFO ci);
        [DllImport("user32.dll")] static extern IntPtr CopyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr h, out ICONINFO info);
        [DllImport("user32.dll")] static extern bool DrawIconEx(IntPtr dc, int x, int y, IntPtr icon, int w, int h, uint step, IntPtr brush, uint flags);
        [DllImport("gdi32.dll")] static extern int GetObject(IntPtr h, int size, ref BITMAP bm);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool PatBlt(IntPtr dc, int x, int y, int w, int h, uint rop);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);

        IntPtr last;
        bool first = true, lastVisible;
        float lastX = -10, lastY = -10;

        /// <summary>Retourne vrai si la position ou la visibilité a changé ; shape est non nul si la forme a changé.</summary>
        public bool Poll(MonitorDesc m, out float nx, out float ny, out bool visible, out CursorShape shape)
        {
            shape = null;
            nx = lastX; ny = lastY; visible = false;
            CURSORINFO ci = new CURSORINFO();
            ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
            if (!GetCursorInfo(ref ci)) return false;
            visible = (ci.flags & 1) != 0 && ci.pos.X >= m.X && ci.pos.X < m.X + m.W && ci.pos.Y >= m.Y && ci.pos.Y < m.Y + m.H;
            nx = (ci.pos.X - m.X) / (float)Math.Max(1, m.W - 1);
            ny = (ci.pos.Y - m.Y) / (float)Math.Max(1, m.H - 1);
            if (ci.hCursor != last && ci.hCursor != IntPtr.Zero)
            {
                last = ci.hCursor;
                try { shape = Render(ci.hCursor); } catch (Exception e) { Log.W("Curseur : " + e.Message); }
            }
            bool changed = first || visible != lastVisible || (visible && (nx != lastX || ny != lastY));
            first = false; lastVisible = visible; lastX = nx; lastY = ny;
            return changed;
        }

        public void Forget() { last = IntPtr.Zero; first = true; }

        static CursorShape Render(IntPtr hCursor)
        {
            IntPtr icon = CopyIcon(hCursor);
            if (icon == IntPtr.Zero) return null;
            ICONINFO ii;
            if (!GetIconInfo(icon, out ii)) { DestroyIcon(icon); return null; }
            try
            {
                BITMAP bm = new BITMAP();
                GetObject(ii.hbmColor != IntPtr.Zero ? ii.hbmColor : ii.hbmMask, Marshal.SizeOf(typeof(BITMAP)), ref bm);
                int w = bm.bmWidth, h = ii.hbmColor != IntPtr.Zero ? bm.bmHeight : bm.bmHeight / 2;
                if (w <= 0 || h <= 0 || w > 256 || h > 256) return null;
                int[] onBlack = Draw(icon, w, h, 0x00000042), onWhite = Draw(icon, w, h, 0x00FF0062);
                CursorShape s = new CursorShape();
                s.W = w; s.H = h; s.HotX = ii.xHotspot; s.HotY = ii.yHotspot;
                s.Argb = new int[w * h];
                bool[] inverted = new bool[w * h];
                for (int i = 0; i < w * h; i++)
                {
                    int br = (onBlack[i] >> 16) & 255, bg = (onBlack[i] >> 8) & 255, bb = onBlack[i] & 255;
                    int wr = (onWhite[i] >> 16) & 255, wg = (onWhite[i] >> 8) & 255, wb = onWhite[i] & 255;
                    int diff = ((wr - br) + (wg - bg) + (wb - bb)) / 3;
                    if (diff < -64) { s.Argb[i] = unchecked((int)0xFF000000); inverted[i] = true; continue; }   // pixel « inversé » (curseur texte)
                    int a = Math.Max(0, Math.Min(255, 255 - diff));
                    if (a == 0) continue;
                    s.Argb[i] = (a << 24) | (Math.Min(255, br * 255 / a) << 16) | (Math.Min(255, bg * 255 / a) << 8) | Math.Min(255, bb * 255 / a);
                }
                // liseré blanc autour des pixels inversés pour qu'ils restent visibles sur fond sombre
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        if ((s.Argb[y * w + x] >> 24) != 0) continue;
                        if ((x > 0 && inverted[y * w + x - 1]) || (x < w - 1 && inverted[y * w + x + 1]) ||
                            (y > 0 && inverted[(y - 1) * w + x]) || (y < h - 1 && inverted[(y + 1) * w + x]))
                            s.Argb[y * w + x] = unchecked((int)0xFFFFFFFF);
                    }
                return s;
            }
            finally
            {
                if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                DestroyIcon(icon);
            }
        }

        static int[] Draw(IntPtr icon, int w, int h, uint fill)
        {
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
            bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
            IntPtr bits;
            IntPtr dib = CreateDIBSection(dc, ref bi, 0, out bits, IntPtr.Zero, 0);
            IntPtr old = SelectObject(dc, dib);
            PatBlt(dc, 0, 0, w, h, fill);
            DrawIconEx(dc, 0, 0, icon, w, h, 0, IntPtr.Zero, 3);
            GdiFlush();
            int[] px = new int[w * h];
            Marshal.Copy(bits, px, 0, px.Length);
            SelectObject(dc, old);
            DeleteObject(dib);
            DeleteDC(dc);
            return px;
        }
    }
}
