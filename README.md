# BMC.AirQuality
This is air quality monitoring app, we are using DFRobot Air Quality Sensor.

The repository contains several front-ends for the same sensor (DFRobot Gravity PM2.5, SEN0460, I2C address `0x19`):

| Project | Runs on | Notes |
| --- | --- | --- |
| `src/NF.AirQuality` | **GHI FEZ Flea (SC13048), TinyCLR OS 3.0.4.1000** | Stand-alone device with a 128x64 SSD1306 OLED. Main firmware, described below. |
| `src/AirQualityApp` | Raspberry Pi / desktop (Avalonia 0.10, window or `--drm`) | Animated dashboard, described below. |
| `src/AirQualityGTK` | Raspberry Pi (GTK + OxyPlot) | Desktop UI with charts. |
| `src/DFRobot.AirQuality` | .NET (System.Device.I2c) | Sensor driver for the Pi apps. |
| `src/TestDriver` | .NET console | Minimal driver test. |
| `tools/TinyFlash` | Windows (net48) | Command-line build / deploy / monitor tool for TinyCLR boards. |

## Raspberry Pi dashboard (`AirQualityApp`)

A dark, animated Avalonia dashboard using the same measurement rules as the TinyCLR firmware (see *Measurement and accuracy* below).

- **AQI gauge**: 270° arc with the six EPA category segments. The arc and the number animate to each new value, and the colour blends into the new category.
- **PM1 / PM2.5 / PM10 cards**: numbers count up and down, with animated bars, the sub-index category and a PM2.5 trend arrow.
- **PM2.5 trend chart**: 1 min / 5 min / 15 min / 1 h ranges, morphing line and gradient area, auto-scaling round axis, dashed EPA Good/Moderate guides, and min/avg/max.
- **Particle counts**: six size bins on a log scale with animated bars.
- **Behaviour**: live status chip with a pulsing dot, warm-up progress banner, sensor-error banner with wiring hints, and a background tint in the AQI colour. Cards fade in and lift on hover.
- **Start / Stop**: Stop puts the sensor in low-power mode (fan and laser off); Start wakes it and warms up again.
- **Export CSV**: writes every kept sample (up to 13 h) to `Documents/airquality-<timestamp>.csv`.

When no I2C bus is available (e.g. a Windows/macOS PC), or with `--simulate`, the app runs on generated data, so the UI can be developed without the Pi.

```
dotnet run --project src/AirQualityApp                  # window (on the Pi with a desktop, or a PC)
dotnet run --project src/AirQualityApp -- --drm         # Raspberry Pi OS Lite, full-screen via DRM
dotnet run --project src/AirQualityApp -- --simulate    # force simulated data
```

The project targets net7.0. To run on a machine that only has a newer runtime, set `DOTNET_ROLL_FORWARD=Major`.

Fixed bugs from the previous version:
- The readings never appeared: `Desc` didn't raise property-changed.
- Every history entry pointed to the same object.
- The sample list was shared between threads without a lock.
- Failed reads showed up as 65535.
- The unit label said mg/m³ instead of µg/m³.

## TinyCLR device (`NF.AirQuality`)

### Hardware

| Part | Connection |
| --- | --- |
| Board | GHI FEZ Flea (SC13048 SoM), firmware **3.0.4.1000** |
| PM sensor | DFRobot SEN0460 on **I2C1**, address `0x19` |
| Display | SSD1306 128x64 OLED on **I2C2**, address `0x3C` (400 kHz, falls back to 100 kHz) |
| Button | on-board LDR button (PC13): tap = next page, hold 0.8 s = auto-rotate on/off |
| LED | on-board LED (PA8): blinks on every sample, flashes fast when the air is unhealthy, double-blinks on a sensor error |

All `GHIElectronics.TinyCLR.*` packages are pinned to **3.0.4.1000** to match the firmware. Libraries and firmware must be on the same release.

### Screens

The OLED shows an animated splash, then a **warm-up screen** (spinning fan, countdown and progress bar) for the 30 s the sensor needs to stabilise. After that, six pages auto-rotate every 7 s with a sliding transition:

