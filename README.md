# Avero

**made for the love of music.**

Avero is a native Windows music player focused on reliable local playback, a carefully designed interface, and a responsive library that stays lightweight.

## Product direction

- Native C# / .NET 10 / WPF.
- Dark-first premium interface with a restrained warm accent.
- Local library and playback first; online integrations only after the local experience is dependable.
- No browser shell or Windows App SDK.
- Reliability and performance take priority over feature count.

## Repository layout

- `Avero/` — Windows application.
- `Assets/Branding/` — approved Avero artwork.
- `docs/` — architecture and engineering notes.

## Build

On Windows with the .NET 10 SDK:

```powershell
dotnet restore .\Avero\Avero.csproj
dotnet build .\Avero\Avero.csproj -c Release -p:Platform=x64
dotnet publish .\Avero\Avero.csproj -c Release -r win-x64 --self-contained true -p:Platform=x64
```

## Playback architecture

Playback uses one NAudio/WASAPI output path with ordered decoder selection:

- **libsndfile** is preferred for broad local audio coverage, including FLAC, Ogg/Vorbis, Opus, MP3, WAV, and AIFF when the shipped native build includes the relevant codec.
- **Windows Media Foundation** is the Windows-native compatibility path for formats such as AAC/M4A and WMA.
- The existing Windows media-player and optional FFmpeg process paths remain compatibility fallbacks while decoder coverage is validated.
- Playback sessions share one lifecycle for play, pause, seek, stop, volume, track transitions, and resource cleanup.

The decoder policy has automated unit tests in `Avero.Tests`. Windows CI also loads the exact bundled libsndfile binary and performs generated-fixture encode/decode checks for WAV, AIFF, FLAC, Ogg/Vorbis, Opus, MP3, AAC/MP4, and WMA (where the Windows encoder is available) before publishing the self-contained x64 build. CI verifies compilation and policy behavior; it does not prove audio output on every Windows device or validate every real-world media file. Manual playback validation remains a release gate.

## Playback diagnostics

A one-command, read-only PowerShell collector is available at `tools/Collect-AveroDiagnostics.ps1`. Run it after reproducing a playback issue and closing Avero:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tools\Collect-AveroDiagnostics.ps1
```

It creates a ZIP on the Desktop containing recent Avero logs, relevant Windows application crash events, audio endpoint and driver details, OS/build information, and app version/hash information when the executable is found. It does not require administrator rights and does not upload anything. Absolute paths are redacted by default. Crash dumps are excluded unless explicitly requested with `-IncludeCrashDumps`; dumps can contain sensitive memory contents.
