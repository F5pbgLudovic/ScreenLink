using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace ScreenLinkPC
{
    // Capture du son joué par le PC (WASAPI « loopback » sur la sortie par défaut), en PCM 16 bits stéréo.

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorClass { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object itf);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr props);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity, IntPtr format, IntPtr sessionGuid);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long def, out long min);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr h);
        [PreserveSig] int GetService(ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint frames, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint frames);
        [PreserveSig] int GetNextPacketSize(out uint frames);
    }

    sealed class LoopbackAudio : IDisposable
    {
        static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
        static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");

        /// <summary>Fréquence d'échantillonnage (appelé au démarrage et à chaque changement de sortie).</summary>
        public Action<int> Format;
        /// <summary>Blocs de 20 ms, PCM 16 bits stéréo.</summary>
        public Action<byte[]> Data;

        volatile bool stop;
        Thread th;

        public void Start()
        {
            th = new Thread(Run) { IsBackground = true, Name = "SL-loopback", Priority = ThreadPriority.AboveNormal };
            th.SetApartmentState(ApartmentState.MTA);
            th.Start();
        }

        void Run()
        {
            bool logged = false;
            while (!stop)
            {
                try { CaptureDefault(); logged = false; }
                catch (Exception e)
                {
                    if (!logged) { Log.W("Son du PC : " + e.Message); logged = true; }
                    for (int i = 0; i < 20 && !stop; i++) Thread.Sleep(100);
                }
            }
        }

        static string DefaultId(IMMDeviceEnumerator en, out IMMDevice dev)
        {
            string id = null;
            if (en.GetDefaultAudioEndpoint(0, 0, out dev) >= 0 && dev != null) dev.GetId(out id);
            return id;
        }

        void CaptureDefault()
        {
            IMMDeviceEnumerator en = (IMMDeviceEnumerator)new MMDeviceEnumeratorClass();
            IMMDevice dev = null;
            IAudioClient ac = null;
            IAudioCaptureClient cc = null;
            IntPtr fmt = IntPtr.Zero;
            try
            {
                string id = DefaultId(en, out dev);
                if (id == null) throw new Exception("aucune sortie son");
                Guid iid = IID_IAudioClient;
                object o;
                Check(dev.Activate(ref iid, 23, IntPtr.Zero, out o), "Activate");
                ac = (IAudioClient)o;
                Check(ac.GetMixFormat(out fmt), "GetMixFormat");
                int tag = (ushort)Marshal.ReadInt16(fmt, 0), channels = Marshal.ReadInt16(fmt, 2), rate = Marshal.ReadInt32(fmt, 4),
                    align = Marshal.ReadInt16(fmt, 12), bits = Marshal.ReadInt16(fmt, 14);
                bool isFloat = tag == 3;
                if (tag == 0xFFFE)
                {
                    byte[] g = new byte[16];
                    Marshal.Copy(new IntPtr(fmt.ToInt64() + 24), g, 0, 16);
                    isFloat = new Guid(g) == new Guid("00000003-0000-0010-8000-00aa00389b71");
                }
                // AUDCLNT_STREAMFLAGS_LOOPBACK, tampon de 200 ms
                Check(ac.Initialize(0, 0x00020000, 2000000, 0, fmt, IntPtr.Zero), "Initialize");
                Guid iic = IID_IAudioCaptureClient;
                Check(ac.GetService(ref iic, out o), "GetService");
                cc = (IAudioCaptureClient)o;
                Check(ac.Start(), "Start");
                if (Format != null) Format(rate);

                int chunkBytes = rate / 50 * 4;
                byte[] chunk = new byte[chunkBytes];
                int fill = 0;
                byte[] raw = new byte[0];
                int since = Environment.TickCount;
                while (!stop)
                {
                    Thread.Sleep(5);
                    uint n;
                    Check(cc.GetNextPacketSize(out n), "GetNextPacketSize");
                    while (n > 0 && !stop)
                    {
                        IntPtr data;
                        uint frames, flags;
                        ulong pos, qpc;
                        Check(cc.GetBuffer(out data, out frames, out flags, out pos, out qpc), "GetBuffer");
                        int len = (int)frames * align;
                        if (raw.Length < len) raw = new byte[len];
                        if ((flags & 2) != 0) Array.Clear(raw, 0, len);               // silence
                        else Marshal.Copy(data, raw, 0, len);
                        Check(cc.ReleaseBuffer(frames), "ReleaseBuffer");
                        for (int f = 0; f < frames; f++)
                        {
                            int l = Sample(raw, f * align, bits, isFloat);
                            int r = channels > 1 ? Sample(raw, f * align + bits / 8, bits, isFloat) : l;
                            if (channels >= 6)
                            {
                                // voie centrale (les voix) ajoutée aux voies gauche et droite
                                int c = (Sample(raw, f * align + 2 * (bits / 8), bits, isFloat) * 181) >> 8;
                                l += c; r += c;
                            }
                            Put(chunk, fill, l); Put(chunk, fill + 2, r);
                            fill += 4;
                            if (fill == chunkBytes)
                            {
                                byte[] send = new byte[chunkBytes];
                                Buffer.BlockCopy(chunk, 0, send, 0, chunkBytes);
                                if (Data != null) Data(send);
                                fill = 0;
                            }
                        }
                        Check(cc.GetNextPacketSize(out n), "GetNextPacketSize");
                    }
                    // la sortie par défaut a changé (casque branché…) : on recommence sur la nouvelle
                    if (Environment.TickCount - since > 1500)
                    {
                        since = Environment.TickCount;
                        IMMDevice d2;
                        string id2 = DefaultId(en, out d2);
                        if (d2 != null) Marshal.ReleaseComObject(d2);
                        if (id2 != id) break;
                    }
                }
                ac.Stop();
            }
            finally
            {
                if (fmt != IntPtr.Zero) Marshal.FreeCoTaskMem(fmt);
                if (cc != null) Marshal.ReleaseComObject(cc);
                if (ac != null) Marshal.ReleaseComObject(ac);
                if (dev != null) Marshal.ReleaseComObject(dev);
                Marshal.ReleaseComObject(en);
            }
        }

        static int Sample(byte[] b, int o, int bits, bool isFloat)
        {
            if (isFloat) { float f = BitConverter.ToSingle(b, o); return f >= 1f ? 32767 : f <= -1f ? -32768 : (int)(f * 32767f); }
            if (bits == 16) return (short)(b[o] | (b[o + 1] << 8));
            if (bits == 24) return (short)(b[o + 1] | (b[o + 2] << 8));
            return (short)(b[o + 2] | (b[o + 3] << 8));                            // 32 bits entiers
        }

        static void Put(byte[] b, int o, int v)
        {
            if (v > 32767) v = 32767; else if (v < -32768) v = -32768;
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8);
        }

        static void Check(int hr, string what) { if (hr < 0) throw new Exception(what + " : 0x" + hr.ToString("X8")); }

        public void Dispose()
        {
            stop = true;
            if (th != null) { th.Join(1000); th = null; }
        }
    }
}
