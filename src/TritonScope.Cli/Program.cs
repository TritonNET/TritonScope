using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using TritonScope.Core.Scpi;
using TritonScope.Core.Transport;

namespace TritonScope.Cli;

/// <summary>tscope: checks the link to a DS1000E scope. See <see cref="Usage"/>.</summary>
internal static class Program
{
    private const string Usage = """
        tscope: check the link to a Rigol DS1000E (DS1102E) scope.

          tscope list                       the scopes on USB, and how each is reached
          tscope idn                        ask the scope who it is (*IDN?)
          tscope query <command>...         send commands; those with a ? print their reply
          tscope wave [CH1|CH2|MATH]        read one waveform and summarise it
                      [--raw] [--csv <file>]  RAW: the whole memory (stop the scope first)
          tscope speed [--writes]           find how fast the scope can be asked; --writes also
                                            finds the shortest safe pause between commands (it
                                            changes the grid, CH1 coupling and timebase, then
                                            puts them back)

        Options:
          --scope <serial>     which scope, when more than one is plugged in
          --visa <resource>    open this VISA resource instead of searching
          --gap <ms>           pause after a command that changes something (default 100)
          --query-gap <ms>     pause after a query's reply (default 0)
          --reply-wait <ms>    pause between a query and asking for its reply (default 0)
          --timeout <ms>       how long a reply may take (default 3000)
          --safe               the old bench scripts' slow pacing: 150 ms everywhere
        """;

