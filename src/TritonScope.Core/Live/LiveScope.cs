using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using TritonScope.Core.Scpi;
using TritonScope.Core.Transport;

namespace TritonScope.Core.Live;

/// <summary>One pass of the live loop.</summary>
/// <param name="Status">":TRIG:STAT?" (RUN, WAIT, T'D, AUTO, STOP), or null while a command that changes it settles.</param>
/// <param name="Ch1">CH1's waveform points from ":WAV:DATA?", header removed; null when not fetched.</param>
/// <param name="Ch2">CH2's waveform points; null when not fetched.</param>
/// <param name="Readings">Settings and measurements read this time, query to reply. A setting whose group was changed
/// in the last <see cref="LiveScope.Settle"/> is left out: the scope would still report the old value.</param>
public sealed record LiveFrame(string? Status, byte[]? Ch1, byte[]? Ch2, IReadOnlyList<KeyValuePair<string, string>> Readings);

/// <summary>
/// Keeps a live view of the scope from a worker thread: sends the app's commands, and over and over reads the trigger
/// status, the channels' waveforms and a few of the settings, so that every setting is read every half second or so.
/// </summary>
/// <remarks>
/// <para>Commands are paced by the session. A setting changed several times before it goes out (a stepper held down)
/// is sent once, with its newest value.</para>
/// <para>The scope applies a command a while after taking it (60 to 500 ms), so for <see cref="Settle"/> after a
/// command, readings of its group (":CHAN1", ":TIM", ":TRIG" and so on) are dropped rather than undo the change on the
/// panel.</para>
/// </remarks>
public sealed class LiveScope : IDisposable
{
    /// <summary>The group of the trigger status, settled by RUN, STOP, FORCE and AUTO.</summary>
    public const string StatusGroup = "status";

    /// <summary>A settle group that stands for every group (AUTO changes everything).</summary>
    public const string AllGroups = "*";

    private readonly ScpiSession _session;
    private readonly IReadOnlyList<string> _readings;
    private readonly object _lock = new();
    private readonly List<Queued> _queue = new();
    private readonly Dictionary<string, TimeSpan> _settledUntil = new();
    private readonly AutoResetEvent _wake = new(false);
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private Thread? _thread;
    private volatile bool _stop;
    private volatile bool _refreshAll = true;
    private int _next;
    private int _unique;

    /// <param name="session">The session to the scope. The live view owns it from now on and closes it when it stops.</param>
    /// <param name="readings">The setting and measurement queries to keep reading, a few each frame.</param>
    public LiveScope(ScpiSession session, IReadOnlyList<string> readings)
    {
        _session = session;
        _readings = readings;
    }

    /// <summary>Raised on the worker thread after each pass.</summary>
    public event Action<LiveFrame>? Frame;

    /// <summary>Raised once on the worker thread if the link fails for good (unplugged, or three failures in a row).
    /// The live view has stopped and closed the session by then.</summary>
    public event Action<Exception>? Failed;

    public bool FetchCh1 { get; set; } = true;
    public bool FetchCh2 { get; set; } = true;

    /// <summary>The time from the start of one pass to the next.</summary>
    public TimeSpan FrameInterval { get; set; } = TimeSpan.FromMilliseconds(80);

