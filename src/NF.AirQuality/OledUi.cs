using System;

namespace NF.AirQuality
{
    /// <summary>
    /// Animated screens for the 128x64 OLED: splash, sensor warm-up, six data pages with sliding transitions,
    /// sensor-error screen and toast messages. Call <see cref="Render"/> once per frame.
    /// </summary>
    /// <remarks>
    /// Managed loops are slow on the TinyCLR interpreter, so every screen is split into a static layer (labels,
    /// frames, axes) that is drawn once into a cache, and a dynamic layer drawn each frame on top of a native
    /// copy of that cache.
    /// </remarks>
    public sealed class OledUi
    {
        public const int PageDashboard = 0, PageLevels = 1, PageTrend = 2, PageParticles = 3, PageAqi = 4, PageSystem = 5;
        public const int PageCount = 6;
        private const int LayerWarmup = 10, LayerError = 11;

        private const int SplashMs = 2600;
        private const int SlideMs = 400;
        private const int ToastMs = 1400;
        private const int HeaderH = 11;
        private const int FrameBytes = Canvas.W * Canvas.H / 8;

        private static readonly string[] Titles = { "AIR NOW", "PM LEVELS", "PM2.5 10 MIN", "PARTICLES/0.1L", "AIR INDEX", "SYSTEM" };
        private static readonly string[] SizeLabels = { ".3", ".5", "1", "2.5", "5", "10" };

        private readonly Canvas c;
        private readonly byte[] slideFrom = new byte[FrameBytes];
        private readonly byte[] slideTo = new byte[FrameBytes];
        private readonly short[] history = new short[AirMonitor.HistoryLength];
        private int historyCount;

        // Two cached static layers: enough for the two pages of a slide
        private readonly byte[] layerA = new byte[FrameBytes], layerB = new byte[FrameBytes];
        private int layerAId = -1, layerBId = -1;

        private long startMs, lastFrameMs, pageShownMs, slideStartMs = -1, toastStartMs = -1;
        private int page, previousPage, slideDirection = 1;
        private string toast = "";

        // Animated values
        private double showPm1, showPm25, showPm10, showAqi;
        private double needle, needleVelocity;
        private double levelScale = 50, trendScale = 20, particleScale = 4;
        private readonly double[] showCounts = new double[6];
        private bool primed;
        private double dotX;

        // Gauge geometry, precomputed once (trig is slow on the interpreter)
        private const int GaugeX = 95, GaugeY = 45, GaugeR = 29;
        private readonly byte[] bandX = new byte[181 * 3], bandY = new byte[181 * 3]; // fill band, every deg
        private readonly byte[] needleX = new byte[181], needleY = new byte[181];

        public bool AutoRotate = true;
        public int Fps;

        public OledUi(Canvas canvas)
        {
            c = canvas;
            for (int deg = 0; deg <= 180; deg++)
            {
                int x, y;
                for (int k = 0; k < 3; k++)
                {
                    Canvas.Polar(GaugeX, GaugeY, GaugeR - 4 + k, deg, out x, out y);
                    bandX[deg * 3 + k] = (byte)x;
                    bandY[deg * 3 + k] = (byte)y;
                }
                Canvas.Polar(GaugeX, GaugeY, GaugeR - 8, deg, out x, out y);
                needleX[deg] = (byte)x;
                needleY[deg] = (byte)y;
            }

            startMs = Clock.NowMs;
            lastFrameMs = startMs;
            pageShownMs = startMs;
        }

        public int Page => page;

        public bool SplashDone => Clock.NowMs - startMs >= SplashMs;

        public long ElapsedMs => Clock.NowMs - startMs;

        public long PageAgeMs => Clock.NowMs - pageShownMs;

        public void ShowPage(int next, int direction)
        {
            if (next == page || slideStartMs >= 0)
                return;
            previousPage = page;
            page = next;
            slideDirection = direction;
            slideStartMs = Clock.NowMs;
            pageShownMs = slideStartMs;
        }

        public void NextPage() => ShowPage((page + 1) % PageCount, 1);

        public void ShowToast(string text)
        {
            toast = text;
            toastStartMs = Clock.NowMs;
        }

