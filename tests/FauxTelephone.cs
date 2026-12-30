// Faux téléphone pour essayer la fenêtre du PC sans téléphone : parle le protocole de l'application, envoie une
// image dessinée (encodée par l'encodeur du PC) et note ce qu'il reçoit. Compilé par tests\fenetre.ps1.
//   FauxTelephone.exe port code dossier
//   dossier\recu.txt : commandes reçues ; fichier dossier\veille : l'écran s'éteint ; dossier\muet : plus aucune réponse
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ScreenLinkPC
{
    static class FauxTelephone
    {
        static readonly int W = 720, H = 1600;
        static string dir;
        static volatile bool awake = true, open;
        static NetworkStream ns;
        static readonly object noteLock = new object(), sendLock = new object();

        static void Note(string s) { lock (noteLock) File.AppendAllText(Path.Combine(dir, "recu.txt"), s + "\r\n", Encoding.UTF8); }
        static bool Muted { get { return File.Exists(Path.Combine(dir, "muet")); } }

        static void Send(int type, byte[] p)
        {
            if (Muted) return;
            byte[] k = new byte[5 + p.Length];
            k[0] = (byte)type;
            k[1] = (byte)(p.Length >> 24); k[2] = (byte)(p.Length >> 16); k[3] = (byte)(p.Length >> 8); k[4] = (byte)p.Length;
            Array.Copy(p, 0, k, 5, p.Length);
            lock (sendLock) ns.Write(k, 0, k.Length);
        }

        static void Info(string s) { Send(Link.INFO, Encoding.UTF8.GetBytes(s)); }

        static void Awake(bool on) { awake = on; Info("awake=" + (on ? 1 : 0) + "\n"); }

        [STAThread]
        static int Main(string[] args)
        {
            int port = int.Parse(args[0]);
            string pin = args[1];
            dir = args[2];
            TcpListener l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            while (true)
            {
                using (TcpClient c = l.AcceptTcpClient())
                {
                    try { Serve(c, pin); }
                    catch (Exception e) { Note("fin : " + e.GetType().Name); }
                    open = false;
                    Thread.Sleep(300);
                }
            }
        }

        static byte[] ReadN(int n)
        {
            byte[] b = new byte[n];
            for (int o = 0; o < n; )
            {
                int r = ns.Read(b, o, n - o);
                if (r <= 0) throw new EndOfStreamException();
                o += r;
            }
            return b;
        }

        static float F(byte[] b, int o) { return BitConverter.ToSingle(new byte[] { b[o + 3], b[o + 2], b[o + 1], b[o] }, 0); }

        static void Serve(TcpClient c, string pin)
        {
            c.NoDelay = true;
            ns = c.GetStream();
            if (Muted) return;
            byte[] nonce = new byte[16];
            new RNGCryptoServiceProvider().GetBytes(nonce);
            ns.Write(Encoding.ASCII.GetBytes("SLNK"), 0, 4);
            ns.WriteByte(1);
            ns.Write(nonce, 0, 16);
            byte[] got = ReadN(32);
            byte[] pb = Encoding.UTF8.GetBytes(pin), all = new byte[16 + pb.Length];
            nonce.CopyTo(all, 0);
            pb.CopyTo(all, 16);
            if (Convert.ToBase64String(SHA256.Create().ComputeHash(all)) != Convert.ToBase64String(got)) { ns.WriteByte(1); Note("code faux"); return; }
            ns.WriteByte(0);
            Note("connecté");
            awake = true;
            open = true;
            Info("name=Faux téléphone\ninput=1\naudio=1\nawake=1\n");
            Thread video = new Thread(Video) { IsBackground = true };
            bool started = false;
            while (true)
            {
                byte[] h = ReadN(5);
                byte[] p = ReadN((h[1] << 24) | (h[2] << 16) | (h[3] << 8) | h[4]);
                switch (h[0])
                {
                    case Link.C_SETTINGS:
                        Note("réglages pas-de-veille=" + (p.Length > 10 ? p[10] : 0));
                        if (!started) { started = true; video.Start(); }
                        break;
                    case Link.C_PING: Info("awake=" + (awake ? 1 : 0) + "\n"); break;
                    case Link.C_KEY:
                        Note("touche " + p[0]);
                        if (p[0] == Link.KEY_WAKE) Awake(true);
                        if (p[0] == Link.KEY_LOCK) Awake(false);
                        break;
                    case Link.C_TOUCH: Note("doigt " + p[0] + " " + F(p, 1).ToString("0.00") + " " + F(p, 5).ToString("0.00")); break;
                    case Link.C_SCROLL: Note("molette"); break;
                    case Link.C_KEYFRAME: Note("image complète demandée"); break;
                }
            }
        }

        static Bitmap Picture()
        {
            Bitmap b = new Bitmap(W, H, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            using (LinearGradientBrush back = new LinearGradientBrush(new Rectangle(0, 0, W, H), Color.FromArgb(30, 64, 140), Color.FromArgb(110, 40, 120), 90f))
            using (Font big = new Font("Segoe UI", 52, FontStyle.Bold, GraphicsUnit.Pixel))
            using (Font clock = new Font("Segoe UI Light", 150, GraphicsUnit.Pixel))
            using (StringFormat mid = new StringFormat { Alignment = StringAlignment.Center })
            {
                g.TextRenderingHint = TextRenderingHint.AntiAlias;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.FillRectangle(back, 0, 0, W, H);
                g.DrawString("14:30", clock, Brushes.White, W / 2, 140, mid);
                g.DrawString("FAUX TÉLÉPHONE", big, Brushes.White, W / 2, 360, mid);
                Color[] icons = { Color.OrangeRed, Color.SeaGreen, Color.Goldenrod, Color.SteelBlue };
                for (int row = 0; row < 4; row++)
                    for (int col = 0; col < 4; col++)
                        using (Brush ic = new SolidBrush(icons[(row + col) % 4]))
                            g.FillEllipse(ic, 60 + col * 160, 560 + row * 190, 120, 120);
            }
            return b;
        }

        static void Video()
        {
            try
            {
                byte[] nv12 = new byte[W * H * 3 / 2];
                using (Bitmap b = Picture())
                {
                    BitmapData bd = b.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                    GCHandle pin = GCHandle.Alloc(nv12, GCHandleType.Pinned);
                    RawImage img = new RawImage { Data = bd.Scan0, Pitch = bd.Stride, W = W, H = H };
                    Nv12.Convert(img, pin.AddrOfPinnedObject(), W, H);
                    pin.Free();
                    b.UnlockBits(bd);
                }
                using (H264Encoder enc = H264Encoder.Create(W, H, 10, 4000, false))
                {
                    List<EncodedFrame> frames = new List<EncodedFrame>();
                    bool configSent = false;
                    int n = 0;
                    System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
                    while (open)
                    {
                        if (File.Exists(Path.Combine(dir, "veille"))) { File.Delete(Path.Combine(dir, "veille")); Awake(false); }
                        if (awake && !Muted)
                        {
                            frames.Clear();
                            enc.Encode(nv12, clock.Elapsed.Ticks, n % 20 == 0, frames);
                            foreach (EncodedFrame f in frames)
                            {
                                if (!configSent)
                                {
                                    if (!f.Key || enc.Config == null) continue;
                                    byte[] m = new byte[4 + enc.Config.Length];
                                    m[0] = (byte)(W >> 8); m[1] = (byte)W; m[2] = (byte)(H >> 8); m[3] = (byte)H;
                                    enc.Config.CopyTo(m, 4);
                                    Send(Link.V_CONFIG, m);
                                    configSent = true;
                                }
                                byte[] p = new byte[9 + f.Data.Length];
                                p[8] = (byte)(f.Key ? 1 : 0);
                                f.Data.CopyTo(p, 9);
                                Send(Link.V_FRAME, p);
                            }
                            n++;
                        }
                        Thread.Sleep(n < 15 ? 100 : 500);
                    }
                }
            }
            catch (Exception e) { Note("image : " + e.Message); }
        }
    }
}
