using System.Text;

namespace Kodemancer.Core.Tools.Files;

/// <summary>Byte-exact file access: no EOL conversion, BOM kept, editors not locked out (LTP-043, LTP-047, DLV-089).</summary>
public static class TextFile
{
    /// <summary>Cap for whole-file operations: patch, search scan, in-memory read (LTP-043).</summary>
    public const long WholeFileCap = 1024 * 1024;

    /// <summary>Cap for streamed range reads (LTP-043).</summary>
    public const long StreamCap = 64L * 1024 * 1024;

    private static readonly UTF8Encoding Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Decodes strictly, keeping a BOM as U+FEFF so re-encoding writes it back. Null when not valid UTF-8.</summary>
    public static string? DecodeStrict(byte[] bytes)
    {
        try
        {
            return Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    public static byte[] ReadAllBytes(string path)
    {
        using var stream = OpenRead(path);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>Writes the text's UTF-8 bytes exactly; never adds a BOM or converts line endings.</summary>
    public static void WriteAllText(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var bytes = Strict.GetBytes(text);
        stream.Write(bytes);
    }

    /// <summary>
    /// Streams lines split on <c>\n</c>, each keeping its terminator (and any <c>\r</c>). Invalid
    /// UTF-8 becomes U+FFFD; a leading BOM is dropped (LTP-043, LTP-044).
    /// </summary>
    public static IEnumerable<string> ReadLines(string path)
    {
        using var reader = new StreamReader(OpenRead(path), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var line = new StringBuilder();
        var buffer = new char[8192];
        int read;
        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                line.Append(buffer[i]);
                if (buffer[i] == '\n')
                {
                    yield return line.ToString();
                    line.Clear();
                }
            }
        }
        if (line.Length > 0)
        {
            yield return line.ToString();
        }
    }
}
