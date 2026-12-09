using Kodemancer.Cli;

using var stop = new CancellationTokenSource();
// Ctrl+C is Stop (LTP-006): the loop ends Cancelled and the process exits with its code. A second Ctrl+C kills.
var pressed = 0;
Console.CancelKeyPress += (_, e) =>
{
    if (Interlocked.Increment(ref pressed) == 1)
    {
        e.Cancel = true;
        stop.Cancel();
    }
};
return await CliApp.RunAsync(args, CliHost.System(), stop.Token).ConfigureAwait(false);
