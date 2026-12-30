using System;
using GHIElectronics.TinyCLR.Drivers.BasicGraphics;

namespace NF.AirQuality
{
    /// <summary>
    /// Drawing helpers for the 128x64 SSD1306 frame buffer. Shapes write straight into the 1-bpp buffer
    /// (8 vertical pixels per byte, column-major per page) and clip to the screen; text uses BasicGraphics.
    /// </summary>
    public sealed class Canvas
    {
        public const int W = 128, H = 64;
        public const int CharW = 6, CharH = 8; // BasicGraphics 5x7 font plus spacing

        public readonly BasicGraphics Graphics;
        public readonly byte[] Buffer;

        private const char FirstChar = ' ', LastChar = '~';
        private static readonly byte[] Font = new byte[(LastChar - FirstChar + 1) * 5];
        private static readonly byte[] Ones = new byte[W];
        private static readonly int[] SinTable = new int[91]; // sin(0..90 deg) * 1024
        private static readonly byte[] DigitSegments = { 0x3F, 0x06, 0x5B, 0x4F, 0x66, 0x6D, 0x7D, 0x07, 0x7F, 0x6F }; // gfedcba

        static Canvas()
        {
            for (int i = 0; i <= 90; i++)
                SinTable[i] = (int)(Math.Sin(i * Math.PI / 180) * 1024 + 0.5);
            for (int i = 0; i < W; i++)
                Ones[i] = 0xFF;
        }

        public Canvas()
        {
            Graphics = new BasicGraphics(W, H, ColorFormat.OneBpp);
            Buffer = Graphics.Buffer;

            // Capture the BasicGraphics font once: each 5x8 glyph column is exactly one byte of a buffer page,
            // so text can then be drawn with byte writes instead of per-pixel calls (much faster).
            for (char ch = FirstChar; ch <= LastChar; ch++)
            {
                Clear();
                Graphics.DrawCharacter(ch, 1u, 0, 0);
                Array.Copy(Buffer, 0, Font, (ch - FirstChar) * 5, 5);
            }
            Clear();
        }

        /// <summary>sin(deg) * 1024 for any integer angle.</summary>
        public static int Sin(int deg)
        {
            deg %= 360;
            if (deg < 0)
                deg += 360;
            if (deg <= 90) return SinTable[deg];
            if (deg <= 180) return SinTable[180 - deg];
            if (deg <= 270) return -SinTable[deg - 180];
            return -SinTable[360 - deg];
        }

        public static int Cos(int deg) => Sin(deg + 90);

        public void Clear() => Array.Clear(Buffer, 0, Buffer.Length);

        public void Pixel(int x, int y, bool on = true)
        {
            if ((uint)x >= W || (uint)y >= H)
                return;
            int i = (y >> 3) * W + x;
            byte mask = (byte)(1 << (y & 7));
            if (on)
                Buffer[i] |= mask;
            else
                Buffer[i] &= (byte)~mask;
        }

        /// <summary>Fills (mode 1), clears (mode 0) or inverts (mode 2) a rectangle.</summary>
        public void Fill(int x, int y, int w, int h, int mode = 1)
        {
            if (x < 0) { w += x; x = 0; }
            if (y < 0) { h += y; y = 0; }
            if (x + w > W) w = W - x;
            if (y + h > H) h = H - y;
            if (w <= 0 || h <= 0)
                return;

            int y1 = y + h; // exclusive
            for (int page = y >> 3; page <= (y1 - 1) >> 3; page++)
            {
                int top = page << 3;
                int from = y > top ? y - top : 0;
                int to = y1 < top + 8 ? y1 - top : 8;
                byte mask = (byte)(((1 << to) - 1) & ~((1 << from) - 1));
                int i = page * W + x, end = i + w;
                // Whole bytes: use the native array functions, managed loops are slow on the interpreter
                if (mask == 0xFF && mode == 1)
                    Array.Copy(Ones, 0, Buffer, i, w);
                else if (mask == 0xFF && mode == 0)
                    Array.Clear(Buffer, i, w);
                else if (mode == 1)
                    for (; i < end; i++) Buffer[i] |= mask;
                else if (mode == 0)
                    for (; i < end; i++) Buffer[i] &= (byte)~mask;
                else
                    for (; i < end; i++) Buffer[i] ^= mask;
            }
        }

        public void HLine(int x, int y, int w, bool on = true) => Fill(x, y, w, 1, on ? 1 : 0);

        public void VLine(int x, int y, int h, bool on = true) => Fill(x, y, 1, h, on ? 1 : 0);

        public void Rect(int x, int y, int w, int h)
        {
            HLine(x, y, w);
            HLine(x, y + h - 1, w);
            VLine(x, y, h);
            VLine(x + w - 1, y, h);
        }

