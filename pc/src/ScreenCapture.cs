using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace ScreenLinkPC
{
    // ---------------------------------------------------------------------------------------------
    //  Capture d'un écran du PC (sens PC -> téléphone).
    //  Méthode principale : « Desktop Duplication » (DXGI), rapide et économe.
    //  Repli : copie GDI (bureau à distance, pilotes particuliers…).
    // ---------------------------------------------------------------------------------------------

    /// <summary>Un écran du PC, en coordonnées physiques du bureau.</summary>
    sealed class MonitorDesc
    {
        public string Device;            // \\.\DISPLAY1
        public int Number;               // 1, 2, 3…
        public int X, Y, W, H;
        public bool Primary;
    }

    /// <summary>Image brute BGRA telle que fournie par la capture, avec la rotation à appliquer pour la remettre droite.</summary>
    struct RawImage
    {
        public IntPtr Data;
        public int Pitch, W, H, Rotation;     // rotation : 0, 90, 180 ou 270 degrés
    }

    enum GrabResult { Nothing, NewImage, Lost }

    interface ICapture : IDisposable
    {
        string Method { get; }
        /// <summary>Vrai si Next() copie l'écran à chaque appel (à appeler seulement à la cadence voulue).</summary>
        bool Polling { get; }
        int Width { get; }                    // taille de l'image droite
        int Height { get; }
        GrabResult Next(int timeoutMs);
        bool Lock(out RawImage img);
        void Unlock();
        /// <summary>Vrai si le curseur est déjà dessiné dans l'image (curseur logiciel : traînées de souris, etc.).</summary>
        bool CursorInImage { get; }
    }

    static class Screens
    {
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr ctx);

        /// <summary>Le fil appelant voit les vraies coordonnées en pixels (sans mise à l'échelle de Windows).</summary>
        public static void MakeThreadDpiAware()
        {
            try { if (SetThreadDpiAwarenessContext((IntPtr)(-4)) == IntPtr.Zero) SetThreadDpiAwarenessContext((IntPtr)(-3)); }
            catch (EntryPointNotFoundException) { }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int L, T, R, B; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MONITORINFOEX
        {
            public int cbSize;
            public RECT rcMonitor, rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, IntPtr rect, IntPtr data);
        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

        /// <summary>Écrans du bureau, triés par numéro (appeler depuis un fil rendu « conscient du DPI »).</summary>
        public static List<MonitorDesc> All()
        {
            List<MonitorDesc> l = new List<MonitorDesc>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate(IntPtr m, IntPtr dc, IntPtr r, IntPtr d)
            {
                MONITORINFOEX mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                if (GetMonitorInfo(m, ref mi))
                {
                    MonitorDesc md = new MonitorDesc();
                    md.Device = mi.szDevice;
                    int p = md.Device.Length;
                    while (p > 0 && char.IsDigit(md.Device[p - 1])) p--;
                    int.TryParse(md.Device.Substring(p), out md.Number);
                    md.X = mi.rcMonitor.L; md.Y = mi.rcMonitor.T;
                    md.W = mi.rcMonitor.R - mi.rcMonitor.L; md.H = mi.rcMonitor.B - mi.rcMonitor.T;
                    md.Primary = (mi.dwFlags & 1) != 0;
                    l.Add(md);
                }
                return true;
            }, IntPtr.Zero);
            l.Sort(delegate(MonitorDesc a, MonitorDesc b) { return a.Number.CompareTo(b.Number); });
            return l;
        }

        public static ICapture OpenCapture(MonitorDesc m, bool forceGdi)
        {
            if (!forceGdi)
            {
                try
                {
                    DxgiCapture d = DxgiCapture.Create(m.Device);
                    if (d != null) return d;
                }
                catch (Exception e) { Log.W("Capture DXGI impossible sur " + m.Device + " : " + e.Message); }
            }
            return new GdiCapture(m);
        }
    }

    /// <summary>Capture par duplication du bureau (DXGI 1.2), appels directs dans les tables de méthodes COM.</summary>
    sealed class DxgiCapture : ICapture
    {
        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr factory);
        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr levels, uint nLevels, uint sdk,
                                            out IntPtr device, out int level, out IntPtr context);

        delegate int EnumFn(IntPtr self, uint index, out IntPtr item);
        delegate int OutputDescFn(IntPtr self, IntPtr desc);
        delegate int DuplicateFn(IntPtr self, IntPtr device, out IntPtr dupl);
        delegate void TexDescFn(IntPtr self, out TEX_DESC desc);
        delegate int AcquireFn(IntPtr self, uint timeout, out FRAME_INFO info, out IntPtr resource);
        delegate int ReleaseFrameFn(IntPtr self);
        delegate int CreateTexFn(IntPtr self, ref TEX_DESC desc, IntPtr init, out IntPtr tex);
        delegate int MapFn(IntPtr self, IntPtr res, uint sub, int mapType, uint flags, out MAPPED mapped);
        delegate void UnmapFn(IntPtr self, IntPtr res, uint sub);
        delegate void CopyFn(IntPtr self, IntPtr dst, IntPtr src);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct OUTPUT_DESC
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
            public int L, T, R, B;
            public int AttachedToDesktop, Rotation;
            public IntPtr Monitor;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FRAME_INFO
        {
            public long LastPresentTime, LastMouseUpdateTime;
            public uint AccumulatedFrames;
            public int RectsCoalesced, ProtectedMasked, PointerX, PointerY, PointerVisible;
            public uint MetadataSize, PointerShapeSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TEX_DESC { public uint Width, Height, MipLevels, ArraySize; public int Format; public uint SampleCount, SampleQuality; public int Usage; public uint Bind, CpuAccess, Misc; }

        [StructLayout(LayoutKind.Sequential)]
        struct MAPPED { public IntPtr Data; public uint RowPitch, DepthPitch; }

        const int WAIT_TIMEOUT_HR = unchecked((int)0x887A0027);

        static T M<T>(IntPtr obj, int index) where T : class
        {
            IntPtr vtbl = Marshal.ReadIntPtr(obj);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, index * IntPtr.Size), typeof(T));
        }

        static void Free(ref IntPtr p) { if (p != IntPtr.Zero) { Marshal.Release(p); p = IntPtr.Zero; } }

        IntPtr device, context, dupl, staging;
        int rawW, rawH, rotation, width, height;
        bool hasImage, mapped;
        bool hardwarePointer = true, trails;
        long trailsRead = long.MinValue;

        [DllImport("user32.dll")] static extern bool SystemParametersInfo(uint action, uint p, ref int value, uint winIni);

        /// <summary>
        /// Vrai quand Windows dessine lui-même la souris dans l'image (le téléphone ne doit alors pas en ajouter une).
        /// C'est le cas avec les « traces de la souris », même quand la souris ne bouge pas.
        /// </summary>
        public bool CursorInImage
        {
            get
            {
                long now = DateTime.UtcNow.Ticks;
                if (trailsRead == long.MinValue || now - trailsRead > 2 * TimeSpan.TicksPerSecond)
                {
                    int n = 0;
                    bool on = SystemParametersInfo(0x005E, 0, ref n, 0) && n > 1;      // SPI_GETMOUSETRAILS
                    if (on != trails) Log.W("DXGI : souris " + (on ? "dessinée par Windows (traces de la souris)" : "affichée à part"));
                    trails = on; trailsRead = now;
                }
                return trails || !hardwarePointer;
            }
        }
        AcquireFn acquire;
        ReleaseFrameFn releaseFrame;
        CopyFn copy;
        MapFn map;
        UnmapFn unmap;

        public string Method { get { return "dxgi"; } }
        public bool Polling { get { return false; } }
        public int Width { get { return width; } }
        public int Height { get { return height; } }

        /// <summary>Retourne null si l'écran demandé n'est pas trouvé parmi les sorties DXGI.</summary>
        public static DxgiCapture Create(string deviceName)
        {
            IntPtr factory = IntPtr.Zero, adapter = IntPtr.Zero, output = IntPtr.Zero;
            Guid iidFactory1 = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
            if (CreateDXGIFactory1(ref iidFactory1, out factory) < 0) return null;
            try
            {
                for (uint a = 0; ; a++)
                {
                    Free(ref adapter);
                    if (M<EnumFn>(factory, 12)(factory, a, out adapter) < 0) return null;          // EnumAdapters1
                    for (uint o = 0; ; o++)
                    {
                        Free(ref output);
                        if (M<EnumFn>(adapter, 7)(adapter, o, out output) < 0) break;              // EnumOutputs
                        IntPtr pd = Marshal.AllocHGlobal(256);
                        OUTPUT_DESC desc;
                        try
                        {
                            if (M<OutputDescFn>(output, 7)(output, pd) < 0) continue;              // GetDesc
                            desc = (OUTPUT_DESC)Marshal.PtrToStructure(pd, typeof(OUTPUT_DESC));
                        }
                        finally { Marshal.FreeHGlobal(pd); }
                        if (desc.AttachedToDesktop == 0 || desc.DeviceName != deviceName) continue;
                        DxgiCapture c = new DxgiCapture();
                        try { c.Open(adapter, output, desc); return c; }
                        catch { c.Dispose(); throw; }
                    }
                }
            }
            finally { Free(ref output); Free(ref adapter); Free(ref factory); }
        }

        void Open(IntPtr adapter, IntPtr output, OUTPUT_DESC desc)
        {
            int level;
            int hr = D3D11CreateDevice(adapter, 0, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out level, out context);
            if (hr < 0) throw new Exception("D3D11CreateDevice 0x" + hr.ToString("X8"));
            IntPtr output1;
            Guid iidOutput1 = new Guid("00cddea8-939b-4b83-a340-a685226666cc");
            hr = Marshal.QueryInterface(output, ref iidOutput1, out output1);
            if (hr < 0) throw new Exception("IDXGIOutput1 0x" + hr.ToString("X8"));
            try { hr = M<DuplicateFn>(output1, 22)(output1, device, out dupl); }                      // DuplicateOutput
            finally { Marshal.Release(output1); }
            if (hr < 0) throw new Exception("DuplicateOutput 0x" + hr.ToString("X8"));
            // taille du bureau telle que l'utilisateur la voit (écran pivoté compris)
            width = desc.R - desc.L;
            height = desc.B - desc.T;
            rotation = desc.Rotation == 2 ? 90 : desc.Rotation == 3 ? 180 : desc.Rotation == 4 ? 270 : 0;
            acquire = M<AcquireFn>(dupl, 8);
            releaseFrame = M<ReleaseFrameFn>(dupl, 14);
            copy = M<CopyFn>(context, 47);
            map = M<MapFn>(context, 14);
            unmap = M<UnmapFn>(context, 15);
        }

        /// <summary>Texture de lecture aux dimensions réelles de l'image fournie (pivotée ou non selon le pilote).</summary>
        void CreateStaging(IntPtr tex)
        {
            TEX_DESC src;
            M<TexDescFn>(tex, 10)(tex, out src);                       // ID3D11Texture2D::GetDesc
            rawW = (int)src.Width; rawH = (int)src.Height;
            // image déjà fournie dans le bon sens : rien à tourner
            if ((rotation == 90 || rotation == 270) && rawW == width && rawH == height) rotation = 0;
            Log.W("DXGI : image " + rawW + "x" + rawH + ", écran " + width + "x" + height + ", rotation appliquée " + rotation);

            TEX_DESC td = new TEX_DESC();
            td.Width = src.Width; td.Height = src.Height; td.MipLevels = 1; td.ArraySize = 1;
            td.Format = src.Format;
            td.SampleCount = 1; td.Usage = 3;    // STAGING
            td.CpuAccess = 0x20000;              // lecture
            int hr = M<CreateTexFn>(device, 5)(device, ref td, IntPtr.Zero, out staging);
            if (hr < 0) throw new Exception("CreateTexture2D 0x" + hr.ToString("X8"));
        }

        public GrabResult Next(int timeoutMs)
        {
            if (mapped) Unlock();
            FRAME_INFO fi;
            IntPtr res;
            int hr = acquire(dupl, (uint)Math.Max(0, timeoutMs), out fi, out res);
            if (hr == WAIT_TIMEOUT_HR) return GrabResult.Nothing;
            if (hr < 0) return GrabResult.Lost;          // ACCESS_LOST : changement de mode, bureau sécurisé…
            GrabResult result = GrabResult.Nothing;
            try
            {
                // souris affichée par la carte graphique (à part) ou dessinée dans l'image par Windows ?
                if (fi.LastMouseUpdateTime != 0) hardwarePointer = fi.PointerVisible != 0;
                // LastPresentTime = 0 : seule la souris a bougé, l'image n'a pas changé
                if (fi.LastPresentTime != 0 || !hasImage)
                {
                    IntPtr tex;
                    Guid iidTex = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                    if (Marshal.QueryInterface(res, ref iidTex, out tex) >= 0)
                    {
                        try
                        {
                            if (staging == IntPtr.Zero) CreateStaging(tex);
                            copy(context, staging, tex);
                        }
                        finally { Marshal.Release(tex); }
                        hasImage = true;
                        result = GrabResult.NewImage;
                    }
                }
            }
            finally
            {
                if (res != IntPtr.Zero) Marshal.Release(res);
                releaseFrame(dupl);
            }
            return result;
        }

        public bool Lock(out RawImage img)
        {
            img = new RawImage();
            if (!hasImage) return false;
            MAPPED m;
            if (map(context, staging, 0, 1, 0, out m) < 0) return false;
            mapped = true;
            img.Data = m.Data; img.Pitch = (int)m.RowPitch; img.W = rawW; img.H = rawH; img.Rotation = rotation;
            return true;
        }

        public void Unlock()
        {
            if (mapped) { unmap(context, staging, 0); mapped = false; }
        }

        public void Dispose()
        {
            try { if (mapped) Unlock(); } catch { }
            Free(ref staging); Free(ref dupl); Free(ref context); Free(ref device);
        }
    }

    /// <summary>Capture classique GDI : plus coûteuse, mais marche partout.</summary>
    sealed class GdiCapture : ICapture
    {
        [StructLayout(LayoutKind.Sequential)]
        struct BITMAPINFOHEADER
        {
            public uint biSize; public int biWidth, biHeight; public ushort biPlanes, biBitCount;
            public uint biCompression, biSizeImage; public int biXPelsPerMeter, biYPelsPerMeter; public uint biClrUsed, biClrImportant;
        }

        [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
        [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")] static extern bool GdiFlush();
        [DllImport("gdi32.dll")] static extern bool BitBlt(IntPtr d, int x, int y, int w, int h, IntPtr s, int sx, int sy, uint rop);
        [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER bi, uint usage, out IntPtr bits, IntPtr section, uint offset);
        [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl)] static extern int memcmp(IntPtr a, IntPtr b, UIntPtr n);

        readonly int x, y, w, h;
        IntPtr screen, memDc, old;
        readonly IntPtr[] dib = new IntPtr[2], bits = new IntPtr[2];
        int cur;              // tampon contenant la dernière image
        bool hasImage;

        public string Method { get { return "gdi"; } }
        public bool CursorInImage { get { return false; } }
        public bool Polling { get { return true; } }
        public int Width { get { return w; } }
        public int Height { get { return h; } }

        public GdiCapture(MonitorDesc m)
        {
            x = m.X; y = m.Y; w = m.W; h = m.H;
            screen = GetDC(IntPtr.Zero);
            memDc = CreateCompatibleDC(screen);
            for (int i = 0; i < 2; i++)
            {
                BITMAPINFOHEADER bi = new BITMAPINFOHEADER();
                bi.biSize = 40; bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
                dib[i] = CreateDIBSection(screen, ref bi, 0, out bits[i], IntPtr.Zero, 0);
                if (dib[i] == IntPtr.Zero) throw new Exception("CreateDIBSection");
            }
        }

        public GrabResult Next(int timeoutMs)
        {
            int n = cur ^ 1;
            IntPtr prev = SelectObject(memDc, dib[n]);
            if (old == IntPtr.Zero) old = prev;
            // CAPTUREBLT inclut les fenêtres à calques (menus transparents, etc.)
            bool ok = BitBlt(memDc, 0, 0, w, h, screen, x, y, 0x00CC0020u | 0x40000000u);
            GdiFlush();
            if (!ok) return GrabResult.Lost;
            if (hasImage && memcmp(bits[n], bits[cur], (UIntPtr)(ulong)((long)w * h * 4)) == 0) return GrabResult.Nothing;
            cur = n; hasImage = true;
            return GrabResult.NewImage;
        }

        public bool Lock(out RawImage img)
        {
            img = new RawImage();
            if (!hasImage) return false;
            img.Data = bits[cur]; img.Pitch = w * 4; img.W = w; img.H = h;
            return true;
        }

        public void Unlock() { }

        public void Dispose()
        {
            if (memDc != IntPtr.Zero) { if (old != IntPtr.Zero) SelectObject(memDc, old); DeleteDC(memDc); memDc = IntPtr.Zero; }
            for (int i = 0; i < 2; i++) if (dib[i] != IntPtr.Zero) { DeleteObject(dib[i]); dib[i] = IntPtr.Zero; }
            if (screen != IntPtr.Zero) { ReleaseDC(IntPtr.Zero, screen); screen = IntPtr.Zero; }
        }
    }

    /// <summary>Conversion BGRA -> NV12 (BT.709, plage vidéo 16-235), avec réduction et rotation, sur plusieurs cœurs.</summary>
    static unsafe class Nv12
    {
        /// <summary>dst contient le plan Y (dstW x dstH) suivi du plan UV entrelacé ; dstW et dstH sont pairs.</summary>
        public static void Convert(RawImage s, IntPtr dst, int dstW, int dstH)
        {
            bool turned = s.Rotation == 90 || s.Rotation == 270;
            int uw = turned ? s.H : s.W, uh = turned ? s.W : s.H;
            // pixel droit (x,y) -> octet origin + x*stepX + y*stepY dans l'image brute
            long origin, stepX, stepY;
            if (s.Rotation == 90) { origin = (long)(s.H - 1) * s.Pitch; stepX = -s.Pitch; stepY = 4; }
            else if (s.Rotation == 180) { origin = (long)(s.H - 1) * s.Pitch + (long)(s.W - 1) * 4; stepX = -4; stepY = -s.Pitch; }
            else if (s.Rotation == 270) { origin = (long)(s.W - 1) * 4; stepX = s.Pitch; stepY = -4; }
            else { origin = 0; stepX = 4; stepY = s.Pitch; }

            byte* src = (byte*)s.Data.ToPointer() + origin;
            byte* dy = (byte*)dst.ToPointer();
            byte* duv = dy + (long)dstW * dstH;

            if (uw == dstW && uh == dstH) Direct((IntPtr)src, stepX, stepY, (IntPtr)dy, (IntPtr)duv, dstW, dstH);
            else Scaled((IntPtr)src, stepX, stepY, uw, uh, (IntPtr)dy, (IntPtr)duv, dstW, dstH);
        }

        static void Direct(IntPtr src, long stepX, long stepY, IntPtr yPlane, IntPtr uvPlane, int w, int h)
        {
            Parallel.For(0, h / 2, delegate(int row)
            {
                byte* p0 = (byte*)src.ToPointer() + (long)row * 2 * stepY;
                byte* p1 = p0 + stepY;
                byte* y0 = (byte*)yPlane.ToPointer() + (long)row * 2 * w;
                byte* y1 = y0 + w;
                byte* uv = (byte*)uvPlane.ToPointer() + (long)row * w;
                for (int x = 0; x < w; x += 2)
                {
                    byte* a = p0 + x * stepX, b = a + stepX, c = p1 + x * stepX, d = c + stepX;
                    y0[x] = (byte)(((47 * a[2] + 157 * a[1] + 16 * a[0] + 128) >> 8) + 16);
                    y0[x + 1] = (byte)(((47 * b[2] + 157 * b[1] + 16 * b[0] + 128) >> 8) + 16);
                    y1[x] = (byte)(((47 * c[2] + 157 * c[1] + 16 * c[0] + 128) >> 8) + 16);
                    y1[x + 1] = (byte)(((47 * d[2] + 157 * d[1] + 16 * d[0] + 128) >> 8) + 16);
                    int bl = (a[0] + b[0] + c[0] + d[0] + 2) >> 2, gr = (a[1] + b[1] + c[1] + d[1] + 2) >> 2, rd = (a[2] + b[2] + c[2] + d[2] + 2) >> 2;
                    uv[x] = (byte)(((-26 * rd - 86 * gr + 112 * bl + 128) >> 8) + 128);
                    uv[x + 1] = (byte)(((112 * rd - 102 * gr - 10 * bl + 128) >> 8) + 128);
                }
            });
        }

        /// <summary>Réduction par interpolation bilinéaire (poids en 1/256).</summary>
        static void Scaled(IntPtr src, long stepX, long stepY, int uw, int uh, IntPtr yPlane, IntPtr uvPlane, int w, int h)
        {
            long[] x0 = new long[w], x1 = new long[w];
            int[] wx = new int[w];
            for (int x = 0; x < w; x++)
            {
                double sx = (x + 0.5) * uw / w - 0.5;
                if (sx < 0) sx = 0;
                int i = (int)sx;
                if (i > uw - 1) i = uw - 1;
                x0[x] = i * stepX;
                x1[x] = Math.Min(i + 1, uw - 1) * stepX;
                wx[x] = (int)((sx - i) * 256);
            }
            Parallel.For(0, h / 2, delegate(int row)
            {
                byte* dy = (byte*)yPlane.ToPointer() + (long)row * 2 * w;
                byte* uv = (byte*)uvPlane.ToPointer() + (long)row * w;
                int* acc = stackalloc int[3];
                for (int x = 0; x < w; x += 2)
                {
                    acc[0] = 0; acc[1] = 0; acc[2] = 0;
                    for (int j = 0; j < 2; j++)
                    {
                        int oy = row * 2 + j;
                        double sy = (oy + 0.5) * uh / h - 0.5;
                        if (sy < 0) sy = 0;
                        int iy = (int)sy;
                        if (iy > uh - 1) iy = uh - 1;
                        int wy = (int)((sy - iy) * 256);
                        byte* r0 = (byte*)src.ToPointer() + iy * stepY;
                        byte* r1 = (byte*)src.ToPointer() + Math.Min(iy + 1, uh - 1) * stepY;
                        for (int k = 0; k < 2; k++)
                        {
                            int ox = x + k;
                            byte* a = r0 + x0[ox], b = r0 + x1[ox], c = r1 + x0[ox], d = r1 + x1[ox];
                            int fx = wx[ox], gx = 256 - fx, gy = 256 - wy;
                            int bl = ((a[0] * gx + b[0] * fx) * gy + (c[0] * gx + d[0] * fx) * wy + 32768) >> 16;
                            int gr = ((a[1] * gx + b[1] * fx) * gy + (c[1] * gx + d[1] * fx) * wy + 32768) >> 16;
                            int rd = ((a[2] * gx + b[2] * fx) * gy + (c[2] * gx + d[2] * fx) * wy + 32768) >> 16;
                            dy[j * w + ox] = (byte)(((47 * rd + 157 * gr + 16 * bl + 128) >> 8) + 16);
                            acc[0] += bl; acc[1] += gr; acc[2] += rd;
                        }
                    }
                    int B = (acc[0] + 2) >> 2, G = (acc[1] + 2) >> 2, R = (acc[2] + 2) >> 2;
                    uv[x] = (byte)(((-26 * R - 86 * G + 112 * B + 128) >> 8) + 128);
                    uv[x + 1] = (byte)(((112 * R - 102 * G - 10 * B + 128) >> 8) + 128);
                }
            });
        }
    }
}
