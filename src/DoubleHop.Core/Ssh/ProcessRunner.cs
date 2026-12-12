using System.Diagnostics;
using System.Text;

namespace DoubleHop.Core.Ssh;

public sealed record ProcessOutcome(int ExitCode, string StdOut, string StdErr, TimeSpan Duration)
{
    public bool Success => ExitCode == 0;

    public string Combined
    {
        get
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(StdOut)) sb.Append(StdOut.TrimEnd());
            if (!string.IsNullOrWhiteSpace(StdErr))
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(StdErr.TrimEnd());
            }
            return sb.ToString();
        }
    }
}

/// <summary>Запуск внешних CLI (ssh.exe, plink.exe) с таймаутом и сбором вывода.</summary>
public static class ProcessRunner
{
    public static async Task<ProcessOutcome> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        string? stdin = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        var effectiveTimeout = timeout ?? TimeSpan.FromSeconds(90);
        var stopwatch = Stopwatch.StartNew();

        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = stdin is not null,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (environment is not null)
        {
            foreach (var pair in environment)
                info.Environment[pair.Key] = pair.Value;
        }

        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        var directory = Path.GetDirectoryName(fileName);
        if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            info.WorkingDirectory = directory;

        using var process = new Process { StartInfo = info };

        try
        {
            if (!process.Start())
                return new ProcessOutcome(-1, "", $"Не удалось запустить {fileName}", stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            return new ProcessOutcome(-1, "", $"{fileName}: {ex.Message}", stopwatch.Elapsed);
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();

        try
        {
            if (stdin is not null)
            {
                await process.StandardInput.WriteAsync(stdin);
                await process.StandardInput.FlushAsync();
                process.StandardInput.Close();
            }
        }
        catch
        {
            // закрытый stdin — не повод падать
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(effectiveTimeout);

        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // процесс уже умер
            }

            var partialOut = await SafeRead(stdoutTask);
            var partialErr = await SafeRead(stderrTask);
            var reason = cancellationToken.IsCancellationRequested
                ? "[отменено]"
                : $"[таймаут {effectiveTimeout.TotalSeconds:0} c]";
            return new ProcessOutcome(-1, partialOut, (partialErr + "\n" + reason).Trim(), stopwatch.Elapsed);
        }

        return new ProcessOutcome(
            process.ExitCode,
            await SafeRead(stdoutTask),
            await SafeRead(stderrTask),
            stopwatch.Elapsed);
    }

    private static async Task<string> SafeRead(Task<string> task)
    {
        try
        {
            return await task;
        }
        catch
        {
            return "";
        }
    }
}
