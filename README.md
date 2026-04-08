# MicAnalyzer

WPF desktop application for microphone polar pattern analysis via deconvolution.

## Quick Start

1. **Add Session**
   - click `+ Add Session`
   - choose any WAV file from your measurement folder
2. **Check Scan Preview**
   - confirm detected measurement/reference pairs
   - optionally include/exclude rows or assign missing references
3. **Process Data**
   - click `Process Selected` (or `Process All`)
4. **Open Frequency Response**
   - switch X axis to `Log`/`Lin`
   - show/hide angles and sessions for comparison
5. **Explore Other Views**
   - `Polar` for directivity
   - `Impulse Response` for time-domain IR
   - `Phase & Group Delay`
   - `Spectrogram` with `Lin/Log` frequency-axis switch

## Features

- **Up to 5 measurement sessions**, each loaded from its own folder
- **Automatic scan preview before import**
  - review detected files
  - include/exclude rows
  - manually assign missing references
- **Deconvolution methods:**
  - **Wiener** – regularized spectral division (reference required)
  - **Farina (ESS)** – swept-sine deconvolution with user-defined `f₁/f₂` (reference required)
  - **Farina (no reference)** – synthesized inverse filter for ESS recordings
  - **Direct FFT** – fallback/explicit mode for files without a reference
- **Tabs:**
  - **Frequency Response**
    - X axis **Log/Lin switch**
    - dynamic log tick labels while zooming
    - frequency markers
    - smoothing `1/48 … 1/1 octave`
    - optional `dBFS` / `dB SPL` display mode
  - **Polar**
    - circular directivity plot
    - multiple marker frequencies (up to 10)
    - optional normalization to 0°
    - per-session rotation and styling
  - **Impulse Response**
    - time-domain IR display with peak-centered time axis
  - **Phase & Group Delay**
    - phase in **degrees (°)**
    - group delay in **ms**
  - **Spectrogram**
    - selectable colormap
    - configurable dB floor
    - frequency axis **Lin/Log switch**
    - trim markers reflecting processing window
- **Parallel processing** across CPU cores
- **Dark theme** UI

## File / Folder Structure Expected

Each session folder should contain WAV files named with their angle, for example:

```text
measurement_session_1/
    mic_000deg.wav
    ref_000deg.wav
    mic_045deg.wav
    ref_045deg.wav
```

Supported filename patterns for angle parsing include:

- `mic_000deg.wav` → `0°`
- `045deg.wav` → `45°`
- `270.wav` → `270°`
- `mic_135.wav` → `135°`
- `angle_090°.wav` → `90°`

Reference detection:

- role suffixes like `_ref`, `_reference`, `_mic`, `_meas`
- keyword fallback (`ref`, `reference`)
- optional `ref/` or `reference/` subfolder

If only one reference exists, it can be reused for all angles.

## Build Requirements

- **.NET 9 SDK** – <https://dotnet.microsoft.com/download/dotnet/9>
- Windows 10/11 (WPF)

## NuGet Packages

| Package | Purpose |
|---|---|
| `ScottPlot.WPF` 5.x | charts and plotting |
| `NAudio` 2.x | WAV file loading |
| `MathNet.Numerics` 5.x | FFT and numeric routines |
| `CommunityToolkit.Mvvm` 8.x | MVVM source generators and commands |
| `Microsoft.Xaml.Behaviors.Wpf` | XAML interaction behaviors |

## Architecture

```text
MicAnalyzer/
├── Models/
│   ├── AngleMeasurement.cs
│   ├── MeasurementSession.cs
│   ├── DeconvolutionResult.cs
│   └── FrequencyAxisScale.cs
├── Services/
│   ├── AngleParser.cs
│   ├── WavLoader.cs
│   ├── DeconvolutionEngine.cs
│   ├── ResultCache.cs
│   └── AppSettings.cs
├── ViewModels/
│   ├── MainViewModel.cs
│   ├── SessionViewModel.cs
│   └── ScanPreviewViewModel.cs
├── Views/
│   ├── MainWindow.xaml
│   ├── SessionManagerView.xaml
│   ├── FrequencyResponseView.xaml
│   ├── PolarView.xaml
│   ├── ImpulseResponseView.xaml
│   ├── PhaseView.xaml
│   ├── SpectrogramView.xaml
│   ├── ScanPreviewWindow.xaml
│   └── SessionSettingsWindow.xaml
├── Converters/
│   └── ValueConverters.cs
└── Themes/
    └── Dark.xaml
```

## Notes

- This project uses **ScottPlot 5**.
- If plotting API changes in a newer version, see the ScottPlot cookbook:
  <https://scottplot.net/cookbook/5.0/>
