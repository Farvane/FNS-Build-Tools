// FNS Build Tools (vanilla mod): pollers driven by the kit tick. The plugin used Avalonia DispatcherTimers to wait for the
// server (gates, teleports, stops); the mod polls once per frame instead. A poller returns true when it is finished.
#nullable enable
using System;
using System.Collections.Generic;

namespace Farvane.BuildTools.Mod;

/// <summary>Frame-driven pollers (UI thread).</summary>
internal sealed class BtTasks
{
    public static readonly BtTasks Session = new BtTasks();

    private readonly List<(Func<bool> Poll, DateTime Next, TimeSpan Every)> _pollers = new List<(Func<bool>, DateTime, TimeSpan)>();

    private BtTasks()
    {
    }

    /// <summary>Calls <paramref name="poll"/> every <paramref name="every"/> until it returns true (or throws).</summary>
    public void Every(TimeSpan every, Func<bool> poll) => _pollers.Add((poll, DateTime.UtcNow + every, every));

    public void Tick()
    {
        DateTime now = DateTime.UtcNow;
        for (int i = _pollers.Count - 1; i >= 0; i--)
        {
            (Func<bool> poll, DateTime next, TimeSpan every) = _pollers[i];
            if (now < next)
                continue;

            bool done;
            try
            {
                done = poll();
            }
            catch (Exception error)
            {
                BtLog.Info("background step failed: " + error);
                done = true;
            }

            if (done)
                _pollers.RemoveAt(i);
            else
                _pollers[i] = (poll, now + every, every);
        }
    }

    /// <summary>Drops every poller (world left).</summary>
    public void Clear() => _pollers.Clear();
}
