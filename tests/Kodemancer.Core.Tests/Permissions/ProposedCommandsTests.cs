using System.Text.Json;
using Kodemancer.Core.Delivery.Intake;
using Kodemancer.Core.Permissions;

namespace Kodemancer.Core.Tests.Permissions;

/// <summary>M3-23 review F-01: the one check for commands the analysis proposes, shared by write_profile and the summary page.</summary>
public sealed class ProposedCommandsTests
{
    [Theory]
    [InlineData("npm *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("yarn *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("dotnet *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("cargo *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("git *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("npm p*", ProposedCommandCodes.AnySubcommand)]
    [InlineData("NPM.cmd *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("git -C * push", ProposedCommandCodes.Excluded)]
    [InlineData("git --no-pager * log", ProposedCommandCodes.AnySubcommand)]
    [InlineData("npm --workspace api *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("npm -w api *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("pnpm --filter x *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("yarn workspace api *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("firebase deploy *", ProposedCommandCodes.Deploys)]
    [InlineData("firebase deploy", ProposedCommandCodes.Deploys)]
    [InlineData("vercel deploy *", ProposedCommandCodes.Deploys)]
    [InlineData("vercel", ProposedCommandCodes.Deploys)]
    [InlineData("terraform apply *", ProposedCommandCodes.Deploys)]
    [InlineData("terraform apply", ProposedCommandCodes.Deploys)]
    [InlineData("terraform destroy *", ProposedCommandCodes.Deploys)]
    [InlineData("kubectl delete *", ProposedCommandCodes.Deploys)]
    [InlineData("kubectl delete pod web", ProposedCommandCodes.Deploys)]
    [InlineData("aws s3 rm s3://bucket/key", ProposedCommandCodes.Deploys)]
    [InlineData("aws ec2 terminate-instances *", ProposedCommandCodes.Deploys)]
    [InlineData("heroku apps:destroy *", ProposedCommandCodes.Deploys)]
    [InlineData("pulumi up", ProposedCommandCodes.Deploys)]
    [InlineData("terraform *", ProposedCommandCodes.AnySubcommand)]
    [InlineData("npm install *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("pip install *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("curl *", ProposedCommandCodes.Network)]
    [InlineData("/usr/bin/curl https://example.test", ProposedCommandCodes.Network)]
    [InlineData("wget *", ProposedCommandCodes.Network)]
    [InlineData("rm *", ProposedCommandCodes.Deletes)]
    [InlineData("del *", ProposedCommandCodes.Deletes)]
    [InlineData("rm -rf build", ProposedCommandCodes.Deletes)]
    [InlineData("npm publish *", ProposedCommandCodes.Excluded)]
    [InlineData("npm publish", ProposedCommandCodes.Excluded)]
    [InlineData("yarn publish*", ProposedCommandCodes.Excluded)]
    [InlineData("git push *", ProposedCommandCodes.Excluded)]
    [InlineData("npm install -g *", ProposedCommandCodes.Excluded)]
    [InlineData("npm exec *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("pnpm dlx *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("uv run *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("dotnet run *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("bash *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("python *", ProposedCommandCodes.RunsAnyCode)]
    [InlineData("*", ProposedCommandCodes.AnyProgram)]
    [InlineData("py* test", ProposedCommandCodes.AnyProgram)]
    [InlineData("sudo make install", ProposedCommandCodes.Privilege)]
    [InlineData("/usr/bin/sudo make", ProposedCommandCodes.Privilege)]
    public void Check_DangerousPattern_IsRefusedWithItsCode_M3_23(string pattern, string code) =>
        Assert.Equal(code, ProposedCommands.Check(pattern)?.Code);

    [Theory]
    [InlineData("yarn install --frozen-lockfile")]
    [InlineData("yarn test")]
    [InlineData("yarn lint")]
    [InlineData("git status")]
    [InlineData("git log *")]
    [InlineData("git  status *")]
    [InlineData("make check")]
    [InlineData("npm run *")]
    [InlineData("npm test *")]
    [InlineData("cargo test *")]
    [InlineData("dotnet test *")]
    [InlineData("yarn workspace api test:db")]
    [InlineData("terraform validate")]
    [InlineData("terraform plan *")]
    [InlineData("kubectl get pods *")]
    [InlineData("aws s3 ls s3://bucket")]
    [InlineData("docker compose up -d")]
    [InlineData("firebase emulators:start *")]
    public void Check_ProjectCommand_IsOffered_M3_23(string pattern) => Assert.Null(ProposedCommands.Check(pattern));

    [Fact]
    public void Split_KeepsOrderAndNamesEachRefusal_M3_23()
    {
        var (offered, refused) = ProposedCommands.Split(["yarn test", "npm *", "yarn  test", "curl *", "git status"]);

        Assert.Equal(["yarn test", "git status"], offered);
        Assert.Equal(["npm *", "curl *"], refused.Select(r => r.Pattern));
        Assert.Equal(["npm", "curl"], refused.Select(r => r.Program));
    }

    [Fact]
    public void WriteProfile_PackageWildcardNetworkDeleteAndPublish_AreRefusedToTheModel_M3_23()
    {
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            what_it_is = "A ledger.",
            commands = Dangerous,
        }));
        var r = WriteProfileTool.Validate(doc.RootElement, []);

        Assert.False(r.IsSuccess);
        Assert.Equal(4, r.Error.Count);
        Assert.Contains(r.Error, e => e.Contains("`npm *`", StringComparison.Ordinal) && e.Contains(ProposedCommandCodes.AnySubcommand, StringComparison.Ordinal));
        Assert.Contains(r.Error, e => e.Contains("`curl *`", StringComparison.Ordinal) && e.Contains(ProposedCommandCodes.Network, StringComparison.Ordinal));
        Assert.Contains(r.Error, e => e.Contains("`npm publish *`", StringComparison.Ordinal) && e.Contains(ProposedCommandCodes.Excluded, StringComparison.Ordinal));
        Assert.Contains(r.Error, e => e.Contains("`rm *`", StringComparison.Ordinal) && e.Contains(ProposedCommandCodes.Deletes, StringComparison.Ordinal));
    }

    private static readonly string[] Dangerous = ["npm *", "curl *", "npm publish *", "rm *", "yarn test"];
}
