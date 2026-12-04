using Engine.LoadTests.Commands;

namespace Engine.LoadTests;

/// <summary>
/// The verbs of the load tool: <c>host</c>, <c>seed</c>, <c>run</c>, <c>check</c>, <c>token</c>, <c>budget</c> and <c>dataset</c>. Settings are
/// <c>--Section:Key=Value</c> arguments or environment variables (<c>Section__Key</c>); the first argument is the verb, and a verb
/// that has sub-verbs takes the next one. Exit codes: 0 done, 1 failed, 2 refused (a rule of the tool, or a bad argument).
/// </summary>
internal static class LoadProgram
{
    public const int Done = 0;
    public const int Failed = 1;
    public const int Refused = 2;

    private const string HostVerb = "host";
    private const string SeedVerb = "seed";
    private const string TokenVerb = "token";
    private const string BudgetVerb = "budget";
    private const string DatasetVerb = "dataset";
    private const string RunVerb = "run";
    private const string CheckVerb = "check";

    private const string Usage =
        $"Usage: Engine.LoadTests <{HostVerb}|{SeedVerb}|{RunVerb} <scenario>|{CheckVerb}|{TokenVerb}|{BudgetVerb} check|{BudgetVerb} seed|{BudgetVerb} project|{DatasetVerb} clone> [--Section:Key=Value ...]";

    // Not the name Program: the integration tests see the host's public Program type as well.
    internal static async Task<int> Main(string[] args)
    {
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // Ctrl+C asks the verb to stop; it still cleans up and writes what it has.
            e.Cancel = true;
            cancel.Cancel();
        };

        try
        {
            return await RunAsync(args, cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            await Console.Error.WriteLineAsync("Cancelled.");
            return Failed;
        }
        catch (Exception failure) when (failure is (InvalidOperationException and not ObjectDisposedException) or ArgumentException)
        {
            // A rule of the tool or a bad argument: the message names the rule and holds no secret.
            await Console.Error.WriteLineAsync(failure.Message);
            return Refused;
        }
    }

    internal static Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(Usage);
            return Task.FromResult(Refused);
        }

        var rest = args[1..];
        return args[0] switch
        {
            HostVerb => HostCommand.RunAsync(rest, ct),
            SeedVerb => SeedCommand.RunAsync(rest, ct),
            TokenVerb => TokenCommand.RunAsync(rest),
            BudgetVerb => BudgetCommand.RunAsync(rest),
            DatasetVerb => DatasetCommand.RunAsync(rest, ct),
            RunVerb => RunCommand.RunAsync(rest, ct),
            CheckVerb => CheckCommand.RunAsync(rest, ct),
            _ => Unknown(args[0]),
        };
    }

    private static Task<int> Unknown(string verb)
    {
        Console.Error.WriteLine($"Unknown verb '{verb}'. {Usage}");
        return Task.FromResult(Refused);
    }
}
