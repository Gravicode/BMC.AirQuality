using System;
using System.Diagnostics;
using System.Threading;
using GHIElectronics.TinyCLR.Devices.Gpio;
using GHIElectronics.TinyCLR.Devices.I2c;
using GHIElectronics.TinyCLR.Drivers.SolomonSystech.SSD1306;
using GHIElectronics.TinyCLR.Pins;

namespace NF.AirQuality
{
    internal class Program
    {
        private const byte SensorAddress = 0x19; // set by the A0/A1 switches on the sensor board
        private const int AutoRotateMs = 7000;
        private const int LongPressMs = 800;
        private const int StatusLogMs = 5000;
        private const int FrameMs = 50;            // ~20 fps cap

        // Set to true to print the frame buffer as hex ("[fb]" lines) once per page, for screenshots on the PC.
        private static readonly bool DumpFrames = false;

        private static SSD1306Controller display;
        private static long nextDisplayRetryMs;

        static void Main()
        {
            Debug.WriteLine("[boot] start");
            var gpio = GpioController.GetDefault();
            var led = gpio.OpenPin(FEZFlea.GpioPin.Led);
            led.SetDriveMode(GpioPinDriveMode.Output);
            var button = gpio.OpenPin(FEZFlea.GpioPin.ButtonLdr);
            button.SetDriveMode(GpioPinDriveMode.InputPullUp);

            var sensor = new AirQualitySensor(SensorAddress, FEZFlea.I2cBus.I2c1);
            var monitor = new AirMonitor(sensor);
            monitor.Start();
            Debug.WriteLine("[boot] sensor thread started");

            Thread.Sleep(150); // let the OLED charge pump come up before the first command
            OpenDisplay();

            var canvas = new Canvas();
            var ui = new OledUi(canvas);
            var snapshot = new AirSnapshot();

            bool wasPressed = false, longHandled = false;
            long pressStartMs = 0, lastStatusMs = Clock.NowMs, lastRotateMs = Clock.NowMs;
            int frames = 0, lastSamples = 0, dumpedPages = 0;
            long renderMs = 0, flushMs = 0;
            long ledOffMs = 0;
            bool dumpedSplash = false, dumpedWarmup = false;

            while (true)
            {
                long frameStart = Clock.NowMs;
                monitor.GetSnapshot(snapshot);

                // Button: short press = next page, long press = toggle auto-rotate
                bool pressed = button.Read() == GpioPinValue.Low;
                if (pressed && !wasPressed)
                {
                    pressStartMs = frameStart;
                    longHandled = false;
                }
                else if (pressed && !longHandled && frameStart - pressStartMs >= LongPressMs)
                {
                    longHandled = true;
                    ui.AutoRotate = !ui.AutoRotate;
                    ui.ShowToast(ui.AutoRotate ? "AUTO ROTATE ON" : "AUTO ROTATE OFF");
                }
                else if (!pressed && wasPressed && !longHandled && frameStart - pressStartMs >= 30)
                {
                    if (snapshot.State == MonitorState.Running && ui.SplashDone)
                        ui.NextPage();
                    lastRotateMs = frameStart;
                }
                wasPressed = pressed;

                if (ui.AutoRotate && snapshot.State == MonitorState.Running && frameStart - lastRotateMs >= AutoRotateMs)
                {
                    ui.NextPage();
                    lastRotateMs = frameStart;
                }

                long renderStart = Clock.NowMs;
                ui.Render(snapshot, monitor);
                long flushStart = Clock.NowMs;
                Flush(canvas);
                renderMs += flushStart - renderStart;
                flushMs += Clock.NowMs - flushStart;
                frames++;

                if (DumpFrames)
                {
                    if (!dumpedSplash && ui.ElapsedMs > 1900) { Dump(canvas, "splash"); dumpedSplash = true; }
                    if (!dumpedWarmup && ui.SplashDone && snapshot.State == MonitorState.WarmingUp && snapshot.WarmupLeftMs < 20000) { Dump(canvas, "warmup"); dumpedWarmup = true; }
                    if (snapshot.State == MonitorState.Running && (dumpedPages & (1 << ui.Page)) == 0 && ui.PageAgeMs > 1500)
                    {
                        Dump(canvas, "page" + ui.Page);
                        dumpedPages |= 1 << ui.Page;
                    }
                }

                // Status LED: blink on every new sample; fast flash when unhealthy; double blink on sensor error
                if (snapshot.ValidSamples != lastSamples)
                {
                    lastSamples = snapshot.ValidSamples;
                    ledOffMs = frameStart + 40;
                }
                bool ledOn;
                if (snapshot.State == MonitorState.SensorError)
                    ledOn = (frameStart % 1000) < 80 || ((frameStart % 1000) > 200 && (frameStart % 1000) < 280);
                else if (snapshot.State == MonitorState.Running && snapshot.AqiCategory >= Aqi.Unhealthy)
                    ledOn = (frameStart / 125) % 2 == 0;
                else
                    ledOn = frameStart < ledOffMs;
                led.Write(ledOn ? GpioPinValue.High : GpioPinValue.Low);

                if (frameStart - lastStatusMs >= StatusLogMs)
                {
                    ui.Fps = (int)(frames * 1000 / (frameStart - lastStatusMs));
                    Debug.WriteLine("[status] " + StateName(snapshot.State) + " fps " + ui.Fps +
                        " (render " + (frames > 0 ? renderMs / frames : 0) + " ms, flush " + (frames > 0 ? flushMs / frames : 0) + " ms)" +
                        " pm1 " + snapshot.Pm1 + " pm2.5 " + snapshot.Pm25 + " pm10 " + snapshot.Pm10 +
                        " aqi " + snapshot.Aqi + " (" + Aqi.Name(snapshot.AqiCategory) + (snapshot.AqiNowCast ? ", NowCast" : ", avg " + snapshot.AqiMinutes + "m") + ")" +
                        " n03 " + snapshot.Counts[0] + " ok " + snapshot.ValidSamples + " rej " + snapshot.RejectedFrames + " bus " + snapshot.BusErrors +
                        (display == null ? " [no display]" : ""));
                    frames = 0;
                    renderMs = flushMs = 0;
                    lastStatusMs = frameStart;
                }

                int wait = FrameMs - (int)(Clock.NowMs - frameStart);
                Thread.Sleep(wait > 1 ? wait : 1); // always yield so the sensor thread and debugger get time
            }
        }

        private static string StateName(MonitorState state)
        {
            switch (state)
            {
                case MonitorState.Starting: return "starting";
                case MonitorState.WarmingUp: return "warmup";
                case MonitorState.Running: return "running";
                default: return "SENSOR-ERROR";
            }
        }

        private static void OpenDisplay()
        {
            var controller = I2cController.FromName(FEZFlea.I2cBus.I2c2);
            for (int attempt = 0; attempt < 4; attempt++)
            {
                I2cDevice device = null;
                try
                {
                    var settings = SSD1306Controller.GetConnectionSettings();
                    if (attempt >= 2)
                        settings.BusSpeed = 100_000; // fall back for long wires / weak pull-ups
                    device = controller.GetDevice(settings);
                    display = new SSD1306Controller(device);
                    Debug.WriteLine("[boot] display ready at " + settings.BusSpeed / 1000 + " kHz");
                    return;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine("[boot] display init failed (" + ex.Message + "), retrying");
                    if (device != null)
                        device.Dispose();
                    display = null;
                    Thread.Sleep(250);
                }
            }
            Debug.WriteLine("[boot] no display, running headless");
            nextDisplayRetryMs = Clock.NowMs + 10_000;
        }

        private static void Flush(Canvas canvas)
        {
            if (display == null)
            {
                if (Clock.NowMs >= nextDisplayRetryMs)
                    OpenDisplay();
                return;
            }

            try
            {
                display.DrawBufferNative(canvas.Buffer);
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[display] write failed: " + ex.Message);
                display = null;
                nextDisplayRetryMs = Clock.NowMs + 2000;
            }
        }

        private static void Dump(Canvas canvas, string name)
        {
            const string hex = "0123456789ABCDEF";
            var line = new char[Canvas.W * 2];
            for (int p = 0; p < Canvas.H / 8; p++)
            {
                for (int x = 0; x < Canvas.W; x++)
                {
                    byte b = canvas.Buffer[p * Canvas.W + x];
                    line[x * 2] = hex[b >> 4];
                    line[x * 2 + 1] = hex[b & 15];
                }
                Debug.WriteLine("[fb] " + name + " " + p + " " + new string(line));
            }
        }
    }
}
