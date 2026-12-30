using System;
using GHIElectronics.TinyCLR.Devices.I2c;

namespace NF.AirQuality
{
    /// <summary>
    /// Driver for the DFRobot Gravity PM2.5 air quality sensor (SEN0460, Plantower core) over I2C.
    /// All twelve data registers (0x05..0x1C) are read in one burst so every value of a frame comes from
    /// the same sensor measurement.
    /// </summary>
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

        // Indexes into the frame returned by TryReadFrame (register order).
        public const int Pm1Standard = 0, Pm25Standard = 1, Pm10Standard = 2;
        public const int Pm1Atmosphere = 3, Pm25Atmosphere = 4, Pm10Atmosphere = 5;
        public const int Count03 = 6, Count05 = 7, Count10 = 8, Count25 = 9, Count50 = 10, Count100 = 11;
        public const int FrameValues = 12;

        public const int Invalid = -1;

        private readonly I2cDevice i2cDevice;
        private readonly byte[] register = new byte[1];
        private readonly byte[] frame = new byte[FrameValues * 2];
        private readonly byte[] word = new byte[2];
        private readonly byte[] single = new byte[1];

        public AirQualitySensor(byte address, string i2cBus)
        {
            var controller = I2cController.FromName(i2cBus);
            i2cDevice = controller.GetDevice(new I2cConnectionSettings(address, 100_000));
        }

        /// <summary>Reads all PM and particle-count registers in one transaction. Returns false on a bus error.</summary>
        public bool TryReadFrame(int[] values)
        {
            register[0] = PARTICLE_PM1_0_STANDARD;
            try
            {
                i2cDevice.WriteRead(register, frame);
            }
            catch
            {
                return false;
            }

            for (int i = 0; i < FrameValues; i++)
                values[i] = (frame[i * 2] << 8) | frame[i * 2 + 1];
            return true;
        }

        /// <summary>PM concentration in ug/m3, or <see cref="Invalid"/> on a bus error.</summary>
        public int GainParticleConcentrationUgM3(byte PMtype) => ReadWord(PMtype);

        /// <summary>Number of particles per 0.1 L of air, or <see cref="Invalid"/> on a bus error.</summary>
        public int GainParticlenumEvery0_1L(byte PMtype) => ReadWord(PMtype);

        /// <summary>Sensor firmware version, or <see cref="Invalid"/> on a bus error.</summary>
        public int GainVersion()
        {
            register[0] = PARTICLENUM_GAIN_VERSION;
            try
            {
                i2cDevice.WriteRead(register, single);
                return single[0];
            }
            catch
            {
                return Invalid;
            }
        }

        public bool SetLowPower() => WriteReg(0x01, 0x01);

        public bool Awake() => WriteReg(0x01, 0x02);

        private int ReadWord(byte reg)
        {
            register[0] = reg;
            try
            {
                i2cDevice.WriteRead(register, word);
                return (word[0] << 8) | word[1];
            }
            catch
            {
                return Invalid;
            }
        }

        private bool WriteReg(byte reg, byte value)
        {
            try
            {
                i2cDevice.Write(new byte[] { reg, value });
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
