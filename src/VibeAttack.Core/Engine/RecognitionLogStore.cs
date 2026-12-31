using System.Text;
using VibeAttack.Core.Matching;
using VibeAttack.Core.Paths;

namespace VibeAttack.Core.Engine;

public sealed class RecognitionLogStore
{
    private readonly PortablePaths _paths;
    private readonly object _fileLock = new();

    public RecognitionLogStore(PortablePaths paths)
    {
        _paths = paths ?? throw new ArgumentNullException(nameof(paths));
    }

    public string GetDailyLogPath(DateTime timestamp) =>
        Path.Combine(_paths.LogsDirectory, $"recognition-{timestamp:yyyy-MM-dd}.log");

    public static string FormatEntry(RecognitionLogEntry entry)
    {
        var sb = new StringBuilder(128);
        sb.Append('[');
        sb.Append(entry.Timestamp.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.Append("] [");
        sb.Append(entry.Status);
        sb.Append(']');

        if (entry.Score > 0)
        {
            sb.Append($" {entry.Score * 100:0}%");
        }

        if (entry.LatencyMs > 0)
        {
            sb.Append($" {entry.LatencyMs}ms");
        }

        var heard = string.IsNullOrWhiteSpace(entry.HeardText) ? "(silence)" : entry.HeardText;
        sb.Append($" | Heard: \"{heard}\"");

        if (!string.IsNullOrWhiteSpace(entry.MatchedCommandName))
        {
            var label = entry.Status == MatchStatus.Matched ? "Command" : "Closest";
            sb.Append($" | {label}: {entry.MatchedCommandName}");
        }

        if (!string.IsNullOrWhiteSpace(entry.KeysSummary))
        {
            sb.Append($" | Keys: {entry.KeysSummary}");
        }

        return sb.ToString();
    }

    public void Append(RecognitionLogEntry entry)
    {
        try
        {
            var path = GetDailyLogPath(entry.Timestamp);
            var line = FormatEntry(entry) + Environment.NewLine;

            lock (_fileLock)
            {
                Directory.CreateDirectory(_paths.LogsDirectory);
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
        }
        catch
        {
            // Best-effort logging: never disrupt voice listening or key injection.
        }
    }

    public string SaveSnapshot(IEnumerable<RecognitionLogEntry> entries, DateTime? timestamp = null)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var stamp = timestamp ?? DateTime.Now;
        var path = Path.Combine(_paths.LogsDirectory, $"saved-{stamp:yyyyMMdd-HHmmss}.log");
        var lines = entries
            .OrderBy(e => e.Timestamp)
            .Select(FormatEntry)
            .ToList();

        lock (_fileLock)
        {
            Directory.CreateDirectory(_paths.LogsDirectory);
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }

        return path;
    }
}