        public void Render(AirSnapshot s, AirMonitor monitor)
        {
            long now = Clock.NowMs;
            double dt = (now - lastFrameMs) / 1000.0;
            if (dt > 0.2) dt = 0.2;
            if (dt <= 0) dt = 0.01;
            lastFrameMs = now;
            Animate(s, dt);

            if (now - startMs < SplashMs)
            {
                c.Clear();
                DrawSplash((int)(now - startMs));
            }
            else if (s.State == MonitorState.SensorError)
            {
                BeginLayer(LayerError);
                DrawSensorError(s, now);
            }
            else if (s.State != MonitorState.Running)
            {
                BeginLayer(LayerWarmup);
                DrawWarmup(s, now);
            }
            else
            {
                if (page == PageTrend || (slideStartMs >= 0 && previousPage == PageTrend))
                    historyCount = monitor.CopyHistory(history);
                DrawPages(s, now);
            }

            DrawToast(now);
        }

        // ------------------------------------------------------------------ static layers

        /// <summary>Starts a frame with the cached static layer <paramref name="id"/> (built on first use).</summary>
        private void BeginLayer(int id)
        {
            byte[] layer;
            if (layerAId == id)
            {
                layer = layerA;
            }
            else if (layerBId == id)
            {
                layer = layerB;
            }
            else
            {
                // Keep the layer of the current page and, while sliding, the one of the page sliding out
                bool useA = !(layerAId == page || (slideStartMs >= 0 && layerAId == previousPage));
                layer = useA ? layerA : layerB;
                c.Clear();
                DrawStatic(id);
                Array.Copy(c.Buffer, layer, FrameBytes);
                if (useA) layerAId = id; else layerBId = id;
            }
            Array.Copy(layer, c.Buffer, FrameBytes);
        }

        private void DrawStatic(int id)
        {
            if (id < PageCount)
            {
                c.Text(Titles[id], 0, 0);
                c.HLine(0, HeaderH - 2, Canvas.W);
            }

            switch (id)
            {
                case PageDashboard:
                    c.Text("PM2.5", 0, HeaderH + 1);
                    c.Text("ug/m3", 28, HeaderH + 36);
                    for (int deg = 0; deg <= 180; deg += 2)
                    {
                        Canvas.Polar(GaugeX, GaugeY, GaugeR, deg, out int x, out int y);
                        c.Pixel(x, y);
                    }
                    for (int i = 0; i <= 6; i++)
                    {
                        Canvas.Polar(GaugeX, GaugeY, GaugeR + 1, 180 - i * 30, out int x0, out int y0);
                        Canvas.Polar(GaugeX, GaugeY, GaugeR - 5, 180 - i * 30, out int x1, out int y1);
                        c.Line(x0, y0, x1, y1);
                    }
                    c.Fill(0, 56, Canvas.W, 8); // category banner background
                    break;

                case PageLevels:
                    for (int row = 0; row < 3; row++)
                    {
                        int y = LevelRowY(row);
                        c.Text(row == 0 ? "PM1" : row == 1 ? "PM2.5" : "PM10", 0, y + 1);
                        c.Rect(LevelBarX, y, LevelBarW, 9);
                    }
                    break;

                case PageTrend:
                    c.VLine(TrendLeft - 2, TrendTop, TrendBottom - TrendTop + 1);
                    c.HLine(TrendLeft - 2, TrendBottom, TrendRight - TrendLeft + 2);
                    c.TextRight("0", TrendLeft - 4, TrendBottom - 7);
                    break;

                case PageParticles:
                    for (int i = 0; i < 6; i++)
                        c.TextCentered(SizeLabels[i], ParticleX(i) + ParticleBarW / 2 + 1, 56);
                    c.HLine(0, ParticleBottom, Canvas.W);
                    break;

                case PageAqi:
                    c.Text("US AQI", 60, 16);
                    break;

                case PageSystem:
                    c.Text("Up", 0, 16);
                    c.Text("Sensor", 0, 24);
                    c.Text("Samples", 0, 32);
                    c.Text("Reject", 0, 40);
                    c.Text("Display", 0, 48);
                    c.Text("tap:next  hold:auto", 0, 56);
                    break;

                case LayerWarmup:
                    c.Circle(22, 32, 18);
                    c.Text("WARMING UP", 48, 0);
                    c.Rect(48, 40, 78, 7);
                    break;

                case LayerError:
                    for (int i = 0; i < 26; i++)
                    {
                        int half = i * 14 / 26;
                        c.Pixel(20 - half, 12 + i);
                        c.Pixel(20 + half, 12 + i);
                    }
                    c.HLine(6, 38, 29);
                    c.Text("SENSOR", 44, 12);
                    c.Text("ERROR", 44, 22);
                    c.Text("check I2C1 wiring", 0, 44);
                    break;
            }
        }

