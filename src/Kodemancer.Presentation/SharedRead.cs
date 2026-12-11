using System.Text;

namespace Kodemancer.Presentation;

/// <summary>
/// M3-16 (CI review): how the app reads a project's files. The app only looks; the person's editor, Git and the AI write
/// these files at any time, so a read shares Read, Write and Delete and is over at once. <c>File.ReadAllBytes</c> shares
/// Read only, which makes an in-place save or a delete of the same file fail while the app reads it. (On Windows an open
/// handle still delays a rename over the file; writers retry that, as the delivery's own saves do.)
/// </summary>
public static class SharedRead
{
    public static byte[] Bytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>The file's text as UTF-8 (a byte-order mark is dropped).</summary>
    public static string Text(string path)
    {
        var bytes = Bytes(path);
        return Encoding.UTF8.GetString(bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(Encoding.UTF8.Preamble.Length) : bytes);
    }
}
