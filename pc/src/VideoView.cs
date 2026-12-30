using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ScreenLinkPC
{
    /// <summary>Affiche l'écran du téléphone et traduit la souris en touchers.</summary>
    sealed unsafe class VideoView : Control
    {
        Bitmap bmp, back;
        readonly object lk = new object();
        public int VW, VH;
        public bool ShowFinger = true;
        public bool Bt709 = true;
        bool down;
        PointF fingerPos;
        string coverTitle, coverHint;                      // écran neutre à la place de l'image
        public bool Asleep;                                // téléphone en veille : un clic le réveille

        public Action<int, float, float> Touch;            // 0 appui, 1 déplacement, 2 relâchement
        public Action<float, float, int, int, bool> Wheel;
        public Action<int> Key;
        public Action WakeRequest;
        public Action<Point> MenuRequest;                  // clic droit

        public VideoView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            TabStop = true;
            BackColor = Color.Black;
        }

        public Rectangle Dest()
        {
            if (VW <= 0 || VH <= 0) return ClientRectangle;
            float s = Math.Min(ClientSize.Width / (float)VW, ClientSize.Height / (float)VH);
            int w = (int)(VW * s), h = (int)(VH * s);
            return new Rectangle((ClientSize.Width - w) / 2, (ClientSize.Height - h) / 2, w, h);
        }

        /// <summary>Écran neutre avec ce titre à la place de l'image ; titre null : l'image revient.</summary>
        public void SetCover(string title, string hint)
        {
            if (title == coverTitle && hint == coverHint) return;
            coverTitle = title;
            coverHint = hint;
            if (title != null) down = false;
            Invalidate();
        }

        /// <summary>Liaison fermée : la dernière image n'est pas conservée.</summary>
        public void Clear()
        {
            lock (lk)
            {
                if (bmp != null) { bmp.Dispose(); bmp = null; }
                if (back != null) { back.Dispose(); back = null; }
            }
            down = false;
            Invalidate();
        }

        public void Reset(int w, int h)
        {
            lock (lk)
            {
                VW = w; VH = h;
                if (bmp != null) { bmp.Dispose(); bmp = null; }
                bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                if (back != null) { back.Dispose(); back = null; }
                back = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            }
        }

        /// <summary>Convertit une image NV12 en pixels et demande l'affichage.</summary>
        public void Present(IntPtr nv12, int stride, int w, int h)
        {
            Bitmap bmp2;
            lock (lk) { bmp2 = back; }
            {
                if (bmp2 == null || bmp2.Width > w || bmp2.Height > h) return;
                int cw = bmp2.Width, ch = bmp2.Height;
                BitmapData bd = bmp2.LockBits(new Rectangle(0, 0, cw, ch), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                IntPtr src = nv12, dst = bd.Scan0;
                int dstStride = bd.Stride, uvOff = stride * h;
                bool b709 = Bt709;
                Parallel.For(0, ch / 2, delegate(int row)
                {
                    byte* y0 = (byte*)src.ToPointer() + (row * 2) * stride;
                    byte* y1 = y0 + stride;
                    byte* uv = (byte*)src.ToPointer() + uvOff + row * stride;
                    byte* d0 = (byte*)dst.ToPointer() + (row * 2) * dstStride;
                    byte* d1 = d0 + dstStride;
                    int cr = b709 ? 459 : 409, cgu = b709 ? 55 : 100, cgv = b709 ? 136 : 208, cb = b709 ? 541 : 516;
                    for (int x = 0; x < cw; x += 2)
                    {
                        int u = uv[x] - 128, v = uv[x + 1] - 128;
                        int rr = cr * v, gg = cgu * u + cgv * v, bb = cb * u;
                        for (int k = 0; k < 2; k++)
                        {
                            int a = 298 * (y0[x + k] - 16) + 128;
                            int r = (a + rr) >> 8, g = (a - gg) >> 8, b = (a + bb) >> 8;
                            byte* o = d0 + (x + k) * 4;
                            o[0] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b); o[1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g); o[2] = (byte)(r < 0 ? 0 : r > 255 ? 255 : r); o[3] = 255;
                            a = 298 * (y1[x + k] - 16) + 128;
                            r = (a + rr) >> 8; g = (a - gg) >> 8; b = (a + bb) >> 8;
                            o = d1 + (x + k) * 4;
                            o[0] = (byte)(b < 0 ? 0 : b > 255 ? 255 : b); o[1] = (byte)(g < 0 ? 0 : g > 255 ? 255 : g); o[2] = (byte)(r < 0 ? 0 : r > 255 ? 255 : r); o[3] = 255;
                        }
                    }
                });
                bmp2.UnlockBits(bd);
            }
            lock (lk) { if (back == bmp2) { Bitmap t = bmp; bmp = back; back = t; } }
            if (IsHandleCreated) { try { BeginInvoke((MethodInvoker)delegate { Invalidate(); }); } catch { } }
        }

        public Bitmap Snapshot()
        {
            lock (lk) { return bmp == null ? null : (Bitmap)bmp.Clone(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            if (coverTitle != null) { PaintCover(g); return; }
            g.Clear(Color.Black);
            lock (lk)
            {
                if (bmp == null) return;
                g.InterpolationMode = InterpolationMode.Bilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.CompositingQuality = CompositingQuality.HighSpeed;
                Rectangle d = Dest();
                g.DrawImage(bmp, d);
            }
            if (ShowFinger && down)
            {
                int r = Math.Max(12, Dest().Width / 22);
                using (Brush b = new SolidBrush(Color.FromArgb(90, 255, 255, 255)))
                    g.FillEllipse(b, fingerPos.X - r, fingerPos.Y - r, r * 2, r * 2);
                using (Pen p = new Pen(Color.FromArgb(200, 255, 255, 255), 2))
                    g.DrawEllipse(p, fingerPos.X - r, fingerPos.Y - r, r * 2, r * 2);
            }
        }

        void PaintCover(Graphics g)
        {
            g.Clear(Color.FromArgb(16, 20, 28));
            using (Font big = new Font("Segoe UI", 15f, FontStyle.Bold))
            using (Font small = new Font("Segoe UI", 9.5f))
            using (StringFormat mid = new StringFormat { Alignment = StringAlignment.Center })
            using (Brush grey = new SolidBrush(Color.FromArgb(165, 178, 200)))
            {
                float w = Math.Max(10, ClientSize.Width - 30);
                float th = g.MeasureString(coverTitle, big, (int)w, mid).Height;
                float hh = string.IsNullOrEmpty(coverHint) ? 0 : g.MeasureString(coverHint, small, (int)w, mid).Height;
                float gap = hh > 0 ? 14 : 0, y = Math.Max(10, (ClientSize.Height - th - gap - hh) / 2);
                g.DrawString(coverTitle, big, Brushes.White, new RectangleF(15, y, w, th + 2), mid);
                if (hh > 0) g.DrawString(coverHint, small, grey, new RectangleF(15, y + th + gap, w, hh + 2), mid);
            }
        }

        bool Norm(Point p, bool clamp, out float x, out float y)
        {
            Rectangle d = Dest();
            x = (p.X - d.X) / (float)Math.Max(1, d.Width);
            y = (p.Y - d.Y) / (float)Math.Max(1, d.Height);
            bool inside = x >= 0 && x <= 1 && y >= 0 && y <= 1;
            if (clamp) { x = Math.Max(0, Math.Min(1, x)); y = Math.Max(0, Math.Min(1, y)); }
            return inside;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left && Asleep) { if (WakeRequest != null) WakeRequest(); return; }
            if (VW == 0 || coverTitle != null) return;
            if (e.Button == MouseButtons.Left)
            {
                float x, y;
                if (!Norm(e.Location, false, out x, out y)) return;
                down = true; fingerPos = e.Location;
                if (Touch != null) Touch(0, x, y);
                Invalidate();
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!down) return;
            float x, y;
            Norm(e.Location, true, out x, out y);
            fingerPos = e.Location;
            if (Touch != null) Touch(1, x, y);
            if (ShowFinger) Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            // le menu reste disponible sans image : c'est par lui que les commandes masquées reviennent
            if (e.Button == MouseButtons.Right) { if (MenuRequest != null) MenuRequest(e.Location); return; }
            if (VW == 0) return;
            if (e.Button == MouseButtons.Left && down)
            {
                float x, y;
                Norm(e.Location, true, out x, out y);
                down = false;
                if (Touch != null) Touch(2, x, y);
                Invalidate();
            }
            else if (e.Button == MouseButtons.Middle) { if (Key != null) Key(Link.KEY_HOME); }
            else if (e.Button == MouseButtons.XButton1) { if (Key != null) Key(Link.KEY_BACK); }
            else if (e.Button == MouseButtons.XButton2) { if (Key != null) Key(Link.KEY_RECENTS); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (VW == 0 || coverTitle != null) return;
            float x, y;
            Norm(e.Location, true, out x, out y);
            int n = e.Delta / 120;
            if (n == 0) n = e.Delta > 0 ? 1 : -1;
            bool shift = (ModifierKeys & Keys.Shift) != 0, ctrl = (ModifierKeys & Keys.Control) != 0;
            if (Wheel != null) Wheel(x, y, shift ? n : 0, shift ? 0 : n, ctrl);
        }

        protected override bool IsInputKey(Keys k) { return true; }
    }
}
