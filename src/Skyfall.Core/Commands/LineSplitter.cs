using System.Text;

namespace Skyfall.Core.Commands;

/// <summary>
/// Turns streamed model text into whole lines, so each command can run as soon as its line is complete.
/// </summary>
public sealed class LineSplitter
{
    private readonly StringBuilder _buffer = new();
    private bool _inFence;

    /// <summary>Feed a chunk; returns the lines it completed.</summary>
    public IReadOnlyList<string> Push(string chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return [];
        var lines = new List<string>();
        foreach (var c in chunk)
        {
            if (c == '\n')
            {
                Emit(lines);
                continue;
            }
            if (c != '\r') _buffer.Append(c);
        }
        return lines;
    }

    /// <summary>
    /// End of stream. Returns the last line if the stream finished normally; a line cut off by
    /// the token limit is dropped by passing <paramref name="truncated"/> = true.
    /// </summary>
    public IReadOnlyList<string> Flush(bool truncated = false)
    {
        var lines = new List<string>();
        if (!truncated) Emit(lines);
        _buffer.Clear();
        return lines;
    }

    /// <summary>Text of an unfinished line (for previews).</summary>
    public string Pending => _buffer.ToString();

    private void Emit(List<string> lines)
    {
        var line = _buffer.ToString();
        _buffer.Clear();
        if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
        {
            _inFence = !_inFence;
            return; // fences themselves are never commands; their contents are
        }
        if (line.Trim().Length > 0) lines.Add(line);
    }

    public bool InFence => _inFence;
}
