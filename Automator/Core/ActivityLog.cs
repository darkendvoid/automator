using System;
using System.Collections.Generic;

namespace Automator.Core;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
}

public readonly record struct LogEntry(DateTime Time, LogLevel Level, string Message);

/// <summary>Recent activity, newest last, capped so it never grows without bound.</summary>
public sealed class ActivityLog
{
    private const int Capacity = 500;
    private readonly List<LogEntry> entries = new();

    public IReadOnlyList<LogEntry> Entries => entries;

    /// <summary>Goes up on every add, so the UI can tell when to scroll to the bottom.</summary>
    public int Revision { get; private set; }

    public void Add(LogLevel level, string message)
    {
        entries.Add(new LogEntry(DateTime.Now, level, message));
        if (entries.Count > Capacity)
            entries.RemoveRange(0, entries.Count - Capacity);
        Revision++;
    }

    public void Clear()
    {
        entries.Clear();
        Revision++;
    }
}