        // ------------------------------------------------------------------ animation state

        private void Animate(AirSnapshot s, double dt)
        {
            if (!primed && s.ValidSamples > 0)
            {
                showPm1 = s.Pm1; showPm25 = s.Pm25; showPm10 = s.Pm10; // jump the first time, no count-up from 0
                primed = true;
            }
            showPm1 = Approach(showPm1, s.Pm1, dt, 0.35);
            showPm25 = Approach(showPm25, s.Pm25, dt, 0.35);
            showPm10 = Approach(showPm10, s.Pm10, dt, 0.35);
            showAqi = Approach(showAqi, s.Aqi, dt, 0.5);

            // Spring for the gauge needle: overshoots a little and settles.
            // Integrated in fixed 10 ms steps so it stays stable at any frame rate.
            double target = Aqi.GaugePosition(s.Aqi);
            for (double left = dt; left > 0; left -= 0.01)
            {
                double step = left < 0.01 ? left : 0.01;
                needleVelocity += ((target - needle) * 70 - needleVelocity * 9) * step;
                needle += needleVelocity * step;
            }
            if (needle < 0) { needle = 0; needleVelocity = 0; }
            if (needle > 1) { needle = 1; needleVelocity = 0; }

            levelScale = Approach(levelScale, NiceCeiling(Math.Max(40, s.Pm10 * 1.25)), dt, 0.6);
            double maxCount = 1;
            for (int i = 0; i < 6; i++)
            {
                showCounts[i] = Approach(showCounts[i], s.Counts[i], dt, 0.3);
                if (s.Counts[i] > maxCount) maxCount = s.Counts[i];
            }
            particleScale = Approach(particleScale, Math.Max(3, Math.Ceiling(Math.Log10(maxCount + 1))), dt, 0.6);

            dotX = Approach(dotX, page, dt, 0.08);
        }

        private static double Approach(double current, double target, double dt, double tau) =>
            current + (target - current) * (dt / (tau + dt));

        private static double NiceCeiling(double v)
        {
            double step = v <= 50 ? 10 : v <= 200 ? 25 : v <= 500 ? 50 : 100;
            return Math.Ceiling(v / step) * step;
        }

        private static double EaseOutCubic(double t)
        {
            t = 1 - t;
            return 1 - t * t * t;
        }

        private static double EaseOutBack(double t)
        {
            const double k = 1.7;
            t -= 1;
            return 1 + t * t * ((k + 1) * t + k);
        }

        private static double Clamp01(double t) => t < 0 ? 0 : t > 1 ? 1 : t;

        // ------------------------------------------------------------------ splash

        private void DrawSplash(int t)
        {
            // Expanding rings from the centre
            for (int i = 0; i < 3; i++)
            {
                int rt = t - i * 250;
                if (rt > 0 && rt <= 1200)
                    c.Circle(64, 32, rt * 70 / 1200);
            }

            // "BMC" drops in with a bounce
            if (t > 300)
            {
                int y = (int)(-24 + EaseOutBack(Clamp01((t - 300) / 600.0)) * 34);
                c.Fill(30, y - 3, 68, 26, 0);
                c.TextScaled("BMC", 31, y, 3);
            }

            // "AIR QUALITY" types out
            const string subtitle = "AIR QUALITY";
            int letters = Math.Min(subtitle.Length, Math.Max(0, (t - 1000) / 60));
            if (letters > 0)
            {
                c.Fill(30, 36, 68, 10, 0);
                c.TextCentered(subtitle.Substring(0, letters), 64, 37);
            }

            // Progress line
            if (t > 1700)
            {
                int w = (int)(EaseOutCubic(Clamp01((t - 1700) / 800.0)) * 100);
                c.Fill(64 - w / 2, 50, w, 2);
                c.TextCentered("PM monitor", 64, 56);
            }
        }

        // ------------------------------------------------------------------ warm-up / error

