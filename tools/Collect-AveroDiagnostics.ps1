[CmdletBinding()]
param(
    [ValidateRange(1, 30)]
    [int]$SinceDays = 3,
    [string]$OutputDirectory,
    [switch]$IncludeFullPaths,
    [switch]$IncludeCrashDumps
)

$ErrorActionPreference = 'Stop'
$started = Get-Date
$stamp = $started.ToString('yyyyMMdd-HHmmss')
$workRoot = Join-Path $env:TEMP ("AveroDiagnostics-" + [guid]::NewGuid().ToString('N'))
$logRoot = Join-Path $workRoot 'Avero-Logs'
New-Item -ItemType Directory -Path $logRoot -Force | Out-Null

function Protect-Text {
    param([AllowNull()][string]$Text)
    if ($null -eq $Text) { return '' }
    if ($IncludeFullPaths) { return $Text }

    $safe = $Text
    if ($env:USERPROFILE) { $safe = $safe.Replace($env:USERPROFILE, '%USERPROFILE%') }
    $safe = [regex]::Replace(
        $safe,
        '(?i)\b[A-Z]:\\(?:[^\\/:*?"<>|\r\n]+\\)*[^\\/:*?"<>|\r\n]*',
        '<path-redacted>'
    )
    return $safe
}

function Save-Report {
    param(
        [Parameter(Mandatory = $true)][string]$Name,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()]$Data
    )
    $path = Join-Path $workRoot $Name
    ($Data | Out-String -Width 240) | Set-Content -LiteralPath $path -Encoding UTF8
}

function Get-SafeCim {
    param([string]$ClassName)
    try { return @(Get-CimInstance -ClassName $ClassName -ErrorAction Stop) }
    catch { return @("Unavailable: $($_.Exception.Message)") }
}

