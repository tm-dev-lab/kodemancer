using System.Text;

namespace Kodemancer.Core.Tools.Commands;

/// <summary>
/// M3-22a (the owner's run showed "não é" as replacement characters): child output is UTF-8 from most tools, but <c>cmd</c> and other console programs
/// write in the console's code page (the system OEM code page on Windows, 850 on a pt-BR machine), often in the same stream (npm's
/// own lines in UTF-8, then the <c>cmd</c> error). So each line is decoded on its own: strict UTF-8 first, then the console's code
/// page for a line that is not valid UTF-8. Off Windows, or when no code page is known, a bad line is decoded as lossy UTF-8 as before.
/// </summary>
public static class ConsoleText
{
    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    static ConsoleText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The console's code page on Windows (the system OEM code page), or null elsewhere and when it is unusable.</summary>
    public static Encoding? Fallback { get; } = ConsoleCodePage();

    /// <summary>Decodes with <see cref="Fallback"/>.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes) => Decode(bytes, Fallback);

    /// <summary>Line by line: valid UTF-8 stays UTF-8; any other line is read in <paramref name="fallback"/> (lossy UTF-8 when null).</summary>
    public static string Decode(ReadOnlySpan<byte> bytes, Encoding? fallback)
    {
        if (bytes.IsEmpty)
            return string.Empty;
        var sb = new StringBuilder(bytes.Length);
        while (true)
        {
            var nl = bytes.IndexOf((byte)'\n');
            var line = nl < 0 ? bytes : bytes[..(nl + 1)];
            sb.Append(Line(line, fallback));
            if (nl < 0)
                break;
            bytes = bytes[(nl + 1)..];
            if (bytes.IsEmpty)
                break;
        }
        return sb.ToString();
    }

    private static string Line(ReadOnlySpan<byte> line, Encoding? fallback)
    {
        if (System.Text.Unicode.Utf8.IsValid(line))
            return Strict.GetString(line);
        return (fallback ?? Encoding.UTF8).GetString(line);
    }

    /// <summary>The code page by number, or null when this runtime has none of that number.</summary>
    public static Encoding? CodePage(int number)
    {
        try
        {
            return Encoding.GetEncoding(number);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static Encoding? ConsoleCodePage()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var oem = (int)Windows.NativeMethods.GetOEMCP();
        return oem is 0 or 65001 ? null : CodePage(oem);
    }
}
