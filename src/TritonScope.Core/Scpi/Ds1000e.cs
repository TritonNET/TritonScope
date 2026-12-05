using System;

namespace TritonScope.Core.Scpi;

/// <summary>Facts about the Rigol DS1000E (DS1102E) that the protocol needs.</summary>
/// <remarks>
/// Seen on a DS1102E, firmware 00.03.01, over USB:
/// <list type="bullet">
/// <item>":WAV:DATA? CHANn" answers with a block header ("#800000600") and 600 points in NORMal mode, or the whole
/// memory in RAW mode when stopped (8192 points with both channels on).</item>
/// <item>After power-up a stopped scope holds no capture, but ":WAV:DATA?" still answers, with leftover memory (noise),
/// and the scope's own measurements say 99e36. ":ACQ:SAMP?" then gives 100 MSa/s whatever the timebase.</item>
/// <item>":TRIG:STAT?" answers RUN, WAIT, T'D, AUTO or STOP.</item>
/// <item>A setting takes effect after its command: queries read the old value for 60 to 500 ms, longer while other
/// queries keep the scope busy. Don't read a setting back straight after changing it.</item>
/// <item>Commands closer than 50 ms apart can garble each other (see <see cref="ScpiTiming.Default"/>). None were lost
/// at a 50 ms pause.</item>
/// </list>
/// </remarks>
public static class Ds1000e
{
    /// <summary>Rigol's USB vendor ID.</summary>
    public const ushort VendorId = 0x1AB1;

    /// <summary>The DS1000E and DS1000D series' USB product ID.</summary>
    public const ushort ProductId = 0x0588;

    /// <summary>The waveform byte at the screen's centre line. Each division is 25 counts, and larger bytes are lower
    /// on the screen: the screen runs from 225 (bottom) to 25 (top).</summary>
    public const int CentreByte = 125;

    public const int CountsPerDivision = 25;

    /// <summary>Converts waveform bytes from ":WAV:DATA?" to volts, given the channel's ":CHANn:SCAL?" (volts per
    /// division) and ":CHANn:OFFS?" (volts). The same conversion the bench scripts used.</summary>
    public static double[] ToVolts(ReadOnlySpan<byte> data, double voltsPerDivision, double offsetVolts)
    {
        var volts = new double[data.Length];
        double perCount = voltsPerDivision / CountsPerDivision;
        for (int i = 0; i < data.Length; i++)
            volts[i] = (CentreByte - data[i]) * perCount - offsetVolts;
        return volts;
    }
}
