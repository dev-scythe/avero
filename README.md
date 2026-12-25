# Avero

**made for the love of music.**

Avero is a native Windows music player focused on a beautiful custom interface, reliable local playback, and a responsive library that stays lightweight.

## Product decisions

- Visual direction: custom premium.
- Priority: balanced performance and appearance.
- Dark-first design with a restrained warm accent.
- Native C# / .NET 10 / WinUI 3.
- Local library and playback first; online source integrations later.
- No browser shell or heavyweight cross-platform UI framework.

## Repository layout

- `Avero/` — Windows application and UI.
- `Assets/Branding/` — approved Avero logo artwork.
- `docs/` — architecture and engineering notes (to be added as implementation progresses).

## Build

Requirements: Windows 10/11 SDK, .NET 10 SDK, and the Windows App SDK NuGet package restore.

```powershell
dotnet restore .\Avero\Avero.csproj
dotnet build .\Avero\Avero.csproj -c Debug -p:Platform=x64
```

The first milestone is a launchable UI shell only. Playback, library scanning, and database functionality are intentionally not represented as implemented yet.
