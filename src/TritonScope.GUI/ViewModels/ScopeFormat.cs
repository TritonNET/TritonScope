using System;
using System.Globalization;

namespace TritonScope.GUI.ViewModels;

/// <summary>Number formats the scope uses in its readouts.</summary>
public static class ScopeFormat
{
    private static readonly (double Factor, string Prefix)[] Prefixes =
        [(1e-9, "n"), (1e-6, "u"), (1e-3, "m"), (1, "")];

    /// <summary>Three significant digits: "312mV", "10.0mV", "1.00V", "-1.50V".</summary>
    public static string Volts(double v) => Engineering(v, "V", 3);

    /// <summary>Four significant digits: "5.000us", "200.0us", "1.000ms", "-88.00us"; zero is "0.0000s".</summary>
    public static string Seconds(double s) => s == 0 ? "0.0000s" : Engineering(s, "s", 4);

    public static string Hertz(double hz)
    {
        if (hz >= 1e9) return Engineering(hz / 1e9, "GHz", 4, prefixed: false);
        if (hz >= 1e6) return Engineering(hz / 1e6, "MHz", 4, prefixed: false);
        if (hz >= 1e3) return Engineering(hz / 1e3, "kHz", 4, prefixed: false);
        return Engineering(hz, "Hz", 4, prefixed: false);
    }

    public static string SampleRate(double sa)
    {
        if (sa >= 1e9) return Mantissa(sa / 1e9, 4) + "GSa";
        if (sa >= 1e6) return Mantissa(sa / 1e6, 4) + "MSa";
        if (sa >= 1e3) return Mantissa(sa / 1e3, 4) + "kSa";
        return Mantissa(sa, 4) + "Sa";
    }

    private static string Engineering(double value, string unit, int digits, bool prefixed = true)
    {
        if (value == 0)
            return Mantissa(0, digits) + unit;
        double abs = Math.Abs(value);
        var (factor, prefix) = (1.0, "");
        if (prefixed)
        {
            foreach (var p in Prefixes)
                if (abs >= p.Factor * 0.9995)
                    (factor, prefix) = p;
            if (abs < 1e-9)
                (factor, prefix) = (1e-9, "n");
        }
        double m = value / factor;
        // Rounding can carry into the next prefix (999.95m -> 1.000).
        if (prefixed && Math.Abs(Math.Round(m, Math.Max(0, digits - 3))) >= 1000 && prefix != "")
        {
            int i = Array.FindIndex(Prefixes, p => p.Prefix == prefix);
            (factor, prefix) = Prefixes[i + 1];
            m = value / factor;
        }
        return Mantissa(m, digits) + prefix + unit;
    }

    /// <summary>Formats with <paramref name="digits"/> significant digits and no exponent.</summary>
    private static string Mantissa(double m, int digits)
    {
        double a = Math.Abs(m);
        int intDigits = a < 1 ? 1 : (int)Math.Floor(Math.Log10(a)) + 1;
        int decimals = Math.Max(0, digits - intDigits);
        return m.ToString("F" + decimals, CultureInfo.InvariantCulture);
    }
}
