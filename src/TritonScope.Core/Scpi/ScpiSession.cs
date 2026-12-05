using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using TritonScope.Core.Transport;

namespace TritonScope.Core.Scpi;

/// <summary>How fast commands go to the scope.</summary>
/// <param name="AfterCommand">The pause after a command that has no reply (one that changes a setting or presses a
/// key) before the next command. The scope applies a command after it has taken it: a query sent straight after can
/// still see the old setting.</param>
/// <param name="AfterQuery">The pause after a query's reply before the next command.</param>
/// <param name="ReplyWait">The pause between sending a query and asking for its reply.</param>
/// <param name="Timeout">How long a reply may take.</param>
public sealed record ScpiTiming(TimeSpan AfterCommand, TimeSpan AfterQuery, TimeSpan ReplyWait, TimeSpan Timeout)
{
    /// <summary>
    /// Measured on a DS1102E (firmware 00.03.01) over USB, stopped and running. Queries can follow each other at once
    /// (a waveform in 3 to 33 ms, a status in 2 ms). Commands sent closer than 50 ms apart can garble each other: at
    /// 20 ms, ":TIM:SCAL 0.1" followed by another command set 10 s/div. At 50 ms, 32 commands in a row all landed. So
    /// 100 ms after each command.
    /// </summary>
    public static ScpiTiming Default { get; } =
        new(TimeSpan.FromMilliseconds(100), TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromSeconds(3));

    /// <summary>The bench scripts' pacing: slow, and long proven with this scope.</summary>
    public static ScpiTiming Safe { get; } = new(TimeSpan.FromMilliseconds(150), TimeSpan.FromMilliseconds(150),
        TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(3));
}

/// <summary>
/// SCPI commands and queries over a link to the scope, paced so the scope keeps up. One caller at a time: the app
/// gives the session to a single worker.
/// </summary>
public sealed class ScpiSession : IDisposable
{
    private readonly IScopeLink _link;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private TimeSpan _nextAt;

    public ScpiSession(IScopeLink link, ScpiTiming? timing = null)
    {
        _link = link;
        Timing = timing ?? ScpiTiming.Default;
    }

    public ScpiTiming Timing { get; set; }

    public IScopeLink Link => _link;

    /// <summary>Sends a command that has no reply, like ":KEY:RUN".</summary>
    public void Send(string command)
    {
        Run(Timing.AfterCommand, () =>
        {
            _link.Write(Line(command));
            return Array.Empty<byte>();
        });
    }

    /// <summary>Sends a query and returns its reply as bytes, as the scope sent them.</summary>
    public byte[] QueryBytes(string query)
    {
        return Run(Timing.AfterQuery, () =>
        {
            _link.Write(Line(query));
            Pause(Timing.ReplyWait);
            return _link.Read(Timing.Timeout);
        });
    }

    /// <summary>Sends a query and returns its reply as text, trimmed. The scope ends replies without a newline.</summary>
    public string Query(string query) => Encoding.ASCII.GetString(QueryBytes(query)).Trim();

    /// <summary>Sends a query whose reply is a number, like ":CHAN1:SCAL?" (the scope replies "1.000e+00").</summary>
    public double QueryNumber(string query)
    {
        string reply = Query(query);
        if (!double.TryParse(reply, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
            throw new ScopeLinkException($"The scope replied \"{reply}\" to {query}, not a number.");
        return value;
    }

    /// <summary>Sends a query whose reply is binary data, like ":WAV:DATA? CHAN1", and returns the data without its
    /// IEEE 488.2 block header ("#9000001024") when it has one.</summary>
    public byte[] QueryBlock(string query) => BlockData.Strip(QueryBytes(query));

    /// <summary>The scope's "*IDN?" reply: maker, model, serial number, firmware.</summary>
    public string Identify() => Query("*IDN?");

    /// <summary>Waits out the pause after the last command, runs one exchange, and starts the pause after it. On a
    /// timeout or a broken reply the link is cleared, so the next command starts clean, and the error goes to the
    /// caller.</summary>
    private byte[] Run(TimeSpan pauseAfter, Func<byte[]> exchange)
    {
        Pause(_nextAt - _clock.Elapsed);
        try
        {
            return exchange();
        }
        catch (Exception e) when (e is TimeoutException or ScopeLinkException && e is not ScopeGoneException)
        {
            try
            {
                _link.Clear();
            }
            catch (Exception clear) when (clear is TimeoutException or IOException) { }
            throw;
        }
        finally
        {
            _nextAt = _clock.Elapsed + pauseAfter;
        }
    }

    private static void Pause(TimeSpan time)
    {
        if (time > TimeSpan.Zero)
            Thread.Sleep(time);
    }

    private static byte[] Line(string command) => Encoding.ASCII.GetBytes(command + "\n");

    public void Dispose() => _link.Dispose();
}

/// <summary>IEEE 488.2 definite-length blocks: '#', one digit n, n digits of length, then the data.</summary>
public static class BlockData
{
    /// <summary>The data inside a block. A reply that isn't a block comes back whole.</summary>
    public static byte[] Strip(byte[] reply)
    {
        if (reply.Length < 2 || reply[0] != (byte)'#' || reply[1] < (byte)'1' || reply[1] > (byte)'9')
            return reply;
        int digits = reply[1] - '0';
        if (reply.Length < 2 + digits)
            return reply;
        int length = 0;
        for (int i = 0; i < digits; i++)
        {
            byte b = reply[2 + i];
            if (b < (byte)'0' || b > (byte)'9')
                return reply;
            length = length * 10 + (b - '0');
        }
        int start = 2 + digits;
        return reply.AsSpan(start, Math.Min(length, reply.Length - start)).ToArray();
    }
}
