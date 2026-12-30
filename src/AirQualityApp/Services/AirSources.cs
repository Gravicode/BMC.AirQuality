using System;
using DFRobot.AirQuality;

namespace AirQualityApp.Services
{
    /// <summary>Something that produces sensor frames in the DFRobot register layout (see <see cref="AirQualitySensor.FrameValues"/>).</summary>
    public interface IAirSource
    {
        string Name { get; }
        int Version { get; }
        bool TryRead(int[] frame);
        void Sleep();
        void Wake();
    }

    /// <summary>The DFRobot SEN0460 on the Raspberry Pi I2C bus.</summary>
    public sealed class HardwareAirSource : IAirSource
    {
        private const byte Address = 0x19; // set by the A0/A1 switches on the sensor board
        private readonly AirQualitySensor sensor;

        private HardwareAirSource(AirQualitySensor sensor)
        {
            this.sensor = sensor;
            Version = sensor.GainVersion();
        }

        public string Name => "DFRobot SEN0460 (I2C 0x19)";
        public int Version { get; }

        /// <summary>Opens the I2C sensor, or returns null when this machine has no I2C bus (e.g. a desktop PC).</summary>
        public static HardwareAirSource? TryOpen(int bus = 1)
        {
            try
            {
                return new HardwareAirSource(new AirQualitySensor(Address, bus));
            }
            catch (Exception ex)
            {
                Console.WriteLine("I2C sensor unavailable: " + ex.Message);
                return null;
            }
        }

        public bool TryRead(int[] frame) => sensor.TryReadFrame(frame);

        public void Sleep()
        {
            try { sensor.SetLowPower(); } catch { }
        }

        public void Wake()
        {
            try { sensor.Awake(); } catch { }
        }
    }

    /// <summary>Plausible fake data for running the UI without hardware (random walk with occasional smoke events).</summary>
    public sealed class SimulatedAirSource : IAirSource
    {
        private readonly Random random = new Random();
        private double pm25 = 18, eventLeft;

        public string Name => "Simulator";
        public int Version => 0;

        public bool TryRead(int[] f)
        {
            if (eventLeft <= 0 && random.NextDouble() < 0.004)
                eventLeft = 40 + random.Next(80); // a "cooking smoke" event
            double target = eventLeft > 0 ? 70 : 16;
            eventLeft--;
            pm25 += (target - pm25) * 0.05 + (random.NextDouble() - 0.5) * 2.5;
            if (pm25 < 1)
                pm25 = 1;

            int p25 = (int)Math.Round(pm25);
            int p1 = (int)Math.Round(pm25 * 0.68);
            int p10 = (int)Math.Round(pm25 * 1.18 + random.NextDouble() * 2);
            f[AirQualitySensor.Pm1Standard] = f[AirQualitySensor.Pm1Atmosphere] = p1;
            f[AirQualitySensor.Pm25Standard] = f[AirQualitySensor.Pm25Atmosphere] = p25;
            f[AirQualitySensor.Pm10Standard] = f[AirQualitySensor.Pm10Atmosphere] = p10;
            int n03 = (int)(pm25 * 36 + random.Next(40));
            f[AirQualitySensor.Count03] = n03;
            f[AirQualitySensor.Count05] = (int)(n03 * 0.86);
            f[AirQualitySensor.Count10] = (int)(n03 * 0.15);
            f[AirQualitySensor.Count25] = (int)(n03 * 0.012);
            f[AirQualitySensor.Count50] = (int)(n03 * 0.003);
            f[AirQualitySensor.Count100] = (int)(n03 * 0.001);
            return true;
        }

        public void Sleep() { }
        public void Wake() { }
    }
}
