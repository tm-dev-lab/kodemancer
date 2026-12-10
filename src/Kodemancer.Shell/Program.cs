using System.Text;
using Kodemancer.Core.Tools.Commands.Helper;
using Kodemancer.PowerShell;
using Kodemancer.Shell;

// M1-18c: Kodemancer.Shell --command-file <file> --plan-hash <hex> --nonce <hex>
// The contract (argv, reserved exit codes, the stderr marker) is ShellHelperProtocol in Kodemancer.Core.
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
// Our own output is UTF-8 whatever the console says (LTP-061): explicit writers over the raw handles.
Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
try
{
    // The console code page: native children inherit it, and PowerShell decodes their output with it.
    Console.OutputEncoding = utf8;
    Console.InputEncoding = utf8;
}
catch (IOException ex)
{
    Console.Error.WriteLine($"WARNING: kodemancer-shell could not switch the console to UTF-8 ({ex.Message}); native output may be garbled");
}

// The run's nonce marks a refusal line as ours; found even in a malformed argv so a bad request is still reported.
var nonce = ShellHelperProtocol.NonceOf(args);
var parsedArgs = ShellHelperProtocol.ParseArguments(args);
if (!parsedArgs.TryGetValue(out var request))
{
    return Refuse(nonce, ShellHelperRefusal.BadRequest, parsedArgs.Error);
}
string text;
try
{
    text = File.ReadAllText(request.CommandFile, utf8);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
{
    return Refuse(nonce, ShellHelperRefusal.BadRequest, $"cannot read the command file: {ex.Message}");
}
// The same parser and hash as the gate (Kodemancer.PowerShell, Kodemancer.Core): any difference refuses.
var verified = ShellHelperProtocol.Verify(text, request.PlanHash, ShellParser.Instance);
if (!verified.IsSuccess)
{
    return Refuse(nonce, ShellHelperRefusal.PlanMismatch, verified.Error);
}
var script = ScriptWrapper.Wrap(text);
if (!script.TryGetValue(out var wrapped))
{
    return Refuse(nonce, ShellHelperRefusal.BadRequest, script.Error);
}
Kodemancer.Core.Models.Result<int, string> session;
try
{
    session = ShellSession.Run(wrapped, Console.Out, Console.Error);
}
catch (Exception ex) when (ex is not OutOfMemoryException)
{
    // The engine failed mid-run (not a PowerShell terminating error): part of the line may have run, so its output
    // stays and the code is a plain failure, never a refusal code (those mean nothing ran).
    Console.Error.WriteLine($"kodemancer-shell: the PowerShell session failed: {ex.GetType().Name}: {ex.Message}");
    return 1;
}
if (!session.TryGetValue(out var exitCode))
{
    return Refuse(nonce, ShellHelperRefusal.HelperFailure, session.Error);
}
return exitCode;

static int Refuse(string nonce, ShellHelperRefusal refusal, string message)
{
    Console.Error.WriteLine(ShellHelperProtocol.StderrLine(refusal, nonce, message));
    return ShellHelperProtocol.ExitCode(refusal);
}
