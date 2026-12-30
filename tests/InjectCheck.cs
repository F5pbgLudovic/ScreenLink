using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ScreenLinkPC;

/// <summary>
/// Essai réel de la souris et du clavier envoyés par le téléphone (classe Injector), uniquement dans une fenêtre d'essai.
/// Ne démarre que si personne n'a touché au PC depuis N secondes, et abandonne au moindre doute
/// (souris déplacée, autre fenêtre sous le pointeur ou active).
/// Arguments : [secondes d'inactivité exigées] [attente maximale en secondes]
/// </summary>
static class InjectCheck
{
    [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public uint cbSize, dwTime; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    static uint IdleMs()
    {
        LASTINPUTINFO i = new LASTINPUTINFO();
        i.cbSize = 8;
        GetLastInputInfo(ref i);
        return (uint)Environment.TickCount - i.dwTime;
    }

    sealed class Target : Form, IMessageFilter
    {
        public readonly RichTextBox Box = new RichTextBox();
        public readonly Panel Pad = new Panel();
        public readonly List<string> Seen = new List<string>();

        public Target()
        {
            Text = "ScreenLink - essai de saisie (se ferme tout seul)";
            StartPosition = FormStartPosition.Manual;
            Location = new Point(300, 200);
            ClientSize = new Size(600, 360);
            TopMost = true;
            KeyPreview = true;
            Box.SetBounds(0, 0, 600, 160);
            Box.DetectUrls = false;
            Pad.SetBounds(0, 160, 600, 200);
            Pad.BackColor = Color.SteelBlue;
            Controls.Add(Box);
            Controls.Add(Pad);
            Pad.MouseDown += delegate(object s, MouseEventArgs e) { Seen.Add("down " + e.Button + " " + e.X + "," + e.Y); };
            Pad.MouseUp += delegate(object s, MouseEventArgs e) { Seen.Add("up " + e.Button + " " + e.X + "," + e.Y); };
            Pad.MouseDoubleClick += delegate(object s, MouseEventArgs e) { Seen.Add("double " + e.Button); };
            KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode >= Keys.F1 && e.KeyCode <= Keys.F12 || e.Control || e.Alt) Seen.Add("touche " + e.KeyData);
            };
            Application.AddMessageFilter(this);
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg == 0x020A) Seen.Add("molette " + (short)((long)m.WParam >> 16));
            if (m.Msg == 0x020E) Seen.Add("molette horizontale " + (short)((long)m.WParam >> 16));
            return false;
        }
    }

    static Target form;
    static MonitorDesc monitor;
    static POINT expected;
    static int failures;

    static void Result(string what, bool ok, string detail)
    {
        if (!ok) failures++;
        Console.WriteLine((ok ? "OK     " : "ÉCHEC  ") + what + (detail.Length > 0 ? " : " + detail : ""));
    }

    static void Abort(string why) { throw new OperationCanceledException(why); }

    static void CheckMouse()
    {
        POINT p;
        GetCursorPos(out p);
        if (Math.Abs(p.X - expected.X) > 2 || Math.Abs(p.Y - expected.Y) > 2) Abort("la souris a bougé (" + p.X + "," + p.Y + " au lieu de " + expected.X + "," + expected.Y + ")");
    }

    /// <summary>Déplace la souris sur un point de la fenêtre d'essai et vérifie qu'elle est bien dessus.</summary>
    static void MoveTo(Control c, int x, int y)
    {
        Point s = (Point)form.Invoke(new Func<Point>(delegate { return c.PointToScreen(new Point(x, y)); }));
        Injector.Move(monitor, (s.X - monitor.X) / (float)(monitor.W - 1), (s.Y - monitor.Y) / (float)(monitor.H - 1));
        Thread.Sleep(80);
        expected.X = s.X;
        expected.Y = s.Y;
        CheckMouse();
        uint pid;
        GetWindowThreadProcessId(WindowFromPoint(expected), out pid);
        if (pid != Process.GetCurrentProcess().Id) Abort("une autre fenêtre est sous la souris");
    }

    static void Click(int button)
    {
        CheckMouse();
        Injector.Button(button, true);
        Thread.Sleep(30);
        Injector.Button(button, false);
        Thread.Sleep(150);
    }

    static void CheckFocus()
    {
        IntPtr h = (IntPtr)form.Invoke(new Func<IntPtr>(delegate { return form.Handle; }));
        if (GetForegroundWindow() != h) Abort("la fenêtre d'essai n'est plus au premier plan");
    }

    static void Type(string s, int mods) { CheckFocus(); Injector.Text(s, mods); Thread.Sleep(350); }
    static void Press(int vk, int mods) { CheckFocus(); Injector.Press(vk, mods); Thread.Sleep(200); }
    static string BoxText() { return (string)form.Invoke(new Func<string>(delegate { return form.Box.Text; })); }
    static string[] Events() { return (string[])form.Invoke(new Func<string[]>(delegate { string[] e = form.Seen.ToArray(); form.Seen.Clear(); return e; })); }

    static void Run()
    {
        try
        {
            Thread.Sleep(700);
            // clavier
            MoveTo(form.Box, 300, 80);
            Click(Injector.LEFT);
            CheckFocus();
            string phrase = "héllo € — ça marche ✓ 123 @#{}";
            Type(phrase, 0);
            Result("texte avec accents et symboles", BoxText() == phrase, BoxText());
            Press('A', Injector.MOD_CTRL);
            Type("x", 0);
            Result("Ctrl+A puis remplacement", BoxText() == "x", BoxText());
            Press(0x0D, 0);
            Type("fin", 0);
            Result("Entrée", BoxText() == "x\nfin", BoxText().Replace("\n", "\\n"));
            Press(0x08, 0);
            Result("Retour arrière", BoxText() == "x\nfi", BoxText().Replace("\n", "\\n"));
            Events();
            Press(0x74, 0);
            Press('K', Injector.MOD_CTRL | Injector.MOD_SHIFT);
            string keys = string.Join(" | ", Events());
            Result("F5 et Ctrl+Maj+K", keys.Contains("F5") && keys.Contains("K, Shift, Control"), keys);

            // souris
            MoveTo(form.Pad, 100, 50);
            Events();
            Click(Injector.LEFT);
            string ev = string.Join(" | ", Events());
            Result("clic gauche au bon endroit", ev == "down Left 100,50 | up Left 100,50", ev);
            Thread.Sleep(600);
            MoveTo(form.Pad, 220, 70);
            Click(Injector.RIGHT);
            ev = string.Join(" | ", Events());
            Result("clic droit", ev == "down Right 220,70 | up Right 220,70", ev);
            Thread.Sleep(600);
            MoveTo(form.Pad, 400, 90);
            Events();
            Click(Injector.LEFT);
            Click(Injector.LEFT);
            ev = string.Join(" | ", Events());
            Result("double-clic", ev.Contains("double Left"), ev);
            MoveTo(form.Pad, 300, 100);
            Events();
            Injector.Wheel(0, -240);
            Thread.Sleep(250);
            Injector.Wheel(120, 0);
            Thread.Sleep(250);
            ev = string.Join(" | ", Events());
            Result("molette verticale et horizontale", ev.Contains("molette -240") && ev.Contains("molette horizontale 120"), ev);
            Thread.Sleep(600);
            MoveTo(form.Pad, 50, 80);
            Events();
            Injector.Button(Injector.LEFT, true);
            Thread.Sleep(80);
            MoveTo(form.Pad, 320, 140);
            Injector.Button(Injector.LEFT, false);
            Thread.Sleep(200);
            ev = string.Join(" | ", Events());
            Result("glisser-déposer", ev == "down Left 50,80 | up Left 320,140", ev);
            Injector.Button(Injector.LEFT, true);
            Injector.ReleaseAll();
            Thread.Sleep(200);
            ev = string.Join(" | ", Events());
            Result("relâchement à la déconnexion", ev.Contains("up Left"), ev);

            // plusieurs écrans : la souris arrive-t-elle au centre de chacun ? (aucun clic)
            POINT back = expected;
            foreach (MonitorDesc m in Screens.All())
            {
                CheckMouse();
                Injector.Move(m, 0.5f, 0.5f);
                Thread.Sleep(80);
                expected.X = m.X + (int)Math.Round(0.5 * (m.W - 1));
                expected.Y = m.Y + (int)Math.Round(0.5 * (m.H - 1));
                POINT p;
                GetCursorPos(out p);
                Result("centre de " + m.Device + " " + m.W + "x" + m.H, Math.Abs(p.X - expected.X) <= 1 && Math.Abs(p.Y - expected.Y) <= 1,
                       p.X + "," + p.Y + " (attendu " + expected.X + "," + expected.Y + ")");
            }
            Injector.Move(monitor, (back.X - monitor.X) / (float)(monitor.W - 1), (back.Y - monitor.Y) / (float)(monitor.H - 1));
        }
        catch (OperationCanceledException e) { Console.WriteLine("ABANDON : " + e.Message); failures = -1; Injector.ReleaseAll(); }
        catch (Exception e) { Console.WriteLine("ERREUR : " + e); failures++; Injector.ReleaseAll(); }
        form.BeginInvoke((MethodInvoker)form.Close);
    }

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        int need = args.Length > 0 ? int.Parse(args[0]) : 60, wait = args.Length > 1 ? int.Parse(args[1]) : 0;
        Screens.MakeThreadDpiAware();
        DateTime end = DateTime.UtcNow.AddSeconds(wait);
        while (IdleMs() < need * 1000u)
        {
            if (DateTime.UtcNow >= end) { Console.WriteLine("ABANDON : le PC est utilisé (inactif depuis " + IdleMs() / 1000 + " s, " + need + " exigées)"); return 3; }
            Thread.Sleep(1000);
        }
        foreach (MonitorDesc m in Screens.All()) if (m.Primary) monitor = m;
        POINT before;
        GetCursorPos(out before);
        form = new Target();
        form.Shown += delegate
        {
            SetForegroundWindow(form.Handle);
            Thread t = new Thread(delegate() { Screens.MakeThreadDpiAware(); Run(); });
            t.IsBackground = true;
            t.Start();
        };
        Application.Run(form);
        if (failures >= 0) Injector.Move(monitor, (before.X - monitor.X) / (float)(monitor.W - 1), (before.Y - monitor.Y) / (float)(monitor.H - 1));
        Console.WriteLine(failures == 0 ? "Tout est correct." : failures < 0 ? "Essai interrompu." : failures + " échec(s).");
        return failures == 0 ? 0 : 1;
    }
}