1. **AIR NOW**: live PM2.5 in large digits with a trend arrow, a US AQI gauge with a spring-animated needle, and a category banner that flashes when the air is unhealthy.
2. **PM LEVELS**: PM1 / PM2.5 / PM10 bars on an auto-scaling axis, with marks at the "Unhealthy for sensitive groups" limits, plus the 1-hour PM2.5 average.
3. **PM2.5 10 MIN**: trend chart (5 s per point), dotted Good/Moderate guide lines, and min/avg/max values.
4. **PARTICLES/0.1L**: particle counts per size bin (>=0.3 ... >=10 um) on a log scale.
5. **AIR INDEX**: the US AQI value, how it was computed (NowCast or rolling average), the dominant pollutant, a category scale, and scrolling health advice.
6. **SYSTEM**: uptime, sensor firmware, sample / rejected / bus-error counters and display frame rate.

If the sensor stops answering, a blinking **SENSOR ERROR** screen appears and the firmware keeps retrying.

### Measurement and accuracy

- All 12 data registers are read in **one 24-byte I2C burst**, so PM and particle values always come from the same sensor frame.
- **Atmospheric-environment** PM values are used. These are meant for ambient air; the "standard" CF=1 values are for factory calibration conditions.
- **Invalid frames are rejected**: bus errors, `0xFFFF` values, the all-zero frames the sensor sometimes returns while updating, PM1 > PM2.5 > PM10 inconsistencies, and particle counts that increase with size.
- There is a **30 s warm-up** before values are recorded.
- The live values are a **median of the last 5 samples** (sampled at 1 Hz) to suppress spikes. The averages use every valid raw sample.
- **US EPA AQI** uses the PM2.5 breakpoints revised in May 2024 (Good = 0-9.0 ug/m3); the index is the higher of the PM2.5 and PM10 sub-indexes.
  - In the first two hours the AQI comes from the rolling average of up to the last 60 minutes.
  - Once complete hourly averages are available (75 % data completeness), the **EPA NowCast** (12 h weighted) is used.
- The old unit label "mg/m3" was wrong; values are **ug/m3**.

The firmware prints a `[status]` line every 5 s: state, fps, render and flush time, PM values, AQI and counters.

### Build and deploy (TinyFlash)

TinyFlash reuses the libraries from the installed **TinyCLR Config** (`%LOCALAPPDATA%\GHI Electronics\TinyCLR Config`). It needs neither Visual Studio nor a .NET Framework Developer Pack; it falls back to the .NET SDK's MSBuild.

```
dotnet build tools/TinyFlash/TinyFlash.csproj -c Release      # once
set TF=tools\TinyFlash\bin\Release\net48\TinyFlash.exe

%TF% ports                                  # list connected TinyCLR devices
%TF% info                                   # firmware version and deployed assemblies
%TF% run src\NF.AirQuality                  # restore + build + deploy + reboot + show Debug output
%TF% deploy src\NF.AirQuality --no-build    # flash the existing .pe files
%TF% monitor --for:30                       # Debug.WriteLine output for 30 s
%TF% reboot | pause | resume | erase --yes
```

- `--config:Release` builds an optimized image (about 15-20 % faster), but `Debug.WriteLine` output is compiled out.
- `--wait[:s]` keeps retrying the connection. If the running app blocks the debug interface, start the command and then press RESET.
- Don't kill TinyFlash while it is connected; stop it with Ctrl+C or `--for`.
- Visual Studio with the GHI TinyCLR extension also works (F5 deploys over USB).

### Code layout

| File | Role |
| --- | --- |
| `AirQualitySernsor.cs` | I2C driver (burst frame read, version, low power / wake). No retry loops that can hang. |
| `AirMonitor.cs` | 1 Hz sampling thread, frame validation, median filter, trend, chart history, minute/hour buckets, AQI and NowCast. |
| `Aqi.cs` | US EPA breakpoints (2024), categories, advice texts. |
| `Canvas.cs` | Fast 1-bpp drawing straight into the SSD1306 buffer (cached font, native fills, clipping). |
| `OledUi.cs` | Screens and animations; static layers are cached so each frame only redraws what moves. |
| `Program.cs` | Hardware setup, button, LED, display retry, status log. |

On the SC13048 managed loops are slow, so the UI avoids per-pixel calls. Static parts of each page are rendered once and copied natively each frame, which gives about **10-17 fps** on the data pages (the warm-up screen runs at about 8 fps).
