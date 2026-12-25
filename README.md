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

The current milestone is the WPF application foundation and visual shell. Playback, library scanning, and database functionality are not yet implemented. A successful CI build is not a substitute for launch testing on the target Windows machine.
