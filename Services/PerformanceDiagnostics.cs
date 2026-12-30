using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Avero.Services;

/// <summary>Low-frequency, bounded process diagnostics. It never uploads data.</summary>
public sealed class PerformanceDiagnostics : IDisposable
{
    private readonly object _sync = new();
    private readonly StringBuilder _buffer = new();
    private readonly Timer _timer;
    private readonly Process _process;
    private DateTime _lastSample = DateTime.MinValue;
    private DateTime _lastFlush = DateTime.MinValue;
    private TimeSpan _lastCpu;
    private bool _foreground = true;
    private bool _disposed;
    private DateTimeOffset _sessionStarted = DateTimeOffset.Now;
    private long _foregroundSeconds;
    private long _backgroundSeconds;
    private const int MaxBufferedChars = 64 * 1024;

    public bool IsRunning { get; private set; }
    public string CurrentLogPath => AppDiagnostics.CurrentLogPath;

    public PerformanceDiagnostics()
    {
        _process = Process.GetCurrentProcess();
        _lastCpu = _process.TotalProcessorTime;
        _timer = new Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start(string reason = "manual")
    {
        lock (_sync)
        {
            if (_disposed || IsRunning) return;
            IsRunning = true;
            _lastSample = DateTime.MinValue;
            _lastFlush = DateTime.UtcNow;
            _lastCpu = Safe(() => _process.TotalProcessorTime, TimeSpan.Zero);
            Append($"SESSION_START reason={reason} version={typeof(PerformanceDiagnostics).Assembly.GetName().Version} os={Environment.OSVersion} runtime={Environment.Version} arch={(Environment.Is64BitProcess ? "x64" : "x86")}");
            _timer.Change(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
            AppDiagnostics.LogEvent("AVD-1000", "Optional performance logging started.", $"Reason: {reason}");
        }
    }

    public void Stop(string reason = "manual")
    {
        lock (_sync)
        {
            if (!IsRunning) return;
            IsRunning = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            Append($"SESSION_STOP reason={reason} foregroundSeconds={_foregroundSeconds} backgroundSeconds={_backgroundSeconds}");
            Flush();
            AppDiagnostics.LogEvent("AVD-1001", "Optional performance logging stopped.", $"Reason: {reason}");
        }
    }

    public void SetForeground(bool foreground)
    {
        lock (_sync)
        {
            if (_foreground == foreground) return;
            _foreground = foreground;
            Append($"WINDOW_STATE state={(foreground ? "FOREGROUND" : "BACKGROUND")}");
        }
    }

    public void Snapshot(string reason = "manual")
    {
        lock (_sync)
        {
            Append($"SNAPSHOT reason={reason} {CaptureMetrics()}");
            Flush();
        }
    }

    public void RecordOperation(string name, string phase, string? details = null)
    {
        lock (_sync)
        {
            if (!IsRunning || _disposed) return;
            string resourceSnapshot;
            try
            {
                _process.Refresh();
                resourceSnapshot = $"workingSetMB={ToMb(_process.WorkingSet64):F1} privateMB={ToMb(_process.PrivateMemorySize64):F1} " +
                    $"managedHeapMB={ToMb(GC.GetTotalMemory(false)):F1} threads={_process.Threads.Count} handles={_process.HandleCount}";
            }
            catch (Exception ex) { resourceSnapshot = $"resourceSnapshotUnavailable={ex.GetType().Name}"; }
            Append($"COMPONENT_EVENT component={name} phase={phase} {resourceSnapshot} details={details}");
        }
    }

    private void Tick(object? state)
    {
        lock (_sync)
        {
            if (!IsRunning || _disposed) return;
            var now = DateTime.UtcNow;
            if (_lastSample == DateTime.MinValue || (now - _lastSample).TotalSeconds >= 5)
            {
                var elapsed = _lastSample == DateTime.MinValue ? 5 : Math.Max(1, (long)(now - _lastSample).TotalSeconds);
                if (_foreground) _foregroundSeconds += elapsed; else _backgroundSeconds += elapsed;
                Append($"SAMPLE foreground={_foreground} {CaptureMetrics()}");
                _lastSample = now;
            }
            if ((now - _lastFlush).TotalSeconds >= 2)
            {
                Flush();
                _lastFlush = now;
            }
        }
    }

    private string CaptureMetrics()
    {
        try
        {
            _process.Refresh();
            var cpu = _process.TotalProcessorTime;
            var cpuPercent = _lastSample == DateTime.MinValue ? 0 :
                Math.Max(0, (cpu - _lastCpu).TotalMilliseconds / Math.Max(1, (DateTime.UtcNow - _lastSample).TotalMilliseconds) / Environment.ProcessorCount * 100);
            _lastCpu = cpu;
            var working = _process.WorkingSet64;
            var privateBytes = _process.PrivateMemorySize64;
            var peak = _process.PeakWorkingSet64;
            var managed = GC.GetTotalMemory(false);
            var gdi = GetGuiResources(_process.Handle, 0);
            var user = GetGuiResources(_process.Handle, 1);
            return $"cpuPercent={cpuPercent:F2} cpuTimeMs={cpu.TotalMilliseconds:F0} workingSetMB={ToMb(working):F1} privateMB={ToMb(privateBytes):F1} peakWorkingSetMB={ToMb(peak):F1} managedHeapMB={ToMb(managed):F1} gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)} threads={_process.Threads.Count} handles={_process.HandleCount} gdi={gdi} user={user}";
        }
        catch (Exception ex)
        {
            return $"metricsError={ex.GetType().Name}:{ex.Message}";
        }
    }

    public void LogStorageSnapshot()
    {
        try
        {
            var install = AppContext.BaseDirectory;
            var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Avero");
            AppDiagnostics.LogEvent("AVD-1002", "Storage size snapshot",
                $"InstallBytes={DirectorySize(install)} AppDataBytes={DirectorySize(appData)} LogsBytes={DirectorySize(AppDiagnostics.LogDirectoryPath)}");
        }
        catch (Exception ex) { AppDiagnostics.LogException("AVD-1003", "Measuring storage folders", ex); }
    }

    private void Append(string line)
    {
        if (_buffer.Length > MaxBufferedChars) _buffer.Clear();
        _buffer.Append(DateTimeOffset.Now.ToString("O")).Append(' ').AppendLine(line);
    }

    private void Flush()
    {
        if (_buffer.Length == 0) return;
        var text = _buffer.ToString();
        _buffer.Clear();
        AppDiagnostics.LogRaw(text);
    }

    private static long DirectorySize(string path)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            try { total += new FileInfo(file).Length; } catch { }
        return total;
    }

    private static double ToMb(long bytes) => bytes / 1024d / 1024d;
    private static T Safe<T>(Func<T> action, T fallback) { try { return action(); } catch { return fallback; } }

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            Stop("application-exit");
            _disposed = true;
            _timer.Dispose();
            _process.Dispose();
        }
    }
}
