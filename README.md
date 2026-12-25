# Avero

**made for the love of music.**

A lightweight, custom-designed Windows music player focused on local music, dependable playback, and a responsive library.

## Current stage

The first milestone establishes the native WinUI 3 application shell and initial visual language. Playback, library scanning, database persistence, metadata, and online sources are intentionally not wired up yet.

## Technology

- C# and .NET 10
- WinUI 3 / Windows App SDK
- Unpackaged, self-contained x64 deployment
- SQLite for the future local library index
- Windows media APIs behind a playback abstraction

## Design principles

- Custom premium interface with restrained effects
- Balanced visual polish and resource usage
- Fast, non-blocking UI; bounded background work
- Lazy artwork loading and bounded caches
- Playback independent of library scanning
- Lowercase tagline everywhere: `made for the love of music.`

## Build

On Windows with the .NET 10 SDK:

```powershell
dotnet restore Avero/Avero.csproj
dotnet build Avero/Avero.csproj -c Release -p:Platform=x64
```