try {
    $os = Get-SafeCim 'Win32_OperatingSystem' |
        Select-Object Caption, Version, BuildNumber, OSArchitecture, LastBootUpTime
    $computer = Get-SafeCim 'Win32_ComputerSystem' |
        Select-Object Manufacturer, Model, SystemType,
            @{Name='InstalledMemoryGB';Expression={[math]::Round($_.TotalPhysicalMemory / 1GB, 1)}}
    $cpu = Get-SafeCim 'Win32_Processor' |
        Select-Object -First 1 Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed

    $dotnetRuntimes = 'Not installed (Avero is self-contained).'
    try {
        if (Get-Command dotnet -ErrorAction SilentlyContinue) {
            $dotnetRuntimes = (& dotnet --list-runtimes 2>&1 | Out-String).Trim()
        }
    }
    catch { $dotnetRuntimes = "Runtime query unavailable: $($_.Exception.Message)" }

    Save-Report 'system.txt' ([pscustomobject]@{
        CollectedAt = $started.ToString('o')
        Computer = $computer
        OperatingSystem = $os
        Processor = $cpu
        PowerShell = $PSVersionTable.PSVersion.ToString()
        DotNetRuntimes = $dotnetRuntimes
    })

    $audioEndpoints = @()
    try {
        if (Get-Command Get-PnpDevice -ErrorAction SilentlyContinue) {
            $audioEndpoints = @(Get-PnpDevice -Class AudioEndpoint -ErrorAction Stop |
                Select-Object Status, FriendlyName, Class)
        }
    }
    catch { $audioEndpoints = @("Audio endpoint query unavailable: $($_.Exception.Message)") }

    $soundDevices = Get-SafeCim 'Win32_SoundDevice' | Select-Object Name, Status, Manufacturer
    $audioDrivers = @()
    try {
        $audioDrivers = @(Get-CimInstance Win32_PnPSignedDriver -ErrorAction Stop |
            Where-Object {
                $_.DeviceClass -match 'MEDIA|AUDIOENDPOINT' -or
                $_.DeviceName -match 'audio|sound|Realtek|USB.*audio'
            } |
            Select-Object DeviceName, DriverVersion, DriverDate, Manufacturer, InfName)
    }
    catch { $audioDrivers = @("Audio driver query unavailable: $($_.Exception.Message)") }

    Save-Report 'audio-devices.txt' ([pscustomobject]@{
        AudioEndpoints = $audioEndpoints
        SoundDevices = $soundDevices
        AudioDrivers = $audioDrivers
    })

    $appProcesses = @()
    try {
        $appProcesses = @(Get-CimInstance Win32_Process -Filter "Name='Avero.exe'" -ErrorAction Stop |
            ForEach-Object {
                [pscustomobject]@{
                    ProcessId = $_.ProcessId
                    ExecutablePath = if ($IncludeFullPaths) { $_.ExecutablePath } else { '<install-path-redacted>\Avero.exe' }
                    CreationDate = $_.CreationDate
                }
            })
    }
    catch { $appProcesses = @("Avero process query unavailable: $($_.Exception.Message)") }

    $appFiles = @()
    $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    $candidatePaths = @(
        (Join-Path $env:PUBLIC 'Avero\Avero.exe'),
        (Join-Path $env:ProgramFiles 'Avero\Avero.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Avero\Avero.exe')
    )
    if ($programFilesX86) { $candidatePaths += Join-Path $programFilesX86 'Avero\Avero.exe' }
    foreach ($candidate in $candidatePaths) {
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) {
            $file = Get-Item -LiteralPath $candidate
            $appFiles += [pscustomobject]@{
                Path = if ($IncludeFullPaths) { $file.FullName } else { '<install-path-redacted>\Avero.exe' }
                Version = $file.VersionInfo.FileVersion
                ProductVersion = $file.VersionInfo.ProductVersion
                LengthBytes = $file.Length
                LastWriteTime = $file.LastWriteTime
                SHA256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
            }
        }
    }

    $ffmpegInfo = 'FFmpeg not found on PATH.'
    $ffmpeg = Get-Command ffmpeg.exe -ErrorAction SilentlyContinue
    if ($ffmpeg) { $ffmpegInfo = (& $ffmpeg.Source -version 2>&1 | Select-Object -First 1) }

    Save-Report 'avero-process-and-build.txt' ([pscustomobject]@{
        RunningAveroProcesses = $appProcesses
        CommonInstallLocations = $appFiles
        Ffmpeg = $ffmpegInfo
        LogDirectory = '%LOCALAPPDATA%\Avero\Logs'
    })

    $since = (Get-Date).AddDays(-$SinceDays)
    $eventRows = @()
    try {
        $events = Get-WinEvent -FilterHashtable @{
            LogName = 'Application'
            StartTime = $since
            Level = 1, 2, 3
        } -ErrorAction Stop

        $eventRows = @($events |
            Where-Object {
                $_.ProviderName -match 'Application Error|\.NET Runtime|Windows Error Reporting' -or
                $_.Message -match '(?i)\bAvero(\.exe)?\b'
            } |
            Select-Object -First 60 |
            ForEach-Object {
                [pscustomobject]@{
                    TimeCreated = $_.TimeCreated
                    Provider = $_.ProviderName
                    EventId = $_.Id
                    Level = $_.LevelDisplayName
                    Message = Protect-Text $_.Message
                }
            })
    }
    catch { $eventRows = @("Application event query unavailable: $($_.Exception.Message)") }
    Save-Report 'application-crash-events.txt' $eventRows

    $appLogPath = Join-Path $env:LOCALAPPDATA 'Avero\Logs'
    $copiedLogs = @()
    if (Test-Path -LiteralPath $appLogPath -PathType Container) {
        Get-ChildItem -LiteralPath $appLogPath -Filter 'avero-*.log*' -File |
            Where-Object { $_.LastWriteTime -ge $since } |
            Sort-Object LastWriteTime -Descending |
            ForEach-Object {
                $destination = Join-Path $logRoot $_.Name
                $text = Get-Content -LiteralPath $_.FullName -Raw -ErrorAction Stop
                if (-not $IncludeFullPaths) { $text = Protect-Text $text }
                Set-Content -LiteralPath $destination -Value $text -Encoding UTF8
                $copiedLogs += [pscustomobject]@{
                    Name = $_.Name
                    LastWriteTime = $_.LastWriteTime
                    SizeBytes = $_.Length
                }
            }
    }

    $historyPath = Join-Path $appLogPath 'playback-history.jsonl'
    if (Test-Path -LiteralPath $historyPath -PathType Leaf) {
        try {
            $historyDestination = Join-Path $logRoot 'playback-history.jsonl'
            $historyText = Get-Content -LiteralPath $historyPath -Raw -ErrorAction Stop
            if (-not $IncludeFullPaths) { $historyText = Protect-Text $historyText }
            Set-Content -LiteralPath $historyDestination -Value $historyText -Encoding UTF8
        }
        catch {
            Set-Content -LiteralPath (Join-Path $logRoot 'playback-history-copy-error.txt') -Value $_.Exception.Message -Encoding UTF8
        }
    }

    Save-Report 'copied-app-logs.txt' $copiedLogs

    $dumpDirectory = Join-Path $env:LOCALAPPDATA 'CrashDumps'
    $dumpMetadata = @()
    $dumps = @()
    if (Test-Path -LiteralPath $dumpDirectory -PathType Container) {
        $dumps = @(Get-ChildItem -LiteralPath $dumpDirectory -Filter 'Avero*.dmp' -File |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 5)
        $dumpMetadata = @($dumps | Select-Object Name, Length, LastWriteTime)
        if ($IncludeCrashDumps -and $dumps.Count -gt 0) {
            $latestDump = $dumps[0]
            if ($latestDump.Length -le 512MB) {
                Copy-Item -LiteralPath $latestDump.FullName -Destination (Join-Path $workRoot $latestDump.Name)
            }
            else { $dumpMetadata += 'Latest dump exceeds 512 MB and was not copied.' }
        }
    }
    Save-Report 'crash-dump-metadata.txt' $dumpMetadata

    $readme = @"