        private void DrawWarmup(AirSnapshot s, long now)
        {
            // Spinning fan blades
            int angle = (int)((now / 4) % 360);
            for (int b = 0; b < 3; b++)
            {
                int a = angle + b * 120;
                for (int w = -12; w <= 12; w += 6)
                {
                    Canvas.Polar(22, 32, 15, a + w, out int x, out int y);
                    c.Line(22, 32, x, y);
                }
            }
            c.FillCircle(22, 32, 3, 0);
            c.Circle(22, 32, 3);

            int seconds = (s.WarmupLeftMs + 999) / 1000;
            c.TextScaled(seconds.ToString() + "s", 52, 17, 2);

            double progress = 1 - s.WarmupLeftMs / 30000.0;
            c.Fill(50, 42, (int)(74 * Clamp01(progress)), 3);
            c.Fill(50 + (int)((now / 12) % 71), 42, 4, 3, 2); // shimmer travelling along the bar

            c.Text(s.ValidSamples > 0 ? "PM2.5 now " + s.Pm25 : "waiting...", 48, 56);
        }

        private void DrawSensorError(AirSnapshot s, long now)
        {
            if ((now / 400) % 2 == 0)
            {
                c.Fill(19, 20, 3, 10);
                c.Fill(19, 33, 3, 3);
            }
            int dots = (int)((now / 300) % 4);
            c.Text("retrying" + "...".Substring(0, dots), 0, 56);
            c.TextRight("e" + s.BusErrors + " r" + s.RejectedFrames, 127, 56);
        }

        // ------------------------------------------------------------------ pages

        private void DrawPages(AirSnapshot s, long now)
        {
            if (slideStartMs >= 0)
            {
                double t = (now - slideStartMs) / (double)SlideMs;
                if (t >= 1)
                {
                    slideStartMs = -1;
                }
                else
                {
                    int offset = (int)(EaseOutCubic(t) * Canvas.W);
                    BeginLayer(previousPage);
                    DrawPage(previousPage, s, now);
                    Array.Copy(c.Buffer, slideFrom, FrameBytes);
                    BeginLayer(page);
                    DrawPage(page, s, now);
                    Array.Copy(c.Buffer, slideTo, FrameBytes);
                    Composite(offset);
                    DrawHeaderOverlay(s, now);
                    return;
                }
            }

            BeginLayer(page);
            DrawPage(page, s, now);
            DrawHeaderOverlay(s, now);
        }

        /// <summary>Slides slideFrom out and slideTo in by <paramref name="offset"/> columns.</summary>
        private void Composite(int offset)
        {
            const int w = Canvas.W;
            for (int p = 0; p < Canvas.H / 8; p++)
            {
                int row = p * w;
                if (slideDirection > 0)
                {
                    Array.Copy(slideFrom, row + offset, c.Buffer, row, w - offset);
                    Array.Copy(slideTo, row, c.Buffer, row + w - offset, offset);
                }
                else
                {
                    Array.Copy(slideFrom, row, c.Buffer, row + offset, w - offset);
                    Array.Copy(slideTo, row + w - offset, c.Buffer, row, offset);
                }
            }
        }

        /// <summary>Page dots, live indicator and alarm mark; fixed while the pages slide underneath.</summary>
        private void DrawHeaderOverlay(AirSnapshot s, long now)
        {
            int x0 = Canvas.W - PageCount * 5;
            c.Fill(x0 - 14, 0, Canvas.W - x0 + 14, 8, 0);
            for (int i = 0; i < PageCount; i++)
                c.Pixel(x0 + i * 5 + 1, 3);
            c.Fill(x0 + (int)(dotX * 5 + 0.5), 2, 3, 3);

            int lx = x0 - 8;
            if (s.AqiCategory >= Aqi.Unhealthy)
            {
                if ((now / 250) % 2 == 0)
                    c.Text("!", lx, 0);
            }
            else
            {
                // Live indicator: hollow ring with a short "heartbeat" fill
                c.Circle(lx + 2, 3, 2);
                if ((now / 120) % 9 == 0)
                    c.Fill(lx + 1, 2, 3, 3);
            }
            if (!AutoRotate)
                c.Fill(x0 - 12, 1, 2, 5); // "paused" bar
        }

        private void DrawPage(int index, AirSnapshot s, long now)
        {
            switch (index)
            {
                case PageDashboard: DrawDashboard(s, now); break;
                case PageLevels: DrawLevels(s); break;
                case PageTrend: DrawTrend(now); break;
                case PageParticles: DrawParticles(); break;
                case PageAqi: DrawAqi(s, now); break;
                default: DrawSystem(s); break;
            }
        }