    /// <summary>How long readings of a group are dropped after a command to it.</summary>
    public TimeSpan Settle { get; set; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>How many of the readings each pass reads.</summary>
    public int ReadingsPerFrame { get; set; } = 6;

    public string Description => _session.Link.Description;

    /// <summary>The commands waiting to go out, oldest first.</summary>
    public IReadOnlyList<string> Pending
    {
        get
        {
            lock (_lock)
                return _queue.ConvertAll(q => q.Command);
        }
    }

    /// <summary>Changes a setting, like Set(":CHAN1:SCAL", ":CHAN1:SCAL 0.5"). A newer value for the same key replaces
    /// one not sent yet. Settles the key's group.</summary>
    public void Set(string key, string command)
    {
        lock (_lock)
        {
            int i = _queue.FindIndex(q => q.Key == key);
            var item = new Queued(key, command, new[] { GroupOf(key) }, TimeSpan.Zero);
            if (i >= 0)
                _queue[i] = item;
            else
                _queue.Add(item);
        }
        _wake.Set();
    }

    /// <summary>Sends an action, like ":RUN" or ":FORC", settling the groups it changes.</summary>
    public void Send(string command, params string[] settles) => Send(command, TimeSpan.Zero, settles);

    /// <summary>Sends an action that keeps the scope busy, like ":AUTO": asks nothing for <paramref name="quiet"/>
    /// after it, then reads every setting again.</summary>
    public void Send(string command, TimeSpan quiet, params string[] settles)
    {
        lock (_lock)
            _queue.Add(new Queued($"#{_unique++}", command, settles, quiet));
        _wake.Set();
    }

    /// <summary>Reads every setting in the next pass, as at the start.</summary>
    public void RefreshAll() => _refreshAll = true;

    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "TritonScope live" };
        _thread.Start();
    }

    /// <summary>Stops the live view, gives the scope its own keys back, and closes the session.</summary>
    public void Stop()
    {
        _stop = true;
        _wake.Set();
        if (_thread is { } t && t != Thread.CurrentThread)
            t.Join(TimeSpan.FromSeconds(5));
    }

    public void Dispose() => Stop();

    /// <summary>The settle group of a key or query: its first part, like ":CHAN1" for ":CHAN1:SCAL".</summary>
    public static string GroupOf(string keyOrQuery)
    {
        int end = keyOrQuery.IndexOfAny(new[] { ':', ' ', '?' }, 1);
        return end < 0 ? keyOrQuery : keyOrQuery[..end];
    }

    private void Run()
    {
        Exception? failure = null;
        try
        {
            int failures = 0;
            while (!_stop)
            {
                var started = _clock.Elapsed;
                try
                {
                    DrainCommands();
                    var frame = ReadFrame();
                    failures = 0;
                    Frame?.Invoke(frame);
                }
                catch (Exception e) when (e is TimeoutException or ScopeLinkException && e is not ScopeGoneException)
                {
                    if (++failures >= 3)
                        throw;
                }
                // Wait for the next pass, sending commands as they come.
                while (!_stop)
                {
                    var left = FrameInterval - (_clock.Elapsed - started);
                    if (left <= TimeSpan.Zero)
                        break;
                    if (_wake.WaitOne(left))
                        DrainCommands();
                }
            }
        }
        catch (Exception e)
        {
            // Anything else would end the app from this thread: report it like a broken link.
            failure = e;
        }
        finally
        {
            if (failure is not ScopeGoneException)
            {
                try
                {
                    // In remote mode the scope ignores its own keys; FORCE gives them back.
                    _session.Send(":KEY:FORC");
                }
                catch (Exception e) when (e is TimeoutException or IOException) { }
            }
            _session.Dispose();
            if (failure is not null)
                Failed?.Invoke(failure);
        }
    }

    private void DrainCommands()
    {
        while (!_stop)
        {
            Queued item;
            lock (_lock)
            {
                if (_queue.Count == 0)
                    return;
                item = _queue[0];
                _queue.RemoveAt(0);
            }
            _session.Send(item.Command);
            var until = _clock.Elapsed + Settle;
            if (item.Quiet > TimeSpan.Zero)
            {
                // Nothing is asked while the scope is busy; afterwards its settings are final, so read them all.
                var end = _clock.Elapsed + item.Quiet;
                while (!_stop && _clock.Elapsed < end)
                    Thread.Sleep(50);
                until = _clock.Elapsed;
                _refreshAll = true;
            }
            lock (_lock)
                foreach (string group in item.Settles)
                    _settledUntil[group] = until;
        }
    }

    private LiveFrame ReadFrame()
    {
        var start = _clock.Elapsed;
        string status = _session.Query(":TRIG:STAT?");
        string? shownStatus = Settled(StatusGroup, start) ? null : status;
        byte[]? ch1 = FetchCh1 ? _session.QueryBlock(":WAV:DATA? CHAN1") : null;
        byte[]? ch2 = FetchCh2 ? _session.QueryBlock(":WAV:DATA? CHAN2") : null;

        var readings = new List<KeyValuePair<string, string>>();
        int count = _refreshAll ? _readings.Count : Math.Min(ReadingsPerFrame, _readings.Count);
        if (_refreshAll)
            _next = 0;
        _refreshAll = false;
        for (int i = 0; i < count; i++)
        {
            string query = _readings[_next];
            _next = (_next + 1) % _readings.Count;
            var asked = _clock.Elapsed;
            string reply = _session.Query(query);
            if (!Settled(GroupOf(query), asked))
                readings.Add(new(query, reply));
        }
        return new LiveFrame(shownStatus, ch1, ch2, readings);
    }

    private readonly record struct Queued(string Key, string Command, string[] Settles, TimeSpan Quiet);

    /// <summary>Whether a command to the group went out within <see cref="Settle"/> before the time.</summary>
    private bool Settled(string group, TimeSpan asked)
    {
        lock (_lock)
            return (_settledUntil.TryGetValue(group, out var until) && until > asked)
                || (_settledUntil.TryGetValue(AllGroups, out var all) && all > asked);
    }
}
