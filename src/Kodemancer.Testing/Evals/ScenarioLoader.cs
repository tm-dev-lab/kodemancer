using System.Text.Json;
using System.Text.RegularExpressions;
using Kodemancer.Core.Models;
using Kodemancer.Testing.Fakes;

namespace Kodemancer.Testing.Evals;

/// <summary>Why a scenario file (or set) could not be loaded.</summary>
public sealed record ScenarioLoadError(string Source, EquatableList<string> Problems);

/// <summary>
/// Loads eval scenarios from JSON files (see evals/scenarios/). Validation collects every problem
/// instead of stopping at the first. Seed <c>dir</c> paths are relative to the scenario file.
/// </summary>
public static class ScenarioLoader
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Result<IReadOnlyList<EvalScenario>, ScenarioLoadError> LoadDirectory(string directory)
    {
        var scenarios = new List<EvalScenario>();
        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            var result = LoadFile(file);
            if (result.IsSuccess)
            {
                scenarios.Add(result.Value);
            }
            else
            {
                problems.AddRange(result.Error.Problems.Select(p => $"{Path.GetFileName(file)}: {p}"));
            }
        }
        problems.AddRange(scenarios.GroupBy(s => s.Id).Where(g => g.Count() > 1).Select(g => $"duplicate id: {g.Key}"));
        return problems.Count == 0
            ? Result.Ok<IReadOnlyList<EvalScenario>, ScenarioLoadError>(scenarios)
            : new ScenarioLoadError(directory, problems);
    }

    public static Result<EvalScenario, ScenarioLoadError> LoadFile(string path)
    {
        ScenarioDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ScenarioDto>(File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException e)
        {
            return new ScenarioLoadError(path, [$"invalid json: {e.Message}"]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new ScenarioLoadError(path, [$"cannot read: {e.Message}"]);
        }
        if (dto is null)
        {
            return new ScenarioLoadError(path, ["invalid json: empty document"]);
        }
        var problems = new List<string>();
        var seed = LoadSeed(dto.Seed, Path.GetDirectoryName(Path.GetFullPath(path))!, problems);
        var script = BuildScript(dto.Turns ?? [], problems);
        var checks = (dto.Checks ?? []).Select(c => ToCheck(c, problems)).OfType<EvalCheck>().ToArray();
        if (string.IsNullOrWhiteSpace(dto.Id))
        {
            problems.Add("id is required");
        }
        if (string.IsNullOrWhiteSpace(dto.Prompt))
        {
            problems.Add("prompt is required");
        }
        if ((dto.Turns ?? []).Count == 0)
        {
            problems.Add("turns must not be empty");
        }
        if ((dto.Checks ?? []).Count == 0)
        {
            problems.Add("checks must not be empty");
        }
        if (problems.Count > 0)
        {
            return new ScenarioLoadError(path, problems);
        }
        return new EvalScenario
        {
            Id = dto.Id!,
            Description = dto.Description ?? "",
            Requires = dto.Requires ?? [],
            SeedFiles = seed,
            Prompt = dto.Prompt!,
            Script = script,
            Checks = checks,
        };
    }

    private static Dictionary<string, string> LoadSeed(SeedDto? seed, string baseDir, List<string> problems)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (seed?.Dir is { } dir)
        {
            var root = Path.GetFullPath(Path.Combine(baseDir, dir));
            if (!Directory.Exists(root))
            {
                problems.Add($"seed dir not found: {dir}");
            }
            else
            {
                try
                {
                    foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                    {
                        files[Path.GetRelativePath(root, file).Replace('\\', '/')] = File.ReadAllText(file);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    problems.Add($"seed dir unreadable: {dir}: {e.Message}");
                }
            }
        }
        foreach (var (path, content) in seed?.Files ?? [])
        {
            if (!IsSafeRelative(path))
            {
                problems.Add($"seed path must be relative and inside the workspace: {path}");
            }
            files[path] = content;
        }
        return files;
    }

    private static FakeScript BuildScript(List<TurnDto> turns, List<string> problems)
    {
        var script = FakeScript.Create();
        foreach (var turn in turns)
        {
            var usage = turn.Usage is { } u ? new Usage(u.Prompt, u.Completion, 0, 0, null) : null;
            if (turn.Error is { } error)
            {
                if (ToError(error) is { } providerError)
                {
                    script.Error(providerError);
                }
                else
                {
                    problems.Add($"unknown error kind: {error.Kind}");
                }
            }
            else if (turn.Stream is { Count: > 0 } chunks)
            {
                script.Add(ScriptedTurn.FromTextChunks(chunks, usage));
            }
            else if (turn.ToolCalls is { Count: > 0 } calls)
            {
                var fakeCalls = calls.Select(c => new FakeToolCall(c.Id, c.Name ?? "", c.Arguments.ValueKind == JsonValueKind.Undefined ? "{}" : c.Arguments.GetRawText())).ToArray();
                if (fakeCalls.Any(c => c.Name.Length == 0))
                {
                    problems.Add("tool call name is required");
                }
                script.TextAndToolCalls(turn.Text, usage, fakeCalls);
            }
            else if (turn.Text is { } text)
            {
                script.Text(text, usage);
            }
            else
            {
                problems.Add("turn needs text, toolCalls, stream or error");
            }
        }
        return script;
    }

    private static ProviderError? ToError(ErrorDto error) => error.Kind switch
    {
        "timeout" => new ProviderError.Timeout(),
        "connect_failed" => new ProviderError.ConnectFailed(),
        "http_status" => new ProviderError.HttpStatus(error.Status ?? 500),
        _ => null,
    };

    private static EvalCheck? ToCheck(CheckDto c, List<string> problems)
    {
        EvalCheck? check = c.Kind switch
        {
            "file_exists" when c.Path is not null => new EvalCheck.FileExists(c.Path),
            "file_contains" when c.Path is not null && c.Text is not null => new EvalCheck.FileContains(c.Path, c.Text),
            "file_not_contains" when c.Path is not null && c.Text is not null => new EvalCheck.FileNotContains(c.Path, c.Text),
            "command_exits_zero" when c.Command is not null => new EvalCheck.CommandExitsZero(c.Command, c.Args ?? []),
            "test_count" when c.Files is not null && c.Pattern is not null && c.Min is > 0 && (c.Max is null || c.Max >= c.Min) =>
                new EvalCheck.TestCount(c.Files, c.Pattern, c.Min.Value, c.Max),
            _ => null,
        };
        if (check is null)
        {
            problems.Add($"unknown or incomplete check: {c.Kind}");
        }
        else if (c.Path is not null && !IsSafeRelative(c.Path))
        {
            problems.Add($"check path must be relative: {c.Path}");
        }
        else if (check is EvalCheck.TestCount count)
        {
            ValidateTestCount(count, problems);
        }
        return check;
    }

    /// <summary>Rejects at load time what would otherwise throw during evaluation.</summary>
    private static void ValidateTestCount(EvalCheck.TestCount check, List<string> problems)
    {
        try
        {
            _ = new Regex(check.Pattern, RegexOptions.Multiline);
        }
        catch (ArgumentException e)
        {
            problems.Add($"invalid test_count pattern: {check.Pattern}: {e.Message}");
        }
        if (check.Files.Length == 0 || check.Files.IndexOfAny(['/', '\\']) >= 0 || check.Files.Contains("..", StringComparison.Ordinal)
            || check.Files.IndexOfAny(Path.GetInvalidFileNameChars().Where(ch => ch is not '*' and not '?').ToArray()) >= 0)
        {
            problems.Add($"test_count files must be a file name pattern: {check.Files}");
        }
    }

    private static bool IsSafeRelative(string path) =>
        path.Length > 0 && !Path.IsPathRooted(path) && !path.Replace('\\', '/').Split('/').Contains("..");

    private sealed record ScenarioDto(
        string? Id, string? Description, List<string>? Requires, SeedDto? Seed, string? Prompt,
        List<TurnDto>? Turns, List<CheckDto>? Checks);

    private sealed record SeedDto(string? Dir, Dictionary<string, string>? Files);

    private sealed record TurnDto(string? Text, List<ToolCallDto>? ToolCalls, List<string>? Stream, ErrorDto? Error, UsageDto? Usage);

    private sealed record ToolCallDto(string? Id, string? Name, JsonElement Arguments);

    private sealed record ErrorDto(string? Kind, int? Status);

    private sealed record UsageDto(uint Prompt, uint Completion);

    private sealed record CheckDto(
        string? Kind, string? Path, string? Text, string? Command, List<string>? Args,
        string? Files, string? Pattern, int? Min, int? Max);
}
