namespace DoubleHop.Core.Ssh;

/// <summary>Результат выполнения команды по SSH.</summary>
public sealed record SshResult(bool Success, int ExitCode, string StdOut, string StdErr, TimeSpan Duration)
{
    public string Combined => string.Join("\n", new[] { StdOut.TrimEnd(), StdErr.TrimEnd() }
        .Where(s => s.Length > 0));

    public static SshResult Fail(string message) =>
        new(false, -1, "", message, TimeSpan.Zero);

    public static SshResult From(ProcessOutcome outcome) =>
        new(outcome.Success, outcome.ExitCode, outcome.StdOut, outcome.StdErr, outcome.Duration);
}
