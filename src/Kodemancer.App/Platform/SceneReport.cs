using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kodemancer.App.Platform;

/// <summary>
/// What the UI-test harness reads next to each capture: the scene on screen, the theme asked for and the one applied, the
/// backdrop in use, the motion settings and the window's sizes, and (M3-06) the lane's digest, which changes on every move
/// a reload brings (<c>T03:Testing,...</c>), and (M3-24) the lane switch's mode (<c>guided</c>, <c>autonomous</c>, or empty
/// without a lane), and (M3-24 UI part B) the title bar Pause (<c>pause</c>, <c>pausing</c>, <c>paused</c> or empty), the 80%
/// notice (<c>spend-80</c> or empty) and the stopped features' keys, and (M3-28) the hosted run (<c>starting</c>, <c>building</c>,
/// <c>waiting</c>, <c>stopping</c>, <c>elsewhere</c>, <c>failed</c> or empty), and (M3-16) Windows' text size, whether a
/// high-contrast theme is on and whether screenshot mode kept its motion (<c>--live-motion</c>), and (M3-22h) the ending banner
/// (<c>ending:none</c>, <c>ending:delivered</c>, <c>:gap</c>, <c>:held</c>, <c>:waits</c>) and how many Windows notifications were sent. Written only when the harness passes <c>--report</c>.
/// </summary>
internal sealed record SceneReport(
    string Scene,
    string RequestedTheme,
    string ActualTheme,
    string SystemTheme,
    string Backdrop,
    bool SystemAnimations,
    bool ReducedMotion,
    int ClientWidth,
    int ClientHeight,
    int WindowWidth,
    int WindowHeight,
    uint Dpi,
    string Pane,
    string Activation,
    string Board,
    string Mode,
    string Pause,
    string Notice,
    string Parked,
    string Run,
    double TextScale,
    bool HighContrast,
    bool LiveMotion,
    string Ending,
    int Notices)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public void Write(string path)
    {
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (dir is not null)
                Directory.CreateDirectory(dir);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CrashLog.Write("report", ex); // the harness then fails on the missing report, with this in the log
        }
    }
}
