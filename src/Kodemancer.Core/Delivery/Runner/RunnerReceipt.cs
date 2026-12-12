using Kodemancer.Core.Delivery.Executor;
using Kodemancer.Core.Delivery.Integration;
using Kodemancer.Core.Delivery.Proof;
using Kodemancer.Core.Delivery.Review;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Delivery.Runner;

/// <summary>
/// The receipt (BLUEPRINT §6, DLV-090) from persisted state only, so a run resumed in a new process builds the same one.
/// The integration SHA is never in it (it comes from Git).
/// </summary>
internal static class RunnerReceipt
{
    public static byte[] Build(string specId, TaskDocument doc, TaskState task, IntegrationFacts facts, DateTimeOffset now,
        FinalFixConfirmedBy? confirmedBy = null, IReadOnlyList<PriceRecord>? prices = null)
    {
        // DLV-048: the receipt is committed; executor text is redacted fail-closed (proof output already is).
        static string R(string text) => ProofRunner.RedactOrWithhold(SecretRedactor.Redact, text);
        var claims = task.LastResult?.Criteria ?? [];
        var manual = doc.Criteria.Where(c => c.StartsWith(ReviewContract.ManualPrefix, StringComparison.Ordinal)).Select(c => "manual check: " + c);
        return new Receipt
        {
            SpecId = specId,
            TaskId = doc.Id,
            Title = doc.Title,
            // Approved means every non-manual criterion met (DLV-052); the evidence cited is the executor's, as checked by the reviewer.
            Criteria = doc.Criteria.Select((c, i) => new CriterionCoverage(i + 1, c, !c.StartsWith(ReviewContract.ManualPrefix, StringComparison.Ordinal),
                claims.FirstOrDefault(k => k.Id == i + 1 && k.Status == ClaimStatus.Met)?.Evidence is { Count: > 0 } ev ? R(string.Join("; ", ev)) : null)).ToList(),
            Proof = facts.Evidence.Proof,
            ProofRuns = facts.Evidence.Runs.Select(r => r.Run).ToList(),
            TestedSha = task.TestedSha ?? facts.Evidence.TestedSha,
            EvidenceReusedAtIntegration = facts.EvidenceReused,
            Attempts = task.AttemptLog,
            Review = new ReviewRecord(task.ReviewerModel ?? "", ReviewVerdict.Approved, task.ReviewedSha ?? ""),
            FindingsResolved = task.Findings.Where(f => f.Status == FindingStatus.Resolved).Select(f => new ResolvedFinding(f.Id, f.Severity)).ToList(),
            Pending = [.. manual, .. (task.LastResult?.Warnings ?? []).Select(R)],
            StartedAt = task.AttemptLog.Count > 0 ? task.AttemptLog[0].StartedAt : now,
            CompletedAt = now,
            ConfirmedBy = confirmedBy,
            // M3-27: the price source of each model of the task, from the spec's price log (persisted, so a resume agrees).
            Prices = PriceLog.For(prices ?? [], task.AttemptLog.Select(a => a.Model ?? "").Append(task.ReviewerModel ?? ""),
                task.AttemptLog.Count > 0 ? task.AttemptLog[0].StartedAt : now, now),
            DecidedAlone = task.DecidedAlone, // M3-24: redacted when recorded (AloneDecision.Of)
            AllowedByPerson = ScopeGrants.Granted(task), // M3-34
            Setup = task.LastSetup, // M3-22d: redacted when recorded (the proof runner's evidence)
        }.ToJson();
    }
}
