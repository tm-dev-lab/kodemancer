using Kodemancer.Core.Permissions;
using Kodemancer.Hosting;
using Kodemancer.Presentation.Settings;

namespace Kodemancer.Presentation.Tests.Settings;

/// <summary>M3-15 (gap2/SettingsStates D): the command lists editor, written through Core's policy store, by the human only.</summary>
public sealed class CommandsViewModelTests : IDisposable
{
    private readonly SettingsHarness _h = new();

    public void Dispose() => _h.Dispose();

    private async Task<CommandsViewModel> Open()
    {
        var vm = await _h.OpenAsync();
        vm.OpenCommandsCommand.Execute(null);
        return vm.Commands;
    }

    private CommandPolicy Saved() => new FilePolicyStore(ProjectPolicy.FileFor(_h.Host, _h.Repo)!).Load().Policy;

    [Fact]
    public async Task Add_Allowed_SavedCountedAndAddedByYou()
    {
        var commands = await Open();

        commands.Entry = "npm   test *";
        commands.AddCommand.Execute(null);

        Assert.Equal(["npm test *"], Saved().Allowed);
        Assert.Equal(("Runs without asking · 1", string.Empty), (commands.AllowedTab, commands.Entry));
        Assert.Equal(CommandsText.AddedByYou, commands.Rows.Single().Source);
    }

    [Theory]
    [InlineData("node *")]
    [InlineData("bash *")]
    [InlineData("python3 *")]
    public async Task Add_AnyProgram_RefusedInline(string pattern)
    {
        var commands = await Open();

        commands.Entry = pattern;

        Assert.StartsWith("This would let the AI run any program.", commands.EntryError, StringComparison.Ordinal);
        Assert.False(commands.AddCommand.CanExecute(null));
        Assert.False(File.Exists(ProjectPolicy.FileFor(_h.Host, _h.Repo)));
    }

    /// <summary>Review note 9: a wildcard in the program's own name matches any program; refused inline, nothing saved.</summary>
    [Theory]
    [InlineData("*")]
    [InlineData("py* build.py")]
    public async Task Add_WildcardProgram_RefusedInline_M3_15(string pattern)
    {
        var commands = await Open();

        commands.Entry = pattern;

        Assert.Equal(CommandsText.AnyProgramAtAll, commands.EntryError);
        Assert.False(commands.AddCommand.CanExecute(null));
        Assert.False(File.Exists(ProjectPolicy.FileFor(_h.Host, _h.Repo)));
    }

    [Fact]
    public async Task Add_ExactInterpreterCommand_Allowed()
    {
        var commands = await Open();

        commands.Entry = "node scripts/seed.mjs";

        Assert.Null(commands.EntryError);
        Assert.True(commands.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task Empty_AddIsOff()
    {
        var commands = await Open();

        commands.Entry = "  ";

        Assert.False(commands.AddCommand.CanExecute(null));
    }

    [Fact]
    public async Task Denied_ShowsBuiltInsReadOnly_AndAddsToNeverAllowed()
    {
        var commands = await Open();
        commands.ShowDenied = true;

        commands.Entry = "git push *";
        commands.AddCommand.Execute(null);

        Assert.Equal(["git push *"], Saved().Denied);
        Assert.Contains(commands.Rows, r => r.Source == CommandsText.BuiltIn && !r.Removable);
        Assert.Equal(CommandsText.DeniedTab(1 + CommandLists.BuiltInDenied.Count), commands.DeniedTab);
    }

    [Fact]
    public async Task Remove_TakesItOffTheList()
    {
        var commands = await Open();
        commands.Entry = "npm test";
        commands.AddCommand.Execute(null);

        commands.RemoveCommand.Execute(commands.Rows.Single());

        Assert.Empty(Saved().Allowed);
        Assert.Empty(commands.Rows);
    }

    [Fact]
    public async Task DamagedFile_CopiedAsideAndStartedAgain_LineUntilAdded_M3_36()
    {
        var file = ProjectPolicy.FileFor(_h.Host, _h.Repo)!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ broken");

        var vm = await _h.OpenAsync();
        vm.OpenCommandsCommand.Execute(null);

        Assert.False(vm.Commands.IsDamaged);
        Assert.True(vm.Commands.ShowsNotice);
        Assert.Equal((CommandsText.ResetTitle, CommandsText.ResetBody), (vm.Commands.NoticeTitle, vm.Commands.NoticeBody));
        Assert.Equal("settings:commands-damaged", vm.SceneWord);
        vm.OpenCommandsFolderCommand.Execute(null);
        Assert.Equal(Path.GetDirectoryName(file), _h.Launcher.Opened.Single());
        var copy = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + SettingsRepair.CopyMarker + "*"));
        Assert.Equal("{ broken", File.ReadAllText(copy));
        File.SetLastWriteTimeUtc(copy, DateTime.UtcNow.AddMinutes(-1)); // clear of the file system's clock resolution

        vm.Commands.Entry = "npm test";
        vm.Commands.AddCommand.Execute(null);

        Assert.False(vm.Commands.ShowsNotice);
    }
}