        private void DrawDashboard(AirSnapshot s, long now)
        {
            c.TrendArrow(33, HeaderH + 1, s.Trend);
            c.BigNumber((int)(showPm25 + 0.5), 58, HeaderH + 11, 12, 22, 3, 3);

            // Gauge: filled band up to the needle, spring-animated needle
            int needleDeg = 180 - (int)(needle * 180 + 0.5);
            c.Pixels(bandX, bandY, needleDeg * 3, bandX.Length);
            c.Line(GaugeX, GaugeY, needleX[needleDeg], needleY[needleDeg]);
            c.FillCircle(GaugeX, GaugeY, 2);
            c.TextCentered(((int)(showAqi + 0.5)).ToString(), GaugeX + 1, GaugeY - 18);

            // Category banner (dark text on light); flashes when unhealthy
            c.TextCentered("AQI " + Aqi.ShortName(s.AqiCategory), 64, 56, false);
            if (s.AqiCategory >= Aqi.Unhealthy && (now / 400) % 2 == 0)
                c.Fill(0, 56, Canvas.W, 8, 2);
        }

        private const int LevelBarX = 34, LevelBarW = 64;

        private static int LevelRowY(int row) => HeaderH + 3 + row * 14;

        private void DrawLevels(AirSnapshot s)
        {
            double appear = EaseOutCubic(Clamp01(PageAgeMs / 600.0));
            DrawLevelBar(showPm1, 0, appear, -1);
            DrawLevelBar(showPm25, 1, appear, 35.4);
            DrawLevelBar(showPm10, 2, appear, 154);
            c.Text("0-" + ((int)(levelScale + 0.5)) + " ug/m3", 0, 56);
            c.TextRight("1h " + ((int)(s.Avg1hPm25 + 0.5)), 127, 56);
        }

        private void DrawLevelBar(double value, int row, double appear, double limit)
        {
            int y = LevelRowY(row);
            double fraction = Clamp01(value / levelScale) * Clamp01(appear * 1.2 - row * 0.1);
            c.Fill(LevelBarX + 2, y + 2, (int)(fraction * (LevelBarW - 4) + 0.5), 5);
            if (limit > 0 && limit < levelScale)
                c.VLine(LevelBarX + 2 + (int)(limit / levelScale * (LevelBarW - 4)), y - 2, 13);
            c.TextRight(((int)(value + 0.5)).ToString(), 127, y + 1);
        }

        private const int TrendLeft = 20, TrendRight = 127, TrendTop = HeaderH + 2, TrendBottom = 52;

        private void DrawTrend(long now)
        {
            int n = historyCount;
            const int w = TrendRight - TrendLeft, h = TrendBottom - TrendTop;

            if (n < 2)
            {
                c.TextCentered("collecting", 74, 24);
                int dots = (int)((now / 300) % 4);
                c.Text("data" + "...".Substring(0, dots), 62, 32);
                c.Text("5s/pt", 0, 56);
                return;
            }

            int min = int.MaxValue, max = 0;
            long sum = 0;
            for (int i = 0; i < n; i++)
            {
                int v = history[i];
                if (v < min) min = v;
                if (v > max) max = v;
                sum += v;
            }
            trendScale += (NiceCeiling(Math.Max(10, max * 1.15)) - trendScale) * 0.2;
            c.TextRight(((int)(trendScale + 0.5)).ToString(), TrendLeft - 4, TrendTop);

            // Category guide lines (Good / Moderate upper bounds)
            for (int cat = 0; cat < 2; cat++)
            {
                double limit = Aqi.Pm25UpperBound(cat);
                if (limit < trendScale)
                    c.DottedHLine(TrendLeft, TrendBottom - (int)(limit / trendScale * h), w, 4);
            }

            // The line draws itself in from the left when the page appears
            int shown = (int)(EaseOutCubic(Clamp01(PageAgeMs / 700.0)) * (n - 1)) + 1;
            int px = 0, py = 0;
            for (int i = 0; i < shown; i++)
            {
                int x = TrendLeft + i * (w - 1) / (AirMonitor.HistoryLength - 1);
                int y = TrendBottom - 1 - (int)(Clamp01(history[i] / trendScale) * (h - 1));
                if (i > 0)
                    c.Line(px, py, x, y);
                px = x;
                py = y;
            }
            if (shown == n)
                c.Circle(px, py, (now / 150) % 4 < 2 ? 2 : 3); // pulsing latest point

            c.Text("lo" + min + " av" + (sum / n) + " hi" + max, 0, 56);
        }

