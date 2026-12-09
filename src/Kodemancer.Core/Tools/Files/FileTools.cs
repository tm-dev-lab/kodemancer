namespace Kodemancer.Core.Tools.Files;

/// <summary>The workspace file tool set. Read-only roles get the subset with <see cref="ITool.IsReadOnly"/> (LTP-039).</summary>
public static class FileTools
{
    public static IReadOnlyList<ITool> All() =>
    [
        new ReadFileTool(),
        new ListDirTool(),
        new SearchTool(),
        new WriteFileTool(),
        EditTool.StrReplace(),
        EditTool.ApplyPatch(),
    ];
}