Avero diagnostic bundle
Collected: $($started.ToString('o'))
Lookback: $SinceDays day(s)

This bundle was created locally. The script does not upload or transmit anything.
It includes Windows/audio device details, Avero crash events, recent Avero logs, and bounded playback-session history.

Privacy:
- Absolute paths in logs and event messages are redacted by default.
- Use -IncludeFullPaths only if support specifically needs full paths.
- Crash dumps are not included unless -IncludeCrashDumps is specified.
- A crash dump may contain fragments of memory and personal data. Share it only when requested.

For a useful playback report, reproduce the issue first, note the approximate time and track format,
close Avero normally if possible, then run this collector. Do not rename or edit the collected logs.
"@
    Set-Content -LiteralPath (Join-Path $workRoot 'README.txt') -Value $readme -Encoding UTF8

    if (-not $OutputDirectory) {
        $desktop = [Environment]::GetFolderPath('Desktop')
        if ($desktop -and (Test-Path -LiteralPath $desktop -PathType Container)) {
            $OutputDirectory = $desktop
        }
        else { $OutputDirectory = Join-Path $env:LOCALAPPDATA 'Avero\Diagnostics' }
    }
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $zipPath = Join-Path $OutputDirectory "Avero-Diagnostics-$stamp.zip"
    Compress-Archive -Path (Join-Path $workRoot '*') -DestinationPath $zipPath -CompressionLevel Optimal -Force

    Write-Output ''
    Write-Output 'Avero diagnostics collected successfully.'
    Write-Output "Bundle: $zipPath"
    Write-Output "Lookback: $SinceDays day(s)"
    Write-Output "Application logs copied: $($copiedLogs.Count)"
    Write-Output "Relevant Windows events: $($eventRows.Count)"
    $dumpCount = 0
    if ($IncludeCrashDumps -and $dumps.Count -gt 0 -and $dumps[0].Length -le 512MB) { $dumpCount = 1 }
    Write-Output "Crash dumps copied: $dumpCount"
}
catch {
    Write-Error ("Diagnostic collection failed: " + $_.Exception.Message)
    throw
}
finally {
    if (Test-Path -LiteralPath $workRoot) {
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
