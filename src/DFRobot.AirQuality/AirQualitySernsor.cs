using System.Device.I2c;

namespace DFRobot.AirQuality
{
    public class AirQualitySensor
    {
        //Select PM type
        public const byte PARTICLE_PM1_0_STANDARD = 0X05;
        public const byte PARTICLE_PM2_5_STANDARD = 0X07;
        public const byte PARTICLE_PM10_STANDARD = 0X09;
        public const byte PARTICLE_PM1_0_ATMOSPHERE = 0X0B;
        public const byte PARTICLE_PM2_5_ATMOSPHERE = 0X0D;
        public const byte PARTICLE_PM10_ATMOSPHERE = 0X0F;
        public const byte PARTICLENUM_0_3_UM_EVERY0_1L_AIR = 0X11;
        public const byte PARTICLENUM_0_5_UM_EVERY0_1L_AIR = 0X13;
        public const byte PARTICLENUM_1_0_UM_EVERY0_1L_AIR = 0X15;
        public const byte PARTICLENUM_2_5_UM_EVERY0_1L_AIR = 0X17;
        public const byte PARTICLENUM_5_0_UM_EVERY0_1L_AIR = 0X19;
        public const byte PARTICLENUM_10_UM_EVERY0_1L_AIR = 0X1B;
        public const byte PARTICLENUM_GAIN_VERSION = 0X1D;

        // Indexes into the frame returned by TryReadFrame (register order 0x05..0x1C).
        public const int Pm1Standard = 0, Pm25Standard = 1, Pm10Standard = 2;
        public const int Pm1Atmosphere = 3, Pm25Atmosphere = 4, Pm10Atmosphere = 5;
        public const int Count03 = 6, Count05 = 7, Count10 = 8, Count25 = 9, Count50 = 10, Count100 = 11;
        public const int FrameValues = 12;

        private I2cDevice i2cDevice;
        private readonly byte[] frameBuffer = new byte[FrameValues * 2];

        public AirQualitySensor(byte address, int bus = 1)
        {
            var i2cConnectionSettings = new I2cConnectionSettings(bus, address);
            i2cDevice = I2cDevice.Create(i2cConnectionSettings);
        }

        /// <summary>
        /// Reads all PM and particle-count registers in one I2C transaction, so every value comes from the
        /// same sensor measurement. Returns false on a bus error.
        /// </summary>
        public bool TryReadFrame(int[] values)
        {
            try
            {
                i2cDevice.WriteRead(new byte[] { PARTICLE_PM1_0_STANDARD }, frameBuffer);
            }
            catch
            {
                return false;
            }

            for (int i = 0; i < FrameValues; i++)
                values[i] = (frameBuffer[i * 2] << 8) | frameBuffer[i * 2 + 1];
            return true;
        }

        public int GainParticleConcentrationUgM3(byte PMtype)
        {
            byte[] buf = ReadReg(PMtype, 2);
            int concentration = (buf[0] << 8) + buf[1];
            return concentration;
        }

        public int GainParticlenumEvery0_1L(byte PMtype)
        {
            byte[] buf = ReadReg(PMtype, 2);
            int particlenum = (buf[0] << 8) + buf[1];
            return particlenum;
        }

        public byte GainVersion()
        {
            byte[] version = ReadReg(PARTICLENUM_GAIN_VERSION, 1);
            return version[0];
        }

        public void SetLowPower()
        {
            byte[] mode = { 0x01 };
            WriteReg(0x01, mode);
        }

        public void Awake()
        {
            byte[] mode = { 0x02 };
            WriteReg(0x01, mode);
        }

        private void WriteReg(byte reg, byte[] data)
        {
            while (true)
            {
                try
                {
                    //i2cDevice.Write(reg, data);
                    var regdata = new List<byte>();
                    regdata.Add(reg);
                    regdata.AddRange(data);
                    //i2cDevice.Write(reg, data);
                    i2cDevice.Write(regdata.ToArray());
                    return;
                }
                catch
                {
                    Console.WriteLine("Please check connection!");
                    Thread.Sleep(1000);
                }
            }
        }

        private byte[] ReadReg(byte reg, int length)
        {
            byte[] buffer = new byte[length];
            try
            {

                //i2cDevice.Read(reg, buffer);
                i2cDevice.WriteRead(new byte[] { reg }, buffer);

            }
            catch
            {
                buffer[0] = 0xFF;
                if (length > 1)
                    buffer[1] = 0xFF;
            }
            return buffer;
        }
    }
}