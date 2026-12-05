using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace TritonScope.Core.Transport;

/// <summary>
/// The scope through an installed VISA library (NI-VISA, Keysight IO Libraries). For PCs where VISA already owns the
/// scope with its own USBTMC driver, as on a bench that also runs UltraScope or VISA scripts: installing WinUSB with
/// Zadig there would take the scope away from them.
/// </summary>
public sealed class VisaLink : IScopeLink
{
    private readonly uint _manager;
    private uint _session;
    private uint _timeoutMs;

    private VisaLink(uint manager, uint session, string resource)
    {
        _manager = manager;
        _session = session;
        Resource = resource;
    }

    /// <summary>The VISA resource name, like "USB0::0x1AB1::0x0588::DS1EB143106627::INSTR".</summary>
    public string Resource { get; }

    public string Description => $"USB {SerialOf(Resource)} (VISA)";

    /// <summary>Whether a VISA library is installed.</summary>
    public static bool IsInstalled => Native.Load() != IntPtr.Zero;

    /// <summary>The VISA resources matching an expression; by default every USB instrument. Empty without VISA.</summary>
    public static IReadOnlyList<string> Find(string expression = "USB?*INSTR")
    {
        var found = new List<string>();
        if (!IsInstalled)
            return found;
        if (Native.viOpenDefaultRM(out uint manager) < 0)
            return found;
        try
        {
            var name = new StringBuilder(256);
            int status = Native.viFindRsrc(manager, expression, out uint list, out uint count, name);
            if (status < 0)
                return found; // VI_ERROR_RSRC_NFOUND: none
            try
            {
                found.Add(name.ToString());
                for (uint i = 1; i < count && Native.viFindNext(list, name) >= 0; i++)
                    found.Add(name.ToString());
            }
            finally
            {
                Native.viClose(list);
            }
        }
        finally
        {
            Native.viClose(manager);
        }
        return found;
    }

    public static VisaLink Open(string resource)
    {
        if (!IsInstalled)
            throw new ScopeLinkException("No VISA library is installed.");
        Check(0, Native.viOpenDefaultRM(out uint manager), "start VISA");
        int status = Native.viOpen(manager, resource, 0, 2000, out uint session);
        if (status < 0)
        {
            string text = Describe(manager, status);
            Native.viClose(manager);
            throw status == ViErrorRsrcLocked
                ? new ScopeLinkException("The scope is in use by another program. Close it (UltraScope, a script) and try again.")
                : new ScopeLinkException($"Can't open {resource}: {text}");
        }
        return new VisaLink(manager, session, resource);
    }

    public void Write(ReadOnlySpan<byte> message)
    {
        byte[] buffer = message.ToArray();
        int offset = 0;
        while (offset < buffer.Length)
        {
            byte[] part = offset == 0 ? buffer : buffer[offset..];
            Check(_session, Native.viWrite(_session, part, (uint)part.Length, out uint written), "send to the scope");
            offset += (int)written;
        }
    }

    public byte[] Read(TimeSpan timeout)
    {
        uint ms = (uint)Math.Clamp(timeout.TotalMilliseconds, 1, int.MaxValue);
        if (ms != _timeoutMs)
        {
            Check(_session, Native.viSetAttribute(_session, ViAttrTmoValue, ms), "set the timeout");
            _timeoutMs = ms;
        }
        using var reply = new MemoryStream();
        var chunk = new byte[64 * 1024];
        while (true)
        {
            int status = Native.viRead(_session, chunk, (uint)chunk.Length, out uint count);
            Check(_session, status, "read from the scope");
            reply.Write(chunk, 0, (int)count);
            if (status != ViSuccessMaxCnt)
                return reply.ToArray(); // the end of the reply (END), not just a full buffer
        }
    }

    public void Clear()
    {
        Native.viClear(_session);
    }

    public void Dispose()
    {
        if (_session != 0)
        {
            Native.viClose(_session);
            Native.viClose(_manager);
            _session = 0;
        }
    }

    /// <summary>The serial number in a USB resource name: the fourth part.</summary>
    internal static string SerialOf(string resource)
    {
        string[] parts = resource.Split("::");
        return parts.Length >= 4 ? parts[3] : resource;
    }

    private static void Check(uint session, int status, string what)
    {
        if (status >= 0)
            return;
        string text = Describe(session, status);
        throw status switch
        {
            ViErrorTmo => new TimeoutException("The scope didn't reply in time."),
            ViErrorConnLost or ViErrorInvObject or ViErrorRsrcNFound
                => new ScopeGoneException($"Can't {what}: it was unplugged or switched off ({text})."),
            _ => new ScopeLinkException($"Can't {what}: {text}"),
        };
    }

    private static string Describe(uint session, int status)
    {
        var text = new StringBuilder(256);
        return Native.viStatusDesc(session, status, text) >= 0 ? text.ToString() : $"VISA error 0x{status:X8}";
    }

    private const int ViSuccessMaxCnt = 0x3FFF0006;
    private const int ViErrorTmo = unchecked((int)0xBFFF0015);
    private const int ViErrorRsrcLocked = unchecked((int)0xBFFF000F);
    private const int ViErrorRsrcNFound = unchecked((int)0xBFFF0011);
    private const int ViErrorConnLost = unchecked((int)0xBFFF00A6);
    private const int ViErrorInvObject = unchecked((int)0xBFFF000E);
    private const uint ViAttrTmoValue = 0x3FFF001A;

    /// <summary>The VISA C library, loaded by name on first use: visa64/visa32 on Windows, libvisa on Linux.</summary>
    private static class Native
    {
        private const string Library = "visa";
        private static IntPtr _handle;
        private static bool _tried;

        static Native()
        {
            NativeLibrary.SetDllImportResolver(typeof(Native).Assembly, Resolve);
        }

        public static IntPtr Load()
        {
            if (_tried)
                return _handle;
            _tried = true;
            string[] names = OperatingSystem.IsWindows()
                ? new[] { Environment.Is64BitProcess ? "visa64.dll" : "visa32.dll" }
                : new[] { "libvisa.so", "libvisa.so.0", "/Library/Frameworks/VISA.framework/VISA" };
            foreach (string name in names)
                if (NativeLibrary.TryLoad(name, out _handle))
                    break;
            return _handle;
        }

        private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? path) =>
            name == Library ? Load() : IntPtr.Zero;

        // ViSession, ViFindList and ViObject are 32-bit; ViAttrState is pointer-sized on 64-bit VISA.
        [DllImport(Library)] public static extern int viOpenDefaultRM(out uint manager);
        [DllImport(Library, CharSet = CharSet.Ansi)] public static extern int viFindRsrc(uint manager, string expression, out uint list, out uint count, StringBuilder name);
        [DllImport(Library, CharSet = CharSet.Ansi)] public static extern int viFindNext(uint list, StringBuilder name);
        [DllImport(Library, CharSet = CharSet.Ansi)] public static extern int viOpen(uint manager, string resource, uint mode, uint timeout, out uint session);
        [DllImport(Library)] public static extern int viClose(uint obj);
        [DllImport(Library)] public static extern int viSetAttribute(uint obj, uint attribute, nuint value);
        [DllImport(Library)] public static extern int viWrite(uint session, byte[] buffer, uint count, out uint written);
        [DllImport(Library)] public static extern int viRead(uint session, byte[] buffer, uint count, out uint read);
        [DllImport(Library)] public static extern int viClear(uint session);
        [DllImport(Library, CharSet = CharSet.Ansi)] public static extern int viStatusDesc(uint obj, int status, StringBuilder text);
    }
}