        public void RoundRect(int x, int y, int w, int h, bool fill = false)
        {
            if (fill)
            {
                Fill(x + 1, y, w - 2, h);
                VLine(x, y + 1, h - 2);
                VLine(x + w - 1, y + 1, h - 2);
            }
            else
            {
                HLine(x + 1, y, w - 2);
                HLine(x + 1, y + h - 1, w - 2);
                VLine(x, y + 1, h - 2);
                VLine(x + w - 1, y + 1, h - 2);
            }
        }

        public void DottedHLine(int x, int y, int w, int step = 3)
        {
            for (int i = 0; i < w; i += step)
                Pixel(x + i, y);
        }

        // Method calls are expensive on the interpreter, so the hot shapes below set pixels inline.

        public void Line(int x0, int y0, int x1, int y1)
        {
            byte[] buf = Buffer;
            int dx = x1 > x0 ? x1 - x0 : x0 - x1, sx = x0 < x1 ? 1 : -1;
            int dy = y1 > y0 ? y0 - y1 : y1 - y0, sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            while (true)
            {
                if ((uint)x0 < W && (uint)y0 < H)
                    buf[(y0 >> 3) * W + x0] |= (byte)(1 << (y0 & 7));
                if (x0 == x1 && y0 == y1)
                    break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }

        /// <summary>Sets the pixels (xs[i], ys[i]) for i in [from, to).</summary>
        public void Pixels(byte[] xs, byte[] ys, int from, int to)
        {
            byte[] buf = Buffer;
            for (int i = from; i < to; i++)
            {
                int x = xs[i], y = ys[i];
                if (x < W && y < H)
                    buf[(y >> 3) * W + x] |= (byte)(1 << (y & 7));
            }
        }

        public void Circle(int cx, int cy, int r)
        {
            byte[] buf = Buffer;
            int x = r, y = 0, err = 1 - r;
            while (x >= y)
            {
                for (int k = 0; k < 8; k++)
                {
                    int px, py;
                    switch (k)
                    {
                        case 0: px = cx + x; py = cy + y; break;
                        case 1: px = cx - x; py = cy + y; break;
                        case 2: px = cx + x; py = cy - y; break;
                        case 3: px = cx - x; py = cy - y; break;
                        case 4: px = cx + y; py = cy + x; break;
                        case 5: px = cx - y; py = cy + x; break;
                        case 6: px = cx + y; py = cy - x; break;
                        default: px = cx - y; py = cy - x; break;
                    }
                    if ((uint)px < W && (uint)py < H)
                        buf[(py >> 3) * W + px] |= (byte)(1 << (py & 7));
                }
                y++;
                if (err < 0)
                    err += 2 * y + 1;
                else
                {
                    x--;
                    err += 2 * (y - x) + 1;
                }
            }
        }

        public void FillCircle(int cx, int cy, int r, int mode = 1)
        {
            for (int dy = -r; dy <= r; dy++)
            {
                int dx = (int)Math.Sqrt(r * r - dy * dy + r);
                Fill(cx - dx, cy + dy, dx * 2 + 1, 1, mode);
            }
        }

        /// <summary>Point on a circle; angle in degrees, 0 = right, 90 = up.</summary>
        public static void Polar(int cx, int cy, int r, int deg, out int x, out int y)
        {
            x = cx + (r * Cos(deg) + 512) / 1024;
            y = cy - (r * Sin(deg) + 512) / 1024;
        }

        /// <summary>Draws text with the 5x7 font; <paramref name="on"/> = false clears the glyph pixels (dark text on a filled box).</summary>
        public void Text(string s, int x, int y, bool on = true)
        {
            int first = x >= 0 ? 0 : (-x) / CharW;
            int last = (W - 1 - x) / CharW;
            if (last >= s.Length)
                last = s.Length - 1;
            int page = y >> 3, shift = y & 7; // arithmetic shift, so this is also right for negative y
            byte[] buf = Buffer, font = Font;
            for (int i = first; i <= last; i++)
            {
                int ch = s[i];
                if (ch < FirstChar || ch > LastChar)
                    ch = '?';
                int glyph = (ch - FirstChar) * 5, cx = x + i * CharW;
                if (shift == 0 && cx >= 0 && cx <= W - 5 && (uint)page < H / 8)
                {
                    // Fast path: glyph fully on screen and page aligned
                    int o = page * W + cx;
                    if (on)
                    {
                        buf[o] |= font[glyph];
                        buf[o + 1] |= font[glyph + 1];
                        buf[o + 2] |= font[glyph + 2];
                        buf[o + 3] |= font[glyph + 3];
                        buf[o + 4] |= font[glyph + 4];
                    }
                    else
                    {
                        buf[o] &= (byte)~font[glyph];
                        buf[o + 1] &= (byte)~font[glyph + 1];
                        buf[o + 2] &= (byte)~font[glyph + 2];
                        buf[o + 3] &= (byte)~font[glyph + 3];
                        buf[o + 4] &= (byte)~font[glyph + 4];
                    }
                    continue;
                }
                for (int col = 0; col < 5; col++, cx++)
                {
                    if ((uint)cx >= W)
                        continue;
                    int bits = font[glyph + col];
                    if (bits == 0)
                        continue;
                    if ((uint)page < H / 8)
                    {
                        byte b0 = (byte)(bits << shift);
                        if (on) buf[page * W + cx] |= b0; else buf[page * W + cx] &= (byte)~b0;
                    }
                    if (shift != 0 && (uint)(page + 1) < H / 8)
                    {
                        byte b1 = (byte)(bits >> (8 - shift));
                        if (on) buf[(page + 1) * W + cx] |= b1; else buf[(page + 1) * W + cx] &= (byte)~b1;
                    }
                }
            }
        }

        public void TextCentered(string s, int cx, int y, bool on = true) => Text(s, cx - TextWidth(s) / 2, y, on);

        public void TextRight(string s, int right, int y, bool on = true) => Text(s, right - TextWidth(s), y, on);

        public void TextScaled(string s, int x, int y, int scale)
        {
            for (int i = 0; i < s.Length; i++)
            {
                int ch = s[i];
                if (ch < FirstChar || ch > LastChar)
                    ch = '?';
                int glyph = (ch - FirstChar) * 5, cx = x + i * CharW * scale;
                for (int col = 0; col < 5; col++)
                {
                    // Fill vertical runs of set bits with one call each
                    int bits = Font[glyph + col], row = 0;
                    while (bits != 0)
                    {
                        if ((bits & 1) == 0)
                        {
                            bits >>= 1;
                            row++;
                            continue;
                        }
                        int run = 0;
                        while ((bits & 1) != 0)
                        {
                            bits >>= 1;
                            run++;
                        }
                        Fill(cx + col * scale, y + row * scale, scale, run * scale);
                        row += run;
                    }
                }
            }
        }

        public static int TextWidth(string s) => s.Length * CharW - 1;

        /// <summary>Seven-segment number, right-aligned at <paramref name="right"/>. Returns its left edge.</summary>
        public int BigNumber(int value, int right, int y, int w = 12, int h = 24, int t = 3, int gap = 3, int minDigits = 1)
        {
            if (value < 0)
                value = 0;
            int x = right - w, digits = 0;
            do
            {
                Digit(value % 10, x, y, w, h, t);
                value /= 10;
                digits++;
                x -= w + gap;
            }
            while (value > 0 || digits < minDigits);
            return x + w + gap;
        }

        public static int BigNumberWidth(int value, int w = 12, int gap = 3)
        {
            int digits = 1;
            while ((value /= 10) > 0)
                digits++;
            return digits * w + (digits - 1) * gap;
        }

        private void Digit(int d, int x, int y, int w, int h, int t)
        {
            int s = DigitSegments[d], half = h / 2;
            if ((s & 0x01) != 0) Fill(x + 1, y, w - 2, t);                       // a
            if ((s & 0x02) != 0) Fill(x + w - t, y + 1, t, half - 1);            // b
            if ((s & 0x04) != 0) Fill(x + w - t, y + half, t, half - 1);         // c
            if ((s & 0x08) != 0) Fill(x + 1, y + h - t, w - 2, t);               // d
            if ((s & 0x10) != 0) Fill(x, y + half, t, half - 1);                 // e
            if ((s & 0x20) != 0) Fill(x, y + 1, t, half - 1);                    // f
            if ((s & 0x40) != 0) Fill(x + 1, y + half - t / 2 - 1, w - 2, t);    // g
        }

        /// <summary>Small up/down/flat arrow, 7x7.</summary>
        public void TrendArrow(int x, int y, int trend)
        {
            if (trend > 0)
            {
                for (int i = 0; i < 4; i++) HLine(x + 3 - i, y + i, i * 2 + 1);
                Fill(x + 2, y + 4, 3, 3);
            }
            else if (trend < 0)
            {
                Fill(x + 2, y, 3, 3);
                for (int i = 0; i < 4; i++) HLine(x + 3 - i, y + 6 - i, i * 2 + 1);
            }
            else
            {
                Fill(x, y + 3, 5, 1);
                for (int i = 0; i < 3; i++) VLine(x + 4 + i, y + 1 + i, 5 - i * 2);
            }
        }
    }
}
