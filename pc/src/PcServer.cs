using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ScreenLinkPC
{
    /// <summary>Protocole du sens PC → téléphone : trames [type:1][longueur:4][données], comme dans l'autre sens.</summary>
    static class Pc
    {
        public const int PORT = 27184;
        // PC → téléphone
        public const int V_CONFIG = 1, V_FRAME = 2, A_CONFIG = 3, A_DATA = 4, INFO = 5, CUR_SHAPE = 6, CUR_POS = 7, CLIP = 8, PONG = 9;
        // téléphone → PC
        public const int SETTINGS = 20, MOUSE = 21, WHEEL = 22, KEY = 23, TEXT = 24, KEYFRAME = 25, PING = 26, CLIP_SET = 27, CLIP_GET = 28,
                         COMMAND = 29, HELLO = 30;
        public const int CMD_LOCK = 1;
        public const string DISCOVER = "SLDISC1?", ANSWER = "SLDISC1!";
    }

    /// <summary>Serveur auquel l'application du téléphone se connecte pour voir et commander ce PC.</summary>
    sealed class PcServer
    {
        readonly Settings st;
        readonly object lk = new object();
        TcpListener listener;
        UdpClient udp;
        volatile bool stop;
        PcSession current;
        int fails;
        DateTime lockedUntil = DateTime.MinValue;
        public bool Running { get; private set; }
        public string Error { get; private set; }
        /// <summary>Signalé quand l'état change (téléphone connecté ou parti) ; appelé depuis un fil réseau.</summary>
        public event Action Changed;

        // réservés aux essais (ligne de commande)
        public bool LoopbackOnly, ForceGdi, SoftwareOnly;

        public PcServer(Settings settings) { st = settings; Error = ""; }

        public PcSession Current { get { lock (lk) { return current != null && !current.Closed ? current : null; } } }
        public int Port { get { return st.ServerPort; } }
        public string Pin { get { return st.ServerPin; } }
        public bool Audio { get { return st.ServerAudio; } }

        public bool Start()
        {
            if (Running) return true;
            Error = "";
            stop = false;
            if (st.ServerPin.Length != 6) { st.ServerPin = NewPin(); st.Save(); }
            try
            {
                listener = new TcpListener(LoopbackOnly ? IPAddress.Loopback : IPAddress.Any, st.ServerPort);
                listener.Start();
            }
            catch (SocketException e)
            {
                Error = L.T("Impossible d'ouvrir le port ", "Cannot open port ") + st.ServerPort + " : " + e.Message;
                Log.W("Serveur : " + Error);
                listener = null;
                return false;
            }
            Running = true;
            TcpListener l = listener;
            new Thread(delegate() { AcceptLoop(l); }) { IsBackground = true, Name = "SL-accept" }.Start();
            new Thread(UdpLoop) { IsBackground = true, Name = "SL-discovery" }.Start();
            new Thread(UsbLoop) { IsBackground = true, Name = "SL-usb" }.Start();
            Log.W("Serveur démarré, port " + st.ServerPort);
            Notify();
            return true;
        }

        public void Stop()
        {
            if (!Running) return;
            stop = true;
            Running = false;
            try { listener.Stop(); } catch { }
            try { if (udp != null) udp.Close(); } catch { }
            PcSession c = Current;
            if (c != null) c.Bye("serveur arrêté");
            Log.W("Serveur arrêté");
            Notify();
        }

        public void Disconnect()
        {
            PcSession c = Current;
            if (c != null) c.Bye("déconnecté depuis le PC");
        }

        /// <summary>Réglage changé sur le PC : la liaison est coupée, le téléphone se reconnecte aussitôt.</summary>
        public void Renew()
        {
            PcSession c = Current;
            if (c != null) c.Close("réglage changé, reconnexion");
        }

        public static string NewPin()
        {
            byte[] b = new byte[4];
            new RNGCryptoServiceProvider().GetBytes(b);
            return (BitConverter.ToUInt32(b, 0) % 1000000).ToString("D6");
        }

        internal void Notify() { Action a = Changed; if (a != null) a(); }

        void AcceptLoop(TcpListener l)
        {
            while (!stop)
            {
                try
                {
                    TcpClient c = l.AcceptTcpClient();
                    IPAddress a = ((IPEndPoint)c.Client.RemoteEndPoint).Address;
                    if (!IsLocal(a)) { Log.W("Connexion refusée (adresse hors du réseau local) : " + a); c.Close(); continue; }
                    PcSession s = new PcSession(this, c, st);
                    new Thread(s.Run) { IsBackground = true, Name = "SL-session" }.Start();
                }
                catch (Exception e)
                {
                    if (stop) break;
                    Log.W("Accept : " + e.Message);
                    Thread.Sleep(500);
                }
            }
        }

        /// <summary>Seules les adresses du réseau local (ou de cette machine) sont acceptées.</summary>
        public static bool IsLocal(IPAddress a)
        {
            if (IPAddress.IsLoopback(a)) return true;
            if (a.AddressFamily == AddressFamily.InterNetworkV6)
            {
                if (a.IsIPv4MappedToIPv6) return IsLocal(a.MapToIPv4());
                byte[] b6 = a.GetAddressBytes();
                return a.IsIPv6LinkLocal || (b6[0] & 0xFE) == 0xFC;
            }
            byte[] b = a.GetAddressBytes();
            return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254)
                   || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);          // réseaux privés virtuels (CGNAT)
        }

        internal bool Locked { get { lock (lk) { return DateTime.UtcNow < lockedUntil; } } }
        internal void Failed() { lock (lk) { if (++fails >= 5) { fails = 0; lockedUntil = DateTime.UtcNow.AddSeconds(60); Log.W("Trop de codes faux : connexions bloquées 1 min"); } } }
        internal void Succeeded() { lock (lk) { fails = 0; } }

        /// <summary>Un seul téléphone à la fois ; le même téléphone qui se reconnecte remplace son ancienne session.</summary>
        internal bool Attach(PcSession s)
        {
            PcSession old = null;
            lock (lk)
            {
                if (current != null && !current.Closed)
                {
                    if (current.Address != s.Address) return false;
                    old = current;
                }
                current = s;
            }
            if (old != null) { old.Close("remplacée par une nouvelle connexion"); old.WaitEnd(3000); }
            Notify();
            return true;
        }

        internal void Detach(PcSession s)
        {
            bool changed = false;
            lock (lk) { if (current == s) { current = null; changed = true; } }
            if (changed) Notify();
        }

        /// <summary>Adresses IPv4 de ce PC, les cartes avec passerelle (le vrai réseau) en premier ; les cartes virtuelles seulement s'il n'y a rien d'autre.</summary>
        public static List<string> Addresses()
        {
            List<string> main = new List<string>(), others = new List<string>(), virtuals = new List<string>();
            try
            {
                foreach (NetworkInterface n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties p = n.GetIPProperties();
                    bool virt = n.Name.IndexOf("VMware", StringComparison.OrdinalIgnoreCase) >= 0 || n.Description.IndexOf("VMware", StringComparison.OrdinalIgnoreCase) >= 0
                                || n.Description.IndexOf("Virtual", StringComparison.OrdinalIgnoreCase) >= 0;
                    foreach (UnicastIPAddressInformation u in p.UnicastAddresses)
                    {
                        if (u.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string s = u.Address.ToString();
                        if (s.StartsWith("169.254.")) continue;
                        if (virt) virtuals.Add(s + "  (" + n.Name + ")");
                        else if (p.GatewayAddresses.Count > 0) main.Add(s);
                        else others.Add(s + "  (" + n.Name + ")");
                    }
                }
            }
            catch { }
            main.AddRange(others);
            return main.Count > 0 ? main : virtuals;
        }

        void UdpLoop()
        {
            try { udp = new UdpClient(new IPEndPoint(LoopbackOnly ? IPAddress.Loopback : IPAddress.Any, st.ServerPort)); }
            catch (Exception e) { Log.W("Découverte impossible : " + e.Message); return; }
            while (!stop)
            {
                try
                {
                    IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    byte[] d = udp.Receive(ref ep);
                    if (!IsLocal(ep.Address) || d.Length > 64 || !Encoding.ASCII.GetString(d).StartsWith(Pc.DISCOVER)) continue;
                    byte[] r = Encoding.UTF8.GetBytes(Pc.ANSWER + "\nname=" + Environment.MachineName + "\nport=" + st.ServerPort + "\n");
                    udp.Send(r, r.Length, ep);
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { if (stop) break; }
                catch (Exception e) { Log.W("Découverte : " + e.Message); Thread.Sleep(1000); }
            }
        }

        /// <summary>Câble USB : redirige le port du téléphone vers ce PC (adb reverse), l'application se connecte alors à 127.0.0.1.</summary>
        void UsbLoop()
        {
            string lastSeen = "";
            while (!stop)
            {
                if (st.ServerUsb)
                {
                    try
                    {
                        string adb = Adb.Find(st.AdbPath);
                        if (adb != null)
                        {
                            string seen = "";
                            foreach (string line in Adb.Run(adb, "devices", 15000).Split('\n'))
                            {
                                string[] p = line.Trim().Split('\t');
                                if (p.Length != 2 || p[1] != "device") continue;
                                Adb.Run(adb, "-s " + p[0] + " reverse tcp:" + st.ServerPort + " tcp:" + st.ServerPort, 15000);
                                seen += p[0] + " ";
                            }
                            if (seen != lastSeen) { Log.W("USB (adb reverse) : " + (seen.Length > 0 ? seen : "aucun appareil")); lastSeen = seen; }
                        }
                    }
                    catch (Exception e) { Log.W("USB : " + e.Message); }
                }
                for (int i = 0; i < 50 && !stop; i++) Thread.Sleep(100);
            }
        }
    }

    /// <summary>Un téléphone connecté : authentification, envoi de l'écran et du son, réception des commandes.</summary>
    sealed class PcSession
    {
        readonly PcServer server;
        readonly TcpClient tcp;
        readonly Settings st;
        NetworkStream ns;
        volatile bool closed;
        readonly object qlk = new object();
        readonly Queue<byte[]> qc = new Queue<byte[]>(), qa = new Queue<byte[]>(), qv = new Queue<byte[]>();
        readonly AutoResetEvent qev = new AutoResetEvent(false);
        readonly ManualResetEvent ended = new ManualResetEvent(false);
        Thread writer, video;
        LoopbackAudio audio;

        public readonly string Address;
        public volatile string Name = "";

        // réglages demandés par le téléphone
        volatile int maxSize = 1920, fps = 30, kbps = 8000, screen = 255;
        volatile bool audioOn = true;
        volatile int version;
        volatile bool wantKey;
        volatile MonitorDesc monitor;

        // diagnostic
        int sentFrames, sentBytes, audioChunks, lastRtt = -1;

        public PcSession(PcServer srv, TcpClient c, Settings settings)
        {
            server = srv; tcp = c; st = settings;
            Address = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
        }

        public bool Closed { get { return closed; } }

        public void Close(string why)
        {
            if (closed) return;
            closed = true;
            Log.W("Téléphone " + Address + " : " + why);
            try { tcp.Close(); } catch { }
            qev.Set();
        }

        /// <summary>Coupure voulue sur le PC : prévenir le téléphone pour qu'il ne se reconnecte pas tout seul.</summary>
        public void Bye(string why)
        {
            if (closed) return;
            Info("bye=1");
            for (int i = 0; i < 20; i++)
            {
                lock (qlk) if (qc.Count == 0) break;
                Thread.Sleep(10);
            }
            Thread.Sleep(30);
            Close(why);
        }

        public void WaitEnd(int ms) { ended.WaitOne(ms); }

        public void Run()
        {
            bool attached = false;
            try
            {
                Screens.MakeThreadDpiAware();                      // la souris est placée depuis ce fil
                tcp.NoDelay = true;
                tcp.SendBufferSize = 131072;                       // peu d'attente dans le réseau : image fraîche
                tcp.ReceiveTimeout = 8000;
                tcp.SendTimeout = 8000;
                ns = tcp.GetStream();

                byte[] nonce = new byte[16];
                new RNGCryptoServiceProvider().GetBytes(nonce);
                byte[] hello = new byte[21];
                hello[0] = (byte)'S'; hello[1] = (byte)'L'; hello[2] = (byte)'P'; hello[3] = (byte)'C'; hello[4] = 1;
                Buffer.BlockCopy(nonce, 0, hello, 5, 16);
                ns.Write(hello, 0, hello.Length);
                byte[] got = ReadN(32);
                if (server.Locked) { ns.WriteByte(3); return; }
                byte[] pin = Encoding.UTF8.GetBytes(server.Pin);
                byte[] all = new byte[16 + pin.Length];
                Buffer.BlockCopy(nonce, 0, all, 0, 16);
                Buffer.BlockCopy(pin, 0, all, 16, pin.Length);
                byte[] expected = SHA256.Create().ComputeHash(all);
                int diff = 0;
                for (int i = 0; i < 32; i++) diff |= expected[i] ^ got[i];
                if (diff != 0)
                {
                    server.Failed();
                    Log.W("Téléphone " + Address + " : code faux");
                    Thread.Sleep(1500);
                    ns.WriteByte(1);
                    return;
                }
                server.Succeeded();
                if (!server.Attach(this)) { ns.WriteByte(2); Log.W("Téléphone " + Address + " refusé : un autre est déjà connecté"); return; }
                attached = true;
                ns.WriteByte(0);
                Log.W("Téléphone connecté : " + Address);

                writer = new Thread(WriteLoop) { IsBackground = true, Name = "SL-writer", Priority = ThreadPriority.AboveNormal };
                writer.Start();
                video = new Thread(VideoLoop) { IsBackground = true, Name = "SL-capture" };
                video.SetApartmentState(ApartmentState.MTA);
                video.Start();
                Injector.Nudge();
                ReadLoop();
            }
            catch (Exception e)
            {
                if (!closed) Log.W("Session " + Address + " : " + e.GetType().Name + " " + e.Message);
            }
            finally
            {
                Close("déconnecté");
                if (video != null) video.Join(3000);
                if (writer != null) writer.Join(1000);
                StopAudio();
                if (attached) { Injector.ReleaseAll(); server.Detach(this); }
                ended.Set();
            }
        }

        byte[] ReadN(int n)
        {
            byte[] b = new byte[n];
            int o = 0;
            while (o < n)
            {
                int r = ns.Read(b, o, n - o);
                if (r <= 0) throw new EndOfStreamException("connexion fermée par le téléphone");
                o += r;
            }
            return b;
        }

        static int I32(byte[] b, int o) { return (b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]; }
        static int U16(byte[] b, int o) { return (b[o] << 8) | b[o + 1]; }
        static int S16(byte[] b, int o) { return (short)((b[o] << 8) | b[o + 1]); }
        static float F32(byte[] b, int o) { byte[] x = { b[o + 3], b[o + 2], b[o + 1], b[o] }; return BitConverter.ToSingle(x, 0); }

        void ReadLoop()
        {
            while (!closed)
            {
                byte[] h = ReadN(5);
                int len = I32(h, 1);
                if (len < 0 || len > (1 << 20)) throw new IOException("trame invalide");
                byte[] p = ReadN(len);
                Handle(h[0], p);
            }
        }

        void Handle(int type, byte[] p)
        {
            MonitorDesc m = monitor;
            switch (type)
            {
                case Pc.HELLO:
                    {
                        string n = Encoding.UTF8.GetString(p, 0, Math.Min(p.Length, 64)).Trim();
                        Name = n;
                        Log.W("Appareil : " + n);
                        server.Notify();
                        break;
                    }
                case Pc.SETTINGS:
                    {
                        if (p.Length < 10) break;
                        int size = Math.Max(640, Math.Min(4096, U16(p, 0)));
                        int rate = Math.Max(5, Math.Min(60, (int)p[2]));
                        int bits = Math.Max(1000, Math.Min(50000, I32(p, 3)));
                        // l'image n'est relancée que si elle change (couper le son ne la fige pas)
                        // les premiers réglages (version 0) lancent toujours l'image, même identiques aux valeurs de départ
                        bool picture = version == 0 || size != maxSize || rate != fps || bits != kbps || p[8] != screen;
                        maxSize = size; fps = rate; kbps = bits; screen = p[8];
                        audioOn = p[7] != 0;
                        if (picture) version++;
                        ApplyAudio();
                        break;
                    }
                case Pc.MOUSE:
                    {
                        if (p.Length < 10 || m == null) break;
                        int action = p[0], button = p[1];
                        Injector.Move(m, F32(p, 2), F32(p, 6));
                        if (action == 1) Injector.Button(button, true);
                        else if (action == 2) Injector.Button(button, false);
                        else if (action == 3) { Injector.Button(button, true); Injector.Button(button, false); }
                        break;
                    }
                case Pc.WHEEL:
                    {
                        if (p.Length < 12 || m == null) break;
                        float x = F32(p, 0), y = F32(p, 4);
                        if (x >= 0) Injector.Move(m, x, y);               // x < 0 : la molette agit là où est le curseur
                        Injector.Wheel(S16(p, 8), S16(p, 10));
                        break;
                    }
                case Pc.KEY:
                    {
                        if (p.Length < 4) break;
                        int vk = U16(p, 0), action = p[2], mods = p[3];
                        if (action == 1) Injector.Key(vk, true);
                        else if (action == 2) Injector.Key(vk, false);
                        else Injector.Press(vk, mods);
                        break;
                    }
                case Pc.TEXT:
                    if (p.Length > 1) Injector.Text(Encoding.UTF8.GetString(p, 1, p.Length - 1), p[0]);
                    break;
                case Pc.KEYFRAME:
                    wantKey = true;
                    break;
                case Pc.PING:
                    {
                        if (p.Length >= 10) lastRtt = U16(p, 8);
                        Put(qc, Pc.PONG, p);
                        break;
                    }
                case Pc.CLIP_SET:
                    {
                        if (p.Length < 1) break;
                        string s = Encoding.UTF8.GetString(p, 1, p.Length - 1);
                        if (Injector.DryRun) { Log.W("essai : presse-papiers « " + s + " » coller=" + p[0]); break; }
                        Clip.Set(s);
                        if (p[0] != 0) { Thread.Sleep(60); Injector.Press(0x56, Injector.MOD_CTRL); }   // Ctrl+V
                        break;
                    }
                case Pc.CLIP_GET:
                    {
                        string s = Injector.DryRun ? "essai presse-papiers" : Clip.Get();
                        if (s.Length > 200000) s = s.Substring(0, 200000);
                        Put(qc, Pc.CLIP, Encoding.UTF8.GetBytes(s));
                        break;
                    }
                case Pc.COMMAND:
                    if (p.Length >= 1 && p[0] == Pc.CMD_LOCK) Injector.Lock();
                    break;
            }
        }

        // ------------------------------------------------------------------ envoi

        void Put(Queue<byte[]> q, int type, byte[] payload)
        {
            if (closed) return;
            byte[] pkt = new byte[5 + payload.Length];
            pkt[0] = (byte)type;
            pkt[1] = (byte)(payload.Length >> 24); pkt[2] = (byte)(payload.Length >> 16); pkt[3] = (byte)(payload.Length >> 8); pkt[4] = (byte)payload.Length;
            Buffer.BlockCopy(payload, 0, pkt, 5, payload.Length);
            lock (qlk) q.Enqueue(pkt);
            qev.Set();
        }

        void Info(string text) { Put(qc, Pc.INFO, Encoding.UTF8.GetBytes(text + "\n")); }

        int VideoQueued() { lock (qlk) return qv.Count; }

        void WriteLoop()
        {
            try
            {
                while (!closed)
                {
                    byte[] pkt = null;
                    lock (qlk)
                    {
                        if (qc.Count > 0) pkt = qc.Dequeue();               // curseur et infos d'abord, puis le son
                        else if (qa.Count > 0) pkt = qa.Dequeue();
                        else if (qv.Count > 0) pkt = qv.Dequeue();
                    }
                    if (pkt == null) { qev.WaitOne(20); continue; }
                    ns.Write(pkt, 0, pkt.Length);
                }
            }
            catch (Exception e) { Close("envoi impossible (" + e.Message + ")"); }
        }

        // ------------------------------------------------------------------ son

        void ApplyAudio()
        {
            bool want = audioOn && server.Audio;
            if (want && audio == null)
            {
                LoopbackAudio a = new LoopbackAudio();
                a.Format = delegate(int rate)
                {
                    byte[] c = new byte[] { (byte)(rate >> 24), (byte)(rate >> 16), (byte)(rate >> 8), (byte)rate, 2 };
                    Put(qa, Pc.A_CONFIG, c);
                };
                a.Data = delegate(byte[] pcm)
                {
                    lock (qlk) { while (qa.Count > 25) qa.Dequeue(); }     // réseau en retard : on jette le plus ancien
                    Put(qa, Pc.A_DATA, pcm);
                    Interlocked.Increment(ref audioChunks);
                };
                audio = a;
                a.Start();
            }
            else if (!want) StopAudio();
        }

        void StopAudio()
        {
            LoopbackAudio a = audio;
            audio = null;
            if (a != null) a.Dispose();
        }

        // ------------------------------------------------------------------ image

        static int Even(double v) { return Math.Max(16, (int)Math.Round(v / 2) * 2); }

        void VideoLoop()
        {
            Screens.MakeThreadDpiAware();
            Desktop.SetThreadExecutionState(0x80000003u);       // ni veille ni écran éteint pendant la prise
            ICapture cap = null;
            H264Encoder enc = null;
            byte[] nv12 = null;
            System.Runtime.InteropServices.GCHandle pin = new System.Runtime.InteropServices.GCHandle();
            List<EncodedFrame> frames = new List<EncodedFrame>();
            CursorTracker cursor = new CursorTracker();
            Stopwatch clock = Stopwatch.StartNew();
            int applied = -1, dw = 0, dh = 0, refine = 0, errors = 0;
            bool dirty = true, configSent = false, locked = false, blocked = false, cursorDrawn = false;
            double next = 0, lastSent = 0, lastCheck = -1000, lastStats = 0, encMs = 0, convMs = 0;
            int statFrames = 0, statImages = 0;
            MonitorDesc m = null;
            try
            {
                while (!closed)
                {
                    try
                    {
                        if (version == 0) { Thread.Sleep(10); continue; }          // attend les réglages du téléphone
                        double now = clock.Elapsed.TotalMilliseconds;

                        // écran verrouillé ou fenêtre administrateur : on prévient le téléphone
                        if (now - lastCheck > 700)
                        {
                            lastCheck = now;
                            bool s = Desktop.Secure();
                            if (s != locked) { locked = s; Info("locked=" + (s ? 1 : 0)); }
                            bool b = Desktop.ForegroundBlocksInput();
                            if (b != blocked) { blocked = b; Info("blocked=" + (b ? 1 : 0)); }
                        }
                        if (locked) { Thread.Sleep(100); continue; }

                        if (cap == null || applied != version)
                        {
                            if (cap != null) { cap.Dispose(); cap = null; }
                            if (enc != null) { enc.Dispose(); enc = null; }
                            applied = version;
                            List<MonitorDesc> all = Screens.All();
                            if (all.Count == 0) { Thread.Sleep(500); applied = -1; continue; }
                            int idx = screen;
                            if (idx >= all.Count)
                            {
                                idx = 0;
                                for (int i = 0; i < all.Count; i++) if (all[i].Primary) idx = i;
                            }
                            m = all[idx];
                            cap = Screens.OpenCapture(m, server.ForceGdi);
                            double sc = Math.Min(1.0, maxSize / (double)Math.Max(cap.Width, cap.Height));
                            dw = Even(cap.Width * sc); dh = Even(cap.Height * sc);
                            enc = H264Encoder.Create(dw, dh, fps, kbps, !server.SoftwareOnly);
                            if (pin.IsAllocated) pin.Free();
                            nv12 = new byte[dw * dh * 3 / 2];
                            pin = System.Runtime.InteropServices.GCHandle.Alloc(nv12, System.Runtime.InteropServices.GCHandleType.Pinned);
                            monitor = m;
                            StringBuilder sb = new StringBuilder("name=" + Environment.MachineName + "\nscreens=");
                            for (int i = 0; i < all.Count; i++) sb.Append(i > 0 ? "," : "").Append(all[i].W).Append('x').Append(all[i].H).Append(all[i].Primary ? "*" : "");
                            sb.Append("\nscreen=").Append(idx).Append("\nsize=").Append(dw).Append('x').Append(dh)
                              .Append("\ncapture=").Append(cap.Method).Append("\nencoder=").Append(enc.Name).Append("\naudio=").Append(server.Audio ? 1 : 0);
                            Info(sb.ToString());
                            Log.W("Écran " + m.Device + " " + m.W + "x" + m.H + " → " + dw + "x" + dh + ", " + cap.Method + ", " + enc.Name + ", " + fps + " i/s, " + kbps + " kbit/s");
                            configSent = false; dirty = true; wantKey = true; next = now;
                            cursor.Forget();
                        }

                        double period = 1000.0 / fps;
                        int wait = (int)Math.Max(0, Math.Min(15, Math.Ceiling(next - now)));
                        if (!cap.Polling)
                        {
                            GrabResult g = cap.Next(wait);
                            if (g == GrabResult.Lost) throw new Exception("capture interrompue");
                            if (g == GrabResult.NewImage) { dirty = true; statImages++; }
                        }
                        else if (wait > 0) Thread.Sleep(wait);

                        float cx, cy; bool cv; CursorShape shape;
                        bool moved = cursor.Poll(m, out cx, out cy, out cv, out shape);
                        if (shape != null) SendShape(shape);
                        bool drawn = cap.CursorInImage;
                        if (moved || drawn != cursorDrawn)
                        {
                            cursorDrawn = drawn;
                            // 0 : pas sur cet écran, 1 : au téléphone de le dessiner, 2 : déjà visible dans l'image
                            SendCursor(cx, cy, !cv ? 0 : drawn ? 2 : 1);
                        }

                        now = clock.Elapsed.TotalMilliseconds;
                        if (now < next) continue;
                        next = Math.Max(next + period, now - period);
                        if (cap.Polling)
                        {
                            GrabResult g = cap.Next(0);
                            if (g == GrabResult.Lost) throw new Exception("capture interrompue");
                            if (g == GrabResult.NewImage) { dirty = true; statImages++; }
                        }

                        bool key = wantKey;
                        // image fixe : on la renvoie quelques fois, l'encodeur affine alors les détails (texte net)
                        bool refineNow = !dirty && !key && refine > 0 && now - lastSent >= 100;
                        if ((dirty || key || refineNow) && VideoQueued() < 3)      // réseau lent : on saute, sans casser le flux
                        {
                            if (dirty || key)
                            {
                                RawImage img;
                                if (!cap.Lock(out img)) continue;
                                double t0 = clock.Elapsed.TotalMilliseconds;
                                try { Nv12.Convert(img, pin.AddrOfPinnedObject(), dw, dh); }
                                finally { cap.Unlock(); }
                                convMs += clock.Elapsed.TotalMilliseconds - t0;
                            }
                            wantKey = false;
                            frames.Clear();
                            double e0 = clock.Elapsed.TotalMilliseconds;
                            enc.Encode(nv12, (long)(now * 10000), key, frames);
                            encMs += clock.Elapsed.TotalMilliseconds - e0;
                            foreach (EncodedFrame f in frames)
                            {
                                if (!configSent)
                                {
                                    if (!f.Key || enc.Config == null) { wantKey = true; continue; }
                                    SendConfig(dw, dh, enc.Config);
                                    configSent = true;
                                }
                                SendFrame(f);
                                statFrames++;
                            }
                            if (dirty) refine = 4; else if (refine > 0) refine--;
                            dirty = false;
                            lastSent = now;
                        }

                        if (now - lastStats > 10000)
                        {
                            double secs = (now - lastStats) / 1000.0;
                            if (lastStats > 0)
                                Log.W(string.Format("diag : {0} images capturées, {1:0.0} envoyées/s, {2:0} kbit/s, conversion {3:0.0} ms, encodage {4:0.0} ms, son {5} blocs, latence {6} ms",
                                      statImages, statFrames / secs, sentBytes * 8 / secs / 1000, statFrames > 0 ? convMs / statFrames : 0, statFrames > 0 ? encMs / statFrames : 0, audioChunks, lastRtt));
                            lastStats = now; statFrames = 0; statImages = 0; sentBytes = 0; audioChunks = 0; convMs = 0; encMs = 0;
                        }
                        errors = 0;
                    }
                    catch (Exception e)
                    {
                        if (closed) break;
                        // changement de résolution, UAC, verrouillage, écran débranché… : on recommence
                        if (errors++ == 0) Log.W("Image : " + e.Message);
                        if (errors == 10) Info("error=" + e.Message);
                        if (cap != null) { try { cap.Dispose(); } catch { } cap = null; }
                        if (enc != null) { try { enc.Dispose(); } catch { } enc = null; }
                        Thread.Sleep(Math.Min(2000, 100 * errors));
                    }
                }
            }
            finally
            {
                if (cap != null) cap.Dispose();
                if (enc != null) enc.Dispose();
                if (pin.IsAllocated) pin.Free();
                Desktop.SetThreadExecutionState(0x80000000u);
            }
        }

        void SendConfig(int w, int h, byte[] csd)
        {
            byte[] p = new byte[4 + csd.Length];
            p[0] = (byte)(w >> 8); p[1] = (byte)w; p[2] = (byte)(h >> 8); p[3] = (byte)h;
            Buffer.BlockCopy(csd, 0, p, 4, csd.Length);
            Put(qv, Pc.V_CONFIG, p);
        }

        void SendFrame(EncodedFrame f)
        {
            byte[] p = new byte[9 + f.Data.Length];
            long us = f.Time / 10;
            for (int i = 0; i < 8; i++) p[i] = (byte)(us >> (56 - 8 * i));
            p[8] = (byte)(f.Key ? 1 : 0);
            Buffer.BlockCopy(f.Data, 0, p, 9, f.Data.Length);
            Put(qv, Pc.V_FRAME, p);
            sentFrames++;
            sentBytes += p.Length;
        }

        static void PutF(byte[] b, int o, float f)
        {
            byte[] x = BitConverter.GetBytes(f);
            b[o] = x[3]; b[o + 1] = x[2]; b[o + 2] = x[1]; b[o + 3] = x[0];
        }

        void SendCursor(float x, float y, int state)
        {
            byte[] p = new byte[9];
            PutF(p, 0, x); PutF(p, 4, y); p[8] = (byte)state;
            Put(qc, Pc.CUR_POS, p);
        }

        void SendShape(CursorShape s)
        {
            byte[] p = new byte[8 + s.Argb.Length * 4];
            p[0] = (byte)(s.W >> 8); p[1] = (byte)s.W; p[2] = (byte)(s.H >> 8); p[3] = (byte)s.H;
            p[4] = (byte)(s.HotX >> 8); p[5] = (byte)s.HotX; p[6] = (byte)(s.HotY >> 8); p[7] = (byte)s.HotY;
            for (int i = 0; i < s.Argb.Length; i++)
            {
                int c = s.Argb[i], o = 8 + i * 4;
                p[o] = (byte)(c >> 24); p[o + 1] = (byte)(c >> 16); p[o + 2] = (byte)(c >> 8); p[o + 3] = (byte)c;
            }
            Put(qc, Pc.CUR_SHAPE, p);
        }
    }
}
