using System.Diagnostics;
using System.Text;
using System.Text.Json;
using AgentBeacon.Shared;

namespace AgentBeacon.Indicator.Core;

/// <summary>A single portable UI data file, independent of the process working directory.</summary>
public sealed class IndicatorStateStore
{
    public const string FileName = "indicator-state.json";
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private readonly string[] _legacyDirectories;
    private bool _writable = true;
    public string DataPath { get; }

    public IndicatorStateStore(string rootDirectory, params string[] legacyDirectories)
    {
        DataPath = Path.Combine(Path.GetFullPath(rootDirectory), FileName);
        _legacyDirectories = new[] { rootDirectory }.Concat(legacyDirectories)
            .Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static string ResolveRoot(string executableDirectory, string workingDirectory)
    {
        var exe = new DirectoryInfo(executableDirectory);
        // The portable layout explicitly owns its parent directory.
        if (exe.Name.Equals("indicator", StringComparison.OrdinalIgnoreCase) && exe.Parent is not null)
            return exe.Parent.FullName;
        DirectoryInfo? cursor = exe;
        for (int depth = 0; cursor is not null && depth < 8; depth++, cursor = cursor.Parent)
            if (File.Exists(Path.Combine(cursor.FullName, AgentBeaconConfig.FileName))
                || File.Exists(Path.Combine(cursor.FullName, "agentbeacon.example.json")))
                return cursor.FullName;
        if (File.Exists(Path.Combine(workingDirectory, AgentBeaconConfig.FileName)))
            return Path.GetFullPath(workingDirectory);
        return exe.FullName;
    }

    public IndicatorState Load()
    {
        if (File.Exists(DataPath))
        {
            try
            {
                var text = File.ReadAllText(DataPath);
                using var document = JsonDocument.Parse(text);
                if (!document.RootElement.TryGetProperty("version", out var version)
                    || !version.TryGetInt32(out var value) || value != IndicatorState.CurrentVersion)
                    throw new InvalidDataException("Unsupported indicator state version.");
                var state = JsonSerializer.Deserialize<IndicatorState>(text, Options)
                    ?? throw new InvalidDataException("Empty indicator state.");
                _ = new LampGroupLayout(state); // normalize duplicate seats and invalid labels
                if (state.Panel is { } panel && (!double.IsFinite(panel.RightDip)
                    || !double.IsFinite(panel.TopDip))) state.Panel = null;
                return state;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or JsonException or InvalidOperationException or InvalidDataException)
            {
                _writable = false; // don't replace unreadable data with an empty layout
                Report("load indicator state; original file preserved", ex);
                return new();
            }
        }

        var migrated = new IndicatorState();
        foreach (var directory in _legacyDirectories)
        {
            var path = Path.Combine(directory, "lamp-labels.json");
            if (!File.Exists(path)) continue;
            try
            {
                var labels = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path));
                if (labels is null) continue;
                foreach (var kv in labels)
                    if (!string.IsNullOrWhiteSpace(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                        migrated.Labels.TryAdd(kv.Key, kv.Value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Report("migrate old lamp labels", ex);
            }
        }
        if (migrated.Labels.Count > 0) Save(migrated);
        return migrated;
    }

    public bool Save(IndicatorState state)
    {
        if (!_writable) return false;
        string temporary = DataPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(state, Options));
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, DataPath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Report("save indicator state", ex);
            return false;
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Debug.WriteLine(ex); }
        }
    }

    private static void Report(string operation, Exception exception)
    {
        var text = $"[{DateTimeOffset.UtcNow:O}] {operation}: {exception}{Environment.NewLine}";
        Debug.WriteLine(text);
        try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "AgentBeacon-indicator.log"), text); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Debug.WriteLine(ex); }
    }
}
