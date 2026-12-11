using System.Text;

namespace Kodemancer.Presentation.Tests;

public sealed class SharedReadTests
{
    [Fact]
    public void Text_WhileAWriterHoldsTheFile_ReadsItAndDropsTheMark()
    {
        var path = Path.Combine(Path.GetTempPath(), "km-shared-" + Guid.NewGuid().ToString("N") + ".md");
        try
        {
            File.WriteAllBytes(path, [.. Encoding.UTF8.Preamble, .. "status: IDEA\n"u8.ToArray()]);
            // An editor keeping the file open for writing, sharing reads and deletes.
            using var editor = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);

            Assert.Equal("status: IDEA\n", SharedRead.Text(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