    private static int Main(string[] args)
    {
        try
        {
            var options = Options.Parse(args);
            switch (options.Command)
            {
                case "list":
                    return List();
                case "idn":
                    return WithSession(options, s => Console.WriteLine(s.Identify()));
                case "query":
                    return WithSession(options, s => Query(s, options.Arguments));
                case "wave":
                    return WithSession(options, s => Wave(s, options));
                case "speed":
                    return WithSession(options, s => Speed(s, options.Flags.Contains("--writes")));
                default:
                    Console.Write(Usage);
                    return options.Command is null or "help" or "--help" or "-h" ? 0 : 1;
            }
        }
        catch (Exception e) when (e is ScopeLinkException or TimeoutException or ArgumentException)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            return 1;
        }
    }

    private static int List()
    {
        var scopes = ScopeFinder.FindUsb();
        if (scopes.Count == 0)
        {
            Console.WriteLine("No DS1000E scope found on USB.");
            Console.WriteLine("Check it's switched on, the cable is in the USB port on its back, and its USB device");
            Console.WriteLine("setting (Utility > IO Setup > USB Device) is Computer, not PictBridge.");
        }
        foreach (var scope in scopes)
        {
            Console.WriteLine($"{scope.Name,-24} via {scope.Route}");
            if (scope.Problem is not null)
                Console.WriteLine($"    {scope.Problem}");
        }
        if (OperatingSystem.IsWindows())
        {
            var visa = VisaLink.Find();
            Console.WriteLine(VisaLink.IsInstalled
                ? $"VISA is installed; its USB instruments: {(visa.Count == 0 ? "none" : string.Join(", ", visa))}"
                : "VISA isn't installed.");
        }
        return 0;
    }

    private static int WithSession(Options options, Action<ScpiSession> work)
    {
        IScopeLink link = options.Visa is not null ? VisaLink.Open(options.Visa) : OpenFound(options.Scope);
        var t = options.Timing;
        Console.Error.WriteLine($"[{link.Description}; pauses: after a command {t.AfterCommand.TotalMilliseconds} ms, " +
                                $"after a query {t.AfterQuery.TotalMilliseconds} ms, " +
                                $"before a reply {t.ReplyWait.TotalMilliseconds} ms]");
        using var session = new ScpiSession(link, options.Timing);
        work(session);
        return 0;
    }

    private static IScopeLink OpenFound(string? serial)
    {
        var scopes = ScopeFinder.FindUsb().Where(s => serial is null || s.Serial == serial).ToList();
        if (scopes.Count == 0)
            throw new ScopeLinkException(serial is null
                ? "No DS1000E scope found on USB. Run \"tscope list\" for what to check."
                : $"No DS1000E scope with serial number {serial} found on USB.");
        var usable = scopes.Where(s => s.Open is not null).ToList();
        if (usable.Count == 0)
            throw new ScopeLinkException(scopes[0].Problem ?? "The scope can't be opened.");
        if (usable.Count > 1)
            throw new ArgumentException(
                $"More than one scope is plugged in ({string.Join(", ", usable.Select(s => s.Serial))}): pick one with --scope.");
        return usable[0].Open!();
    }

    private static void Query(ScpiSession session, IReadOnlyList<string> commands)
    {
        if (commands.Count == 0)
            throw new ArgumentException("Give the commands to send, like: tscope query \":TRIG:STAT?\"");
        foreach (string command in commands)
        {
            if (command.Contains('?'))
                Console.WriteLine($"{command,-28} {session.Query(command)}");
            else
            {
                session.Send(command);
                Console.WriteLine($"{command,-28} sent");
            }
        }
    }

    private static void Wave(ScpiSession session, Options options)
    {
        string source = (options.Arguments.FirstOrDefault() ?? "CH1").ToUpperInvariant() switch
        {
            "CH1" or "CHAN1" or "CHANNEL1" => "CHAN1",
            "CH2" or "CHAN2" or "CHANNEL2" => "CHAN2",
            "MATH" => "MATH",
            var other => throw new ArgumentException($"Unknown source {other}: use CH1, CH2 or MATH."),
        };
        bool raw = options.Flags.Contains("--raw");
        string status = session.Query(":TRIG:STAT?");
        string mode = session.Query(":WAV:POIN:MODE?");
        double scale = source == "MATH" ? double.NaN : session.QueryNumber($":{source}:SCAL?");
        double offset = source == "MATH" ? double.NaN : session.QueryNumber($":{source}:OFFS?");
        double timeScale = session.QueryNumber(":TIM:SCAL?");
        string wantedMode = raw ? "RAW" : "NORM";
        bool switchMode = !mode.StartsWith(wantedMode[..3], StringComparison.OrdinalIgnoreCase);
        if (switchMode)
            session.Send($":WAV:POIN:MODE {wantedMode}");

        var clock = Stopwatch.StartNew();
        byte[] reply = session.QueryBytes($":WAV:DATA? {source}");
        long ms = clock.ElapsedMilliseconds;
        byte[] data = BlockData.Strip(reply);
        if (switchMode)
            session.Send($":WAV:POIN:MODE {mode}");

        int header = reply.Length - data.Length;
        Console.WriteLine($"trigger status {status}, points mode {mode}{(raw ? " (read as RAW)" : "")}, {ScopeFormat(timeScale)}s/div");
        Console.WriteLine($"{reply.Length} bytes in {ms} ms; header \"{Encoding.ASCII.GetString(reply, 0, header)}\", {data.Length} data bytes");
        if (data.Length == 0)
            return;
        Console.WriteLine($"first bytes: {Convert.ToHexString(data.AsSpan(0, Math.Min(24, data.Length)))}");
        Console.WriteLine($"last bytes:  {Convert.ToHexString(data.AsSpan(Math.Max(0, data.Length - 24)))}");
        Console.WriteLine($"byte range {data.Min()}..{data.Max()} (screen top 25, centre 125, bottom 225)");
        double[]? volts = double.IsNaN(scale) ? null : Ds1000e.ToVolts(data, scale, offset);
        if (volts is not null)
            Console.WriteLine($"{source} {ScopeFormat(scale)}V/div, offset {ScopeFormat(offset)}V: " +
                              $"min {ScopeFormat(volts.Min())}V, max {ScopeFormat(volts.Max())}V, " +
                              $"Vpp {ScopeFormat(volts.Max() - volts.Min())}V");
        Plot(data);
        if (options.Csv is not null)
        {
            var lines = new List<string> { volts is null ? "index,byte" : "index,byte,volts" };
            for (int i = 0; i < data.Length; i++)
                lines.Add(volts is null ? $"{i},{data[i]}" : string.Create(CultureInfo.InvariantCulture, $"{i},{data[i]},{volts[i]:G6}"));
            File.WriteAllLines(options.Csv, lines);
            Console.WriteLine($"saved {options.Csv}");
        }
    }

    /// <summary>The waveform as text, 100 columns by 20 rows, with the screen's range (bytes 25 to 225) top to bottom.</summary>
    private static void Plot(byte[] data)
    {
        const int width = 100, height = 20;
        var rows = Enumerable.Range(0, height).Select(_ => Enumerable.Repeat(' ', width).ToArray()).ToArray();
        int count = Math.Min(data.Length, 600);
        for (int i = 0; i < count; i++)
        {
            int x = i * width / count;
            int y = Math.Clamp((data[i] - 25) * height / 200, 0, height - 1);
            rows[y][x] = '*';
        }
        rows[height / 2] = rows[height / 2].Select(c => c == ' ' ? '-' : c).ToArray();
        Console.WriteLine($"+{new string('-', width)}+ first {count} points");
        foreach (var row in rows)
            Console.WriteLine($"|{new string(row)}|");
        Console.WriteLine($"+{new string('-', width)}+");
    }

    /// <summary>Times queries at shorter and shorter pauses; with --writes, also finds the shortest pause between
    /// commands that doesn't garble them.</summary>
    private static void Speed(ScpiSession session, bool writes)
    {
        var start = session.Timing;
        Console.WriteLine("pause after a query, before a reply | status ms  waveform ms  frames/s*  result");
        foreach (var (query, wait) in new[] { (150, 150), (50, 20), (20, 0), (0, 0) })
        {
            session.Timing = start with { AfterQuery = TimeSpan.FromMilliseconds(query), ReplyWait = TimeSpan.FromMilliseconds(wait) };
            var queries = new List<double>();
            var waves = new List<double>();
            string result = "ok";
            try
            {
                var clock = new Stopwatch();
                for (int i = 0; i < 10; i++)
                {
                    clock.Restart();
                    string status = session.Query(":TRIG:STAT?");
                    queries.Add(clock.Elapsed.TotalMilliseconds);
                    if (status.Length == 0 || status.Any(c => c < ' ' || c > '~'))
                        throw new ScopeLinkException($"garbled status \"{status}\"");
                }
                for (int i = 0; i < 5; i++)
                {
                    clock.Restart();
                    byte[] data = session.QueryBlock(":WAV:DATA? CHAN1");
                    waves.Add(clock.Elapsed.TotalMilliseconds);
                    if (data.Length < 600)
                        throw new ScopeLinkException($"short waveform ({data.Length} bytes)");
                }
            }
            catch (Exception e) when (e is ScopeLinkException or TimeoutException)
            {
                result = e.Message;
            }
            // A live frame: the trigger status and both channels' waveforms. Each time includes the pause before it.
            double q = queries.DefaultIfEmpty(double.NaN).Average();
            double w = waves.DefaultIfEmpty(double.NaN).Average();
            Console.WriteLine($"{query,19}  {wait,12} | {q,9:F1}  {w,11:F1}  {1000 / (q + 2 * w),9:F1}  {result}");
            if (result != "ok")
                break;
        }
        Console.WriteLine("* one live frame = the trigger status and two channels' waveforms");
        session.Timing = start;
        if (writes)
            CommandPauses(session);
    }

    /// <summary>
    /// Sends bursts of four commands at shorter and shorter pauses, and reads them back after a quiet second (a setting
    /// takes a while to show). Stops at the first burst that didn't land, then puts the settings back.
    /// </summary>
    private static void CommandPauses(ScpiSession session)
    {
        var safe = ScpiTiming.Safe with { Timeout = session.Timing.Timeout };
        session.Timing = safe;
        string grid = session.Query(":DISP:GRID?");
        string coupling = session.Query(":CHAN1:COUP?");
        double scale = session.QueryNumber(":TIM:SCAL?");
        double offset = session.QueryNumber(":TIM:OFFS?");
        double other = NextTimebase(scale);
        string otherGrid = grid == "HALF" ? "FULL" : "HALF";
        string otherCoupling = coupling == "AC" ? "DC" : "AC";
        var bursts = new[]
        {
            (Grid: otherGrid, Coupling: otherCoupling, Scale: other),
            (Grid: grid, Coupling: coupling, Scale: scale),
        };
        Console.WriteLine();
        Console.WriteLine("pause between commands | bursts that landed");
        int? safest = null;
        try
        {
            foreach (int pause in new[] { 150, 100, 50, 20 })
            {
                int landed = 0;
                string? wrong = null;
                for (int round = 0; round < 3 && wrong is null; round++)
                {
                    foreach (var b in bursts)
                    {
                        session.Timing = safe with { AfterCommand = TimeSpan.FromMilliseconds(pause) };
                        session.Send($":DISP:GRID {b.Grid}");
                        session.Send($":CHAN1:COUP {b.Coupling}");
                        session.Send(string.Create(CultureInfo.InvariantCulture, $":TIM:SCAL {b.Scale:G4}"));
                        session.Send($":DISP:GRID {b.Grid}");
                        System.Threading.Thread.Sleep(1000);
                        session.Timing = safe;
                        string g = session.Query(":DISP:GRID?"), c = session.Query(":CHAN1:COUP?");
                        double t = session.QueryNumber(":TIM:SCAL?");
                        if (g == b.Grid && c == b.Coupling && Math.Abs(t / b.Scale - 1) < 1e-3)
                            landed++;
                        else
                        {
                            wrong = $"sent {b.Grid}, {b.Coupling}, {ScopeFormat(b.Scale)}s/div; read back {g}, {c}, {ScopeFormat(t)}s/div";
                            break;
                        }
                    }
                }
                Console.WriteLine($"{pause,19} ms | {landed} of {(wrong is null ? landed : landed + 1)}{(wrong is null ? "" : "  garbled: " + wrong)}");
                if (wrong is not null)
                    break;
                safest = pause;
            }
        }
        finally
        {
            session.Timing = safe;
            session.Send($":DISP:GRID {grid}");
            session.Send($":CHAN1:COUP {coupling}");
            session.Send(string.Create(CultureInfo.InvariantCulture, $":TIM:SCAL {scale:G4}"));
            session.Send(string.Create(CultureInfo.InvariantCulture, $":TIM:OFFS {offset:G6}"));
            System.Threading.Thread.Sleep(1000);
            Console.WriteLine($"put back: grid {session.Query(":DISP:GRID?")}, CH1 {session.Query(":CHAN1:COUP?")}, " +
                              $"{ScopeFormat(session.QueryNumber(":TIM:SCAL?"))}s/div, offset {ScopeFormat(session.QueryNumber(":TIM:OFFS?"))}s");
        }
        Console.WriteLine(safest is null
            ? "Even 150 ms garbled a burst: check the scope."
            : $"Shortest pause with no garbled burst this time: {safest} ms. Garbles come and go near the limit " +
              $"(20 ms garbled 1 burst in 5 on the bench scope), so leave a wide margin: the default is " +
              $"{ScpiTiming.Default.AfterCommand.TotalMilliseconds} ms.");
    }

    /// <summary>The next timebase up in the scope's 1-2-5 steps, or down from the slowest.</summary>
    private static double NextTimebase(double scale)
    {
        double decade = Math.Pow(10, Math.Floor(Math.Log10(scale) + 1e-9));
        double mantissa = Math.Round(scale / decade);
        double next = (mantissa < 2 ? 2 : mantissa < 5 ? 5 : 10) * decade;
        return next > 50 ? scale / 2.5 : next;
    }

    private static string ScopeFormat(double value)
    {
        double a = Math.Abs(value);
        var (div, prefix) = a == 0 ? (1, "") : a < 1e-6 ? (1e-9, "n") : a < 1e-3 ? (1e-6, "u") : a < 1 ? (1e-3, "m") : (1, "");
        return (value / div).ToString("0.###", CultureInfo.InvariantCulture) + " " + prefix;
    }

    private sealed class Options
    {
        public string? Command { get; private set; }
        public List<string> Arguments { get; } = new();
        public HashSet<string> Flags { get; } = new();
        public string? Scope { get; private set; }
        public string? Visa { get; private set; }
        public string? Csv { get; private set; }
        public ScpiTiming Timing { get; private set; } = ScpiTiming.Default;

        public static Options Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value.");
                TimeSpan Ms() => int.TryParse(Next(), out int ms) && ms >= 0
                    ? TimeSpan.FromMilliseconds(ms)
                    : throw new ArgumentException($"{a} needs a number of milliseconds.");
                switch (a)
                {
                    case "--scope": o.Scope = Next(); break;
                    case "--visa": o.Visa = Next(); break;
                    case "--csv": o.Csv = Next(); break;
                    case "--gap": o.Timing = o.Timing with { AfterCommand = Ms() }; break;
                    case "--query-gap": o.Timing = o.Timing with { AfterQuery = Ms() }; break;
                    case "--safe": o.Timing = ScpiTiming.Safe with { Timeout = o.Timing.Timeout }; break;
                    case "--reply-wait": o.Timing = o.Timing with { ReplyWait = Ms() }; break;
                    case "--timeout": o.Timing = o.Timing with { Timeout = Ms() }; break;
                    case "--raw" or "--writes": o.Flags.Add(a); break;
                    default:
                        if (o.Command is null)
                            o.Command = a;
                        else
                            o.Arguments.Add(a);
                        break;
                }
            }
            return o;
        }
    }
}
