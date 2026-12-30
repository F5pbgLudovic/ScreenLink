// Décode le flux reçu par PcLinkTest (blocs longueur + données) avec le décodeur du PC et enregistre la dernière image.
// Compilé par tests\run.ps1 avec pc\src\MfDecoder.cs.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

static class DecodeCheck
{
    static int Main(string[] args)
    {
        string input = args[0], png = args[1];
        int w = int.Parse(args[2]), h = int.Parse(args[3]);
        ScreenLinkPC.MfDecoder d = new ScreenLinkPC.MfDecoder(w, h);
        int n = 0;
        byte[] last = null;
        int lw = 0, lh = 0, ls = 0;
        d.Frame = delegate(IntPtr p, int stride, int fw, int fh)
        {
            n++;
            lw = fw; lh = fh; ls = stride;
            last = new byte[stride * fh * 3 / 2];
            Marshal.Copy(p, last, 0, last.Length);
        };
        using (BinaryReader r = new BinaryReader(File.OpenRead(input)))
        {
            while (r.BaseStream.Position < r.BaseStream.Length)
            {
                byte[] l = r.ReadBytes(4);
                int len = (l[0] << 24) | (l[1] << 16) | (l[2] << 8) | l[3];
                byte[] data = r.ReadBytes(len);
                d.Decode(data, 0, data.Length);
            }
        }
        Console.WriteLine("images décodées : " + n + "  taille " + lw + "x" + lh + (d.Error != null ? "  erreur " + d.Error : ""));
        if (last == null) return 1;
        // NV12 -> PNG (BT.709, limité à la taille demandée : le décodeur peut ajouter un bord)
        int cw = Math.Min(w, lw), ch = Math.Min(h, lh);
        Bitmap b = new Bitmap(cw, ch, PixelFormat.Format32bppRgb);
        BitmapData bd = b.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        byte[] rgb = new byte[bd.Stride * ch];
        for (int y = 0; y < ch; y++)
            for (int x = 0; x < cw; x++)
            {
                int Y = 298 * (last[y * ls + x] - 16) + 128;
                int uv = ls * lh + (y / 2) * ls + (x & ~1);
                int U = last[uv] - 128, V = last[uv + 1] - 128;
                int o = y * bd.Stride + x * 4;
                rgb[o] = Clamp((Y + 541 * U) >> 8);
                rgb[o + 1] = Clamp((Y - 55 * U - 136 * V) >> 8);
                rgb[o + 2] = Clamp((Y + 459 * V) >> 8);
            }
        Marshal.Copy(rgb, 0, bd.Scan0, rgb.Length);
        b.UnlockBits(bd);
        b.Save(png, ImageFormat.Png);
        return 0;
    }

    static byte Clamp(int v) { return (byte)(v < 0 ? 0 : v > 255 ? 255 : v); }
}
