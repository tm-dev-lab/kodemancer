using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tools.Commands.Helper;

/// <summary>
/// M1-18c: finds the shell helper. The build places it in the <c>shell</c> folder next to the app
/// (<c>kodemancer.exe</c> → <c>shell\Kodemancer.Shell.exe</c>, with its own <c>Modules</c>), on Windows only. Tests
/// and hosts may point at another file. Elsewhere there is no helper and <c>run_command</c> reports
/// <see cref="UnavailableCode"/> (Decision Log: Linux and macOS are not product targets).
/// </summary>
public sealed class ShellHelperLocator
{
    public const string UnavailableCode = "shell_unavailable";

    public const string FolderName = "shell";

    public const string ExecutableName = "Kodemancer.Shell.exe";

    private readonly string? _path;
    private readonly bool _windows;
    private readonly Func<string, bool> _exists;

    /// <param name="path">The helper's path; null uses <c>&lt;app folder&gt;/shell/Kodemancer.Shell.exe</c>.</param>
    /// <param name="windows">Whether this OS can run the default helper.</param>
    /// <param name="exists">File test.</param>
    public ShellHelperLocator(string? path = null, bool? windows = null, Func<string, bool>? exists = null)
    {
        _path = path;
        _windows = windows ?? OperatingSystem.IsWindows();
        _exists = exists ?? File.Exists;
    }

    /// <summary>The app's own helper on this OS.</summary>
    public static ShellHelperLocator Default { get; } = new();

    /// <summary>Where the default helper lives for an app in <paramref name="appDirectory"/>.</summary>
    public static string DefaultPath(string appDirectory) => Path.Combine(appDirectory, FolderName, ExecutableName);

    /// <summary>The helper's absolute path, or a coded model-facing error.</summary>
    public Result<string, string> Locate()
    {
        if (_path is null && !_windows)
        {
            return Result.Fail<string, string>(
                $"{UnavailableCode}: run_command runs through Kodemancer's PowerShell 7 helper, which exists only on Windows; nothing ran");
        }
        var path = _path ?? DefaultPath(AppContext.BaseDirectory);
        return _exists(path)
            ? Result.Ok<string, string>(Path.GetFullPath(path))
            : Result.Fail<string, string>($"{UnavailableCode}: the PowerShell 7 helper is missing at `{path}` (the installation is incomplete); nothing ran");
    }
}
