using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace ScreenLinkPC
{
    [ComImport, Guid("2CD0BD52-BCD5-4B89-B62C-EADC0C031E7D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFMediaEventGenerator
    {
        [PreserveSig] int GetEvent(uint flags, out IntPtr ev);
        [PreserveSig] int BeginGetEvent(IntPtr callback, IntPtr state);
        [PreserveSig] int EndGetEvent(IntPtr result, out IntPtr ev);
        [PreserveSig] int QueueEvent(uint type, ref Guid ext, int status, IntPtr value);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MFT_REGISTER_TYPE_INFO { public Guid Major, Sub; }

    sealed class EncodedFrame
    {
        public byte[] Data;      // flux Annex B (les images clés contiennent SPS/PPS)
        public bool Key;
        public long Time;        // unités de 100 ns
    }

    /// <summary>Encodeur H.264 de Windows (Media Foundation) : matériel (NVIDIA, Intel, AMD) si possible, sinon logiciel.</summary>
    sealed class H264Encoder : IDisposable
    {
        [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IMFMediaType t);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out IMFSample s);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(uint cb, out IMFMediaBuffer b);
        [DllImport("mfplat.dll")] static extern int MFTEnumEx(Guid category, uint flags, IntPtr input, ref MFT_REGISTER_TYPE_INFO output, out IntPtr activates, out uint count);
        [DllImport("oleaut32.dll")] static extern int VariantClear(IntPtr v);

        static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        static readonly Guid MF_MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        static readonly Guid MF_MT_AVG_BITRATE = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        static readonly Guid MF_MT_MPEG2_PROFILE = new Guid("ad76a80b-2d5c-4e0b-b375-64e520137036");
        static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
        static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new Guid("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
        static readonly Guid MF_MT_VIDEO_NOMINAL_RANGE = new Guid("c21b8ee5-b956-4071-8daf-325edf5cab11");
        static readonly Guid MF_MT_YUV_MATRIX = new Guid("3e23d450-2c75-4d25-a00e-b91670d12327");
        static readonly Guid MF_MT_VIDEO_PRIMARIES = new Guid("dbfbe4d7-0740-4ee0-8192-850ab0e21935");
        static readonly Guid MF_MT_TRANSFER_FUNCTION = new Guid("5fb0fce9-be5c-4935-a811-ec838f8eed93");
        static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00AA00389B71");
        static readonly Guid MFVideoFormat_H264 = new Guid("34363248-0000-0010-8000-00AA00389B71");
        static readonly Guid MFVideoFormat_NV12 = new Guid("3231564E-0000-0010-8000-00AA00389B71");
        static readonly Guid MF_TRANSFORM_ASYNC = new Guid("f81a699a-649a-497d-8c73-29f8fed6ad7a");
        static readonly Guid MF_TRANSFORM_ASYNC_UNLOCK = new Guid("e5666d6b-3422-4eb6-a421-da7db1f8e207");
        static readonly Guid MF_LOW_LATENCY = new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee");
        static readonly Guid MFT_FRIENDLY_NAME = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");
        static readonly Guid MFSampleExtension_CleanPoint = new Guid("9cdf01d8-a0f0-43ba-b077-eaa06cbd728a");
        static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new Guid("f79eac7d-e545-4387-bdee-d647d7bde42a");
        static readonly Guid CLSID_SoftwareH264 = new Guid("6ca50344-051a-4ded-9779-a43305165e35");
        static readonly Guid IID_IMFTransform = new Guid("bf94c121-5b05-4e6f-8000-ba598961414d");
        static readonly Guid IID_ICodecAPI = new Guid("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

        static readonly Guid API_LowLatency = new Guid("9c27891a-ed7a-40e1-88e8-b22727a024ee");
        static readonly Guid API_RateControl = new Guid("1c0608e9-370c-4710-8a58-cb6181c42423");
        static readonly Guid API_MeanBitRate = new Guid("f7222374-2144-4815-b550-a37f8e12ee52");
        static readonly Guid API_GopSize = new Guid("95f31b26-95a4-41aa-9303-246a7fc6eef1");
        static readonly Guid API_ForceKeyFrame = new Guid("398c1b98-8353-475a-9ef2-8f265d260345");
        static readonly Guid API_BPictureCount = new Guid("8d390aac-dc5c-4200-b57f-814d04babab2");

        const int MF_E_TRANSFORM_NEED_MORE_INPUT = unchecked((int)0xC00D6D72);
        const int MF_E_TRANSFORM_STREAM_CHANGE = unchecked((int)0xC00D6D61);
        const int MF_E_NOTACCEPTING = unchecked((int)0xC00D36B5);
        const int MF_E_NO_EVENTS_AVAILABLE = unchecked((int)0xC00D3E80);

        delegate int ActivateFn(IntPtr self, ref Guid riid, out IntPtr obj);
        delegate int EventTypeFn(IntPtr self, out uint type);
        delegate int SetValueFn(IntPtr self, ref Guid api, IntPtr variant);

        static bool started;

        IMFTransform mft;
        IMFMediaEventGenerator events;
        IntPtr codecApi;
        bool async;
        int needInput;
        int w, h;
        long duration;
        MFT_OUTPUT_STREAM_INFO outInfo;

        public string Name = "";
        public bool Hardware;
        /// <summary>SPS + PPS (format Annex B), disponibles après la première image clé.</summary>
        public byte[] Config;

        public static H264Encoder Create(int w, int h, int fps, int kbps, bool allowHardware)
        {
            if (!started)
            {
                int hr = MFStartup(0x00020070, 0);
                if (hr < 0) throw new Exception("MFStartup 0x" + hr.ToString("X8"));
                started = true;
            }
            if (allowHardware)
            {
                foreach (IntPtr act in HardwareEncoders())
                {
                    H264Encoder e = new H264Encoder();
                    try
                    {
                        e.OpenHardware(act);
                        e.Setup(w, h, fps, kbps);
                        e.SelfTest();
                        return e;
                    }
                    catch (Exception ex)
                    {
                        Log.W("Encodeur matériel « " + e.Name + " » inutilisable : " + ex.Message);
                        e.Dispose();
                    }
                    finally { Marshal.Release(act); }
                }
            }
            H264Encoder s = new H264Encoder();
            s.Name = "Microsoft (logiciel)";
            s.mft = (IMFTransform)Activator.CreateInstance(Type.GetTypeFromCLSID(CLSID_SoftwareH264));
            s.Setup(w, h, fps, kbps);
            return s;
        }

        static List<IntPtr> HardwareEncoders()
        {
            List<IntPtr> l = new List<IntPtr>();
            MFT_REGISTER_TYPE_INFO o = new MFT_REGISTER_TYPE_INFO();
            o.Major = MFMediaType_Video; o.Sub = MFVideoFormat_H264;
            IntPtr arr;
            uint n;
            // MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER
            if (MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, 0x04 | 0x40, IntPtr.Zero, ref o, out arr, out n) < 0) return l;
            for (int i = 0; i < n; i++) l.Add(Marshal.ReadIntPtr(arr, i * IntPtr.Size));
            if (arr != IntPtr.Zero) Marshal.FreeCoTaskMem(arr);
            return l;
        }

        static T M<T>(IntPtr obj, int index) where T : class
        {
            IntPtr vtbl = Marshal.ReadIntPtr(obj);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vtbl, index * IntPtr.Size), typeof(T));
        }

        void OpenHardware(IntPtr activate)
        {
            IMFAttributes a = (IMFAttributes)Marshal.GetObjectForIUnknown(activate);
            Guid k = MFT_FRIENDLY_NAME;
            IntPtr str; uint len;
            if (a.GetAllocatedString(ref k, out str, out len) >= 0) { Name = Marshal.PtrToStringUni(str); Marshal.FreeCoTaskMem(str); }
            Marshal.ReleaseComObject(a);
            Guid iid = IID_IMFTransform;
            IntPtr p;
            int hr = M<ActivateFn>(activate, 33)(activate, ref iid, out p);      // IMFActivate::ActivateObject
            if (hr < 0) throw new Exception("ActivateObject 0x" + hr.ToString("X8"));
            mft = (IMFTransform)Marshal.GetObjectForIUnknown(p);
            Marshal.Release(p);
            Hardware = true;
        }

        void Setup(int width, int height, int fps, int kbps)
        {
            w = width; h = height;
            duration = 10000000L / Math.Max(1, fps);

            IMFAttributes attr;
            if (mft.GetAttributes(out attr) >= 0 && attr != null)
            {
                Guid k = MF_TRANSFORM_ASYNC;
                uint v;
                if (attr.GetUINT32(ref k, out v) >= 0 && v != 0)
                {
                    k = MF_TRANSFORM_ASYNC_UNLOCK;
                    attr.SetUINT32(ref k, 1);
                    async = true;
                }
                k = MF_LOW_LATENCY;
                attr.SetUINT32(ref k, 1);
            }

            IntPtr unk = Marshal.GetIUnknownForObject(mft);
            Guid iidApi = IID_ICodecAPI;
            if (Marshal.QueryInterface(unk, ref iidApi, out codecApi) < 0) codecApi = IntPtr.Zero;
            Marshal.Release(unk);

            SetCodec(API_LowLatency, true);
            SetCodec(API_RateControl, (uint)0);                     // débit constant
            SetCodec(API_MeanBitRate, (uint)(kbps * 1000));
            SetCodec(API_GopSize, (uint)Math.Min(600, fps * 10));    // image clé toutes les 10 s (plus sur demande)
            SetCodec(API_BPictureCount, (uint)0);

            IMFMediaType ot = VideoType(MFVideoFormat_H264, fps);
            Set32(ot, MF_MT_AVG_BITRATE, (uint)(kbps * 1000));
            Set32(ot, MF_MT_MPEG2_PROFILE, 100);                     // High
            int hr = mft.SetOutputType(0, ot, 0);
            if (hr < 0)
            {
                Set32(ot, MF_MT_MPEG2_PROFILE, 77);                  // Main
                Check(mft.SetOutputType(0, ot, 0), "SetOutputType");
            }
            Marshal.ReleaseComObject(ot);

            IMFMediaType it = VideoType(MFVideoFormat_NV12, fps);
            Set32(it, MF_MT_DEFAULT_STRIDE, (uint)w);
            Check(mft.SetInputType(0, it, 0), "SetInputType");
            Marshal.ReleaseComObject(it);

            Check(mft.GetOutputStreamInfo(0, out outInfo), "GetOutputStreamInfo");
            mft.ProcessMessage(0x10000000, IntPtr.Zero);             // NOTIFY_BEGIN_STREAMING
            mft.ProcessMessage(0x10000003, IntPtr.Zero);             // NOTIFY_START_OF_STREAM
            if (async) events = (IMFMediaEventGenerator)mft;
        }

        IMFMediaType VideoType(Guid sub, int fps)
        {
            IMFMediaType t;
            Check(MFCreateMediaType(out t), "MFCreateMediaType");
            Guid k = MF_MT_MAJOR_TYPE, v = MFMediaType_Video;
            t.SetGUID(ref k, ref v);
            k = MF_MT_SUBTYPE; v = sub;
            t.SetGUID(ref k, ref v);
            Set64(t, MF_MT_FRAME_SIZE, ((ulong)(uint)w << 32) | (uint)h);
            Set64(t, MF_MT_FRAME_RATE, ((ulong)(uint)fps << 32) | 1);
            Set64(t, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            Set32(t, MF_MT_INTERLACE_MODE, 2);                       // progressif
            Set32(t, MF_MT_VIDEO_NOMINAL_RANGE, 2);                  // 16-235
            Set32(t, MF_MT_YUV_MATRIX, 1);                           // BT.709
            Set32(t, MF_MT_VIDEO_PRIMARIES, 2);
            Set32(t, MF_MT_TRANSFER_FUNCTION, 5);
            return t;
        }

        static void Set32(IMFMediaType t, Guid key, uint v) { t.SetUINT32(ref key, v); }
        static void Set64(IMFMediaType t, Guid key, ulong v) { t.SetUINT64(ref key, v); }
        static void Check(int hr, string what) { if (hr < 0) throw new Exception(what + " : 0x" + hr.ToString("X8")); }

        void SetCodec(Guid api, object value)
        {
            if (codecApi == IntPtr.Zero) return;
            IntPtr var = Marshal.AllocCoTaskMem(32);
            for (int i = 0; i < 32; i += 8) Marshal.WriteInt64(var, i, 0);
            Marshal.GetNativeVariantForObject(value, var);
            try { M<SetValueFn>(codecApi, 9)(codecApi, ref api, var); }
            finally { VariantClear(var); Marshal.FreeCoTaskMem(var); }
        }

        /// <summary>Encode quelques images noires pour écarter un encodeur matériel qui ne produit rien.</summary>
        void SelfTest()
        {
            byte[] black = new byte[w * h * 3 / 2];
            for (int i = 0; i < w * h; i++) black[i] = 16;
            for (int i = w * h; i < black.Length; i++) black[i] = 128;
            List<EncodedFrame> o = new List<EncodedFrame>();
            for (int i = 0; i < 4 && o.Count == 0; i++) Encode(black, i * duration, i == 0, o);
            if (o.Count == 0) throw new Exception("aucune image produite");
            if (!o[0].Key) throw new Exception("la première image n'est pas une image clé");
            flushPending = true;
        }

        bool flushPending;    // après l'auto-test, la première image réelle doit être une image clé

        public void Encode(byte[] nv12, long time, bool forceKey, List<EncodedFrame> output)
        {
            if (flushPending) { forceKey = true; flushPending = false; }
            if (forceKey) SetCodec(API_ForceKeyFrame, (uint)1);
            IMFMediaBuffer buf;
            Check(MFCreateMemoryBuffer((uint)nv12.Length, out buf), "MFCreateMemoryBuffer");
            IntPtr p; uint max, cur;
            buf.Lock(out p, out max, out cur);
            Marshal.Copy(nv12, 0, p, nv12.Length);
            buf.Unlock();
            buf.SetCurrentLength((uint)nv12.Length);
            IMFSample s;
            Check(MFCreateSample(out s), "MFCreateSample");
            s.AddBuffer(buf);
            s.SetSampleTime(time);
            s.SetSampleDuration(duration);
            try
            {
                if (async) EncodeAsync(s, output);
                else EncodeSync(s, output);
            }
            finally
            {
                Marshal.ReleaseComObject(buf);
                Marshal.ReleaseComObject(s);
            }
        }

        void EncodeSync(IMFSample s, List<EncodedFrame> output)
        {
            int hr = mft.ProcessInput(0, s, 0);
            if (hr == MF_E_NOTACCEPTING) { while (Pull(output)) { } hr = mft.ProcessInput(0, s, 0); }
            Check(hr, "ProcessInput");
            for (int i = 0; i < 8 && Pull(output); i++) { }
        }

        void EncodeAsync(IMFSample s, List<EncodedFrame> output)
        {
            Stopwatch sw = Stopwatch.StartNew();
            while (needInput == 0)
            {
                if (PumpEvent(output)) continue;
                if (sw.ElapsedMilliseconds > 1000) throw new Exception("l'encodeur ne demande plus d'image");
                Thread.Sleep(1);
            }
            needInput--;
            Check(mft.ProcessInput(0, s, 0), "ProcessInput");
            // en faible latence, l'image encodée suit tout de suite
            int before = output.Count;
            sw.Restart();
            while (output.Count == before && sw.ElapsedMilliseconds < 200)
                if (!PumpEvent(output)) Thread.Sleep(1);
        }

        bool PumpEvent(List<EncodedFrame> output)
        {
            IntPtr ev;
            int hr = events.GetEvent(1, out ev);                     // sans attendre
            if (hr == MF_E_NO_EVENTS_AVAILABLE) return false;
            Check(hr, "GetEvent");
            uint type;
            M<EventTypeFn>(ev, 33)(ev, out type);                    // IMFMediaEvent::GetType
            Marshal.Release(ev);
            if (type == 601) needInput++;                            // METransformNeedInput
            else if (type == 602) Pull(output);                      // METransformHaveOutput
            else if (type == 1) throw new Exception("erreur signalée par l'encodeur");
            return true;
        }

        /// <summary>Récupère une image encodée. Retourne faux s'il n'y en a pas.</summary>
        bool Pull(List<EncodedFrame> output)
        {
            MFT_OUTPUT_DATA_BUFFER ob = new MFT_OUTPUT_DATA_BUFFER();
            IMFSample mine = null;
            IMFMediaBuffer mb = null;
            bool provides = (outInfo.dwFlags & 0x300) != 0;
            if (!provides)
            {
                uint size = Math.Max(outInfo.cbSize, (uint)(w * h));
                Check(MFCreateSample(out mine), "MFCreateSample");
                Check(MFCreateMemoryBuffer(size, out mb), "MFCreateMemoryBuffer");
                mine.AddBuffer(mb);
                ob.pSample = Marshal.GetIUnknownForObject(mine);
            }
            IntPtr pob = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(MFT_OUTPUT_DATA_BUFFER)));
            Marshal.StructureToPtr(ob, pob, false);
            uint status;
            int hr = mft.ProcessOutput(0, 1, pob, out status);
            ob = (MFT_OUTPUT_DATA_BUFFER)Marshal.PtrToStructure(pob, typeof(MFT_OUTPUT_DATA_BUFFER));
            Marshal.FreeHGlobal(pob);

            bool got = false;
            try
            {
                if (hr >= 0 && ob.pSample != IntPtr.Zero)
                {
                    IMFSample outS = provides ? (IMFSample)Marshal.GetObjectForIUnknown(ob.pSample) : mine;
                    Read(outS, output);
                    if (provides) Marshal.ReleaseComObject(outS);
                    got = true;
                }
                else if (hr == MF_E_TRANSFORM_STREAM_CHANGE)
                {
                    IMFMediaType t;
                    if (mft.GetOutputAvailableType(0, 0, out t) >= 0) { mft.SetOutputType(0, t, 0); Marshal.ReleaseComObject(t); }
                    mft.GetOutputStreamInfo(0, out outInfo);
                    got = true;
                }
                else if (hr < 0 && hr != MF_E_TRANSFORM_NEED_MORE_INPUT) Check(hr, "ProcessOutput");
            }
            finally
            {
                if (ob.pSample != IntPtr.Zero) Marshal.Release(ob.pSample);
                if (ob.pEvents != IntPtr.Zero) Marshal.Release(ob.pEvents);
                if (mine != null) Marshal.ReleaseComObject(mine);
                if (mb != null) Marshal.ReleaseComObject(mb);
            }
            return got;
        }

        void Read(IMFSample s, List<EncodedFrame> output)
        {
            IMFMediaBuffer cb;
            if (s.ConvertToContiguousBuffer(out cb) < 0) return;
            IntPtr p; uint max, len;
            byte[] data;
            cb.Lock(out p, out max, out len);
            data = new byte[len];
            Marshal.Copy(p, data, 0, (int)len);
            cb.Unlock();
            Marshal.ReleaseComObject(cb);
            if (data.Length == 0) return;
            long t;
            s.GetSampleTime(out t);
            Guid k = MFSampleExtension_CleanPoint;
            uint clean;
            bool key = s.GetUINT32(ref k, out clean) >= 0 && clean != 0;

            byte[] cfg = Annex.ParameterSets(data);
            if (Annex.HasType(data, 5)) key = true;
            if (cfg != null) Config = cfg;
            else if (key)
            {
                if (Config == null) Config = SequenceHeader();
                if (Config != null)
                {
                    byte[] all = new byte[Config.Length + data.Length];
                    Buffer.BlockCopy(Config, 0, all, 0, Config.Length);
                    Buffer.BlockCopy(data, 0, all, Config.Length, data.Length);
                    data = all;
                }
            }
            EncodedFrame f = new EncodedFrame();
            f.Data = data; f.Key = key; f.Time = t;
            output.Add(f);
        }

        byte[] SequenceHeader()
        {
            IMFMediaType t;
            if (mft.GetOutputCurrentType(0, out t) < 0) return null;
            Guid k = MF_MT_MPEG_SEQUENCE_HEADER;
            uint size;
            byte[] r = null;
            if (t.GetBlobSize(ref k, out size) >= 0 && size > 0)
            {
                IntPtr p = Marshal.AllocHGlobal((int)size);
                uint got;
                if (t.GetBlob(ref k, p, size, out got) >= 0) { r = new byte[got]; Marshal.Copy(p, r, 0, (int)got); }
                Marshal.FreeHGlobal(p);
            }
            Marshal.ReleaseComObject(t);
            return r;
        }

        public void Dispose()
        {
            if (codecApi != IntPtr.Zero) { Marshal.Release(codecApi); codecApi = IntPtr.Zero; }
            if (mft != null)
            {
                try { mft.ProcessMessage(0x10000001, IntPtr.Zero); } catch { }   // END_STREAMING
                try { mft.ProcessMessage(0, IntPtr.Zero); } catch { }            // FLUSH
                try
                {
                    IMFShutdown sd = mft as IMFShutdown;
                    if (sd != null) sd.Shutdown();
                }
                catch { }
                try { Marshal.FinalReleaseComObject(mft); } catch { }
                mft = null;
                events = null;
            }
        }
    }

    [ComImport, Guid("97ec2ea4-0e42-4937-97ac-9d6d328824e1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMFShutdown
    {
        [PreserveSig] int Shutdown();
        [PreserveSig] int GetShutdownStatus(out int status);
    }

    /// <summary>Lecture minimale d'un flux H.264 Annex B.</summary>
    static class Annex
    {
        /// <summary>Position du début de chaque unité NAL (après le code de démarrage) et début du code.</summary>
        static List<int[]> Units(byte[] d)
        {
            List<int[]> l = new List<int[]>();
            for (int i = 0; i + 2 < d.Length; i++)
            {
                if (d[i] != 0 || d[i + 1] != 0 || d[i + 2] != 1) continue;
                int start = (i > 0 && d[i - 1] == 0) ? i - 1 : i;
                if (l.Count > 0) l[l.Count - 1][2] = start;
                l.Add(new int[] { start, i + 3, d.Length });
                i += 2;
            }
            return l;
        }

        public static bool HasType(byte[] d, int type)
        {
            foreach (int[] u in Units(d)) if (u[1] < d.Length && (d[u[1]] & 0x1F) == type) return true;
            return false;
        }

        /// <summary>SPS et PPS extraits d'une image clé, ou null s'ils n'y sont pas.</summary>
        public static byte[] ParameterSets(byte[] d)
        {
            System.IO.MemoryStream ms = new System.IO.MemoryStream();
            bool sps = false, pps = false;
            foreach (int[] u in Units(d))
            {
                if (u[1] >= d.Length) continue;
                int t = d[u[1]] & 0x1F;
                if (t != 7 && t != 8) continue;
                if (t == 7) sps = true; else pps = true;
                ms.Write(new byte[] { 0, 0, 0, 1 }, 0, 4);
                ms.Write(d, u[1], u[2] - u[1]);
            }
            return sps && pps ? ms.ToArray() : null;
        }
    }
}
