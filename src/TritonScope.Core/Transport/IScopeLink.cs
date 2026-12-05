using System;
using System.IO;

namespace TritonScope.Core.Transport;

/// <summary>A connection to the scope that carries whole messages: one command out, one reply back.</summary>
public interface IScopeLink : IDisposable
{
    /// <summary>What the link is, in a few words for the user, like "USB DS1EB143106627 (WinUSB)".</summary>
    string Description { get; }

    /// <summary>Sends one complete message (a command line).</summary>
    void Write(ReadOnlySpan<byte> message);

    /// <summary>Reads one complete reply. Throws <see cref="TimeoutException"/> if none comes in time.</summary>
    byte[] Read(TimeSpan timeout);

    /// <summary>Gets the link back into a known state after a timeout or a broken reply, dropping anything half sent or
    /// half read.</summary>
    void Clear();
}

/// <summary>The link to the scope failed: it was unplugged, it can't be opened, or it broke the protocol.</summary>
public class ScopeLinkException : IOException
{
    public ScopeLinkException(string message) : base(message) { }
    public ScopeLinkException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>The scope is no longer there (unplugged or switched off); clearing the link won't help.</summary>
public sealed class ScopeGoneException : ScopeLinkException
{
    public ScopeGoneException(string message) : base(message) { }
    public ScopeGoneException(string message, Exception inner) : base(message, inner) { }
}