        private const int ParticleBarW = 15, ParticleBottom = 53;

        private static int ParticleX(int i) => 2 + i * (ParticleBarW + 6);

        private void DrawParticles()
        {
            const int maxH = 33;
            double age = PageAgeMs;
            for (int i = 0; i < 6; i++)
            {
                // Bars grow one after another
                double grow = EaseOutBack(Clamp01((age - i * 70) / 450.0));
                double v = showCounts[i];
                double fraction = v <= 0 ? 0 : Clamp01(Math.Log10(v + 1) / particleScale);
                int bh = (int)(fraction * maxH * grow + 0.5);
                if (bh < 1)
                    bh = 1;
                int x = ParticleX(i);
                c.Fill(x, ParticleBottom - bh, ParticleBarW, bh);

                string count = Compact((int)(v + 0.5));
                int ty = ParticleBottom - bh - 9;
                if (ty < HeaderH)
                    c.TextCentered(count, x + ParticleBarW / 2 + 1, ParticleBottom - bh + 1, false); // inside the bar
                else
                    c.TextCentered(count, x + ParticleBarW / 2 + 1, ty);
            }
        }

        private static string Compact(int v)
        {
            if (v >= 10000) return (v / 1000) + "k";
            if (v >= 1000) return (v / 1000) + "k" + ((v % 1000) / 100);
            return v.ToString();
        }

        private void DrawAqi(AirSnapshot s, long now)
        {
            c.BigNumber((int)(showAqi + 0.5), 52, HeaderH + 4, 13, 26, 3, 3, 1);
            c.Text(s.AqiNowCast ? "NowCast" : s.AqiMinutes > 0 ? "avg " + s.AqiMinutes + "m" : "live", 60, 24);
            c.Text(s.AqiFromPm10 ? "by PM10" : "by PM2.5", 60, 32);

            // Category scale with a marker
            const int sx = 2, sy = 46, segment = 124 / 6;
            for (int i = 0; i < 6; i++)
            {
                if (i <= s.AqiCategory)
                    c.Fill(sx + i * segment, sy, segment - 1, 3);
                else
                    c.HLine(sx + i * segment, sy + 1, segment - 1);
            }
            int mx = sx + (int)(needle * 124);
            for (int i = 0; i < 3; i++)
                c.HLine(mx - i, sy - 2 - i, i * 2 + 1);

            // Advice ticker
            string advice = Aqi.Name(s.AqiCategory).ToUpper() + ": " + Aqi.AdviceFor(s.AqiCategory) + "     ";
            int width = advice.Length * Canvas.CharW;
            int scroll = (int)((now / 33) % width);
            c.Text(advice, -scroll, 56);
            c.Text(advice, width - scroll, 56);
        }

        private void DrawSystem(AirSnapshot s)
        {
            long seconds = s.UptimeMs / 1000;
            c.Text(Two(seconds / 3600) + ":" + Two(seconds / 60 % 60) + ":" + Two(seconds % 60), 48, 16);
            c.Text("v" + s.SensorVersion + (s.State == MonitorState.Running ? " OK" : ""), 48, 24);
            c.Text(s.ValidSamples.ToString(), 48, 32);
            c.Text(s.RejectedFrames + "  bus " + s.BusErrors, 48, 40);
            c.Text(Fps + " fps" + (AutoRotate ? " auto" : ""), 48, 48);
        }

        private static string Two(long v) => v < 10 ? "0" + v : v.ToString();

        // ------------------------------------------------------------------ toast

        private void DrawToast(long now)
        {
            if (toastStartMs < 0)
                return;
            long t = now - toastStartMs;
            if (t > ToastMs)
            {
                toastStartMs = -1;
                return;
            }

            // Pops open, holds, then closes
            double open = t < 150 ? EaseOutBack(t / 150.0) : t > ToastMs - 150 ? (ToastMs - t) / 150.0 : 1;
            int w = (int)((Canvas.TextWidth(toast) + 14) * open);
            if (w < 4)
                return;
            int x = 64 - w / 2, y = 20;
            c.Fill(x - 1, y - 1, w + 2, 20, 0);
            c.RoundRect(x, y, w, 18);
            c.Fill(x + 2, y + 2, w - 4, 14);
            if (open >= 0.95)
                c.TextCentered(toast, 64, 25, false);
        }
    }
}
