using Kodemancer.Core.Delivery;
using Kodemancer.Core.Delivery.Runner;
using Kodemancer.Core.Models;

namespace Kodemancer.Core.Tests.Delivery.Runner;

/// <summary>M3-22d: each try records the model's display name and effort the executor ran with, for "Try 2 · Deep · Haiku 5.5 · high effort".</summary>
public sealed class AttemptNameTests : IDisposable
{
    private readonly RunnerFixture _fx = new();

    public AttemptNameTests() => _fx.Approve("T1");

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Run_ExecutorKnowsNameAndEffort_TheAttemptRecordsBoth_M3_22d()
    {
        _fx.Executor.Efforts = _ => Effort.High;
        _fx.Executor.Names = tier => "Haiku 5.5 " + tier;

        var report = await _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T1"))], CancellationToken.None);

        Assert.Equal(RunEnd.Completed, report.End);
        var attempt = Assert.Single(_fx.TaskState("T1").AttemptLog);
        Assert.Equal(("model-normal", "Haiku 5.5 Normal", Effort.High), (attempt.Model, attempt.ModelName, attempt.Effort));
    }

    [Fact]
    public async Task Run_ExecutorWithoutThem_TheAttemptKeepsOnlyTheId_M3_22d()
    {
        await _fx.Runner().RunAsync(RunnerFixture.Spec, [RunnerFixture.Task(RunnerFixture.Doc("T1"))], CancellationToken.None);

        var attempt = Assert.Single(_fx.TaskState("T1").AttemptLog);
        Assert.Equal(("model-normal", (string?)null, (Effort?)null), (attempt.Model, attempt.ModelName, attempt.Effort));
    }
}
