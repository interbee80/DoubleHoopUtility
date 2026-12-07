using DoubleHop.Core.Models;
using DoubleHop.Core.Ssh;

namespace DoubleHop.Core.Orchestration;

public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error
}

public sealed record DeploymentLogEntry(DateTimeOffset At, LogLevel Level, string Title, string Text);

public sealed class DeploymentReport
{
    public List<DeploymentLogEntry> Entries { get; } = new();
    public bool Success { get; set; }
    public DateTimeOffset StartedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset FinishedAt { get; set; }
}

/// <summary>Последовательное исполнение плана развёртывания по SSH с журналом.</summary>
public sealed class DeploymentRunner
{
    public event Action<DeploymentLogEntry>? Log;

    /// <summary>Шаг начал выполняться (для подсветки в UI).</summary>
    public event Action<DeploymentStep>? StepStarted;

    /// <summary>Шаг завершился: успех/ошибка.</summary>
    public event Action<DeploymentStep, bool>? StepFinished;

    public async Task<DeploymentReport> RunAsync(
        VpnProject project,
        DeploymentPlan plan,
        bool stopOnError = true,
        CancellationToken ct = default)
    {
        var report = new DeploymentReport();
        var failed = false;

        void Append(LogLevel level, string title, string text)
        {
            var entry = new DeploymentLogEntry(DateTimeOffset.Now, level, title, text);
            report.Entries.Add(entry);
            Log?.Invoke(entry);
        }

        Append(LogLevel.Info, plan.Title, $"шагов: {plan.Steps.Count}");

        foreach (var warning in plan.Warnings)
            Append(LogLevel.Warning, "Проверка плана", warning);

        // Предварительная проверка SSH: без неё половина шагов может примениться,
        // а вторая упасть на аутентификации (частично развёрнутое состояние).
        var plannedNodes = project.Nodes
            .Where(n => plan.Steps.Any(s => s.NodeId == n.Id))
            .ToList();

        foreach (var node in plannedNodes)
        {
            ct.ThrowIfCancellationRequested();
            Append(LogLevel.Info, $"Проверка SSH: {node.Name}",
                $"{node.Ssh.User}@{node.SshHost}:{node.Ssh.Port}");

            SshResult probe;
            try
            {
                probe = await SshSession.TestAsync(node, ct);
            }
            catch (Exception ex)
            {
                probe = SshResult.Fail(ex.Message);
            }

            if (probe.Success)
            {
                Append(LogLevel.Success, $"Проверка SSH: {node.Name}", "связь есть");
                continue;
            }

            Append(LogLevel.Error, $"Проверка SSH: {node.Name}", probe.Combined);

            if (SshErrorHints.Explain(probe.Combined) is { } hint)
                Append(LogLevel.Warning, "Подсказка", hint);

            Append(LogLevel.Error, "Развёртывание не начато",
                "устраните проблему с доступом по SSH и запустите снова");
            report.FinishedAt = DateTimeOffset.Now;
            report.Success = false;
            return report;
        }

        foreach (var step in plan.Steps)
        {
            ct.ThrowIfCancellationRequested();

            var node = project.FindNode(step.NodeId);
            if (node is null)
            {
                Append(LogLevel.Error, step.Title, "узел не найден в проекте");
                if (stopOnError && step.Critical) { failed = true; break; }
                continue;
            }

            Append(LogLevel.Info, step.Title, $"→ {node.Name} ({node.SshHost})");
            StepStarted?.Invoke(step);

            SshResult result;
            try
            {
                result = await SshSession.RunScriptAsync(node, step.Script, ct: ct);
            }
            catch (Exception ex)
            {
                result = SshResult.Fail(ex.Message);
            }

            StepFinished?.Invoke(step, result.Success);

            Append(result.Success ? LogLevel.Success : (step.Critical ? LogLevel.Error : LogLevel.Warning),
                step.Title, result.Combined.Length > 0 ? result.Combined : $"(exit {result.ExitCode})");

            if (!result.Success)
            {
                if (SshErrorHints.Explain(result.Combined) is { } hint)
                    Append(LogLevel.Warning, "Подсказка", hint);
            }

            if (!result.Success && step.Critical)
            {
                failed = true;
                if (stopOnError) break;
            }
        }

        report.FinishedAt = DateTimeOffset.Now;
        report.Success = !failed;
        Append(failed ? LogLevel.Error : LogLevel.Success,
            failed ? "Развёртывание остановлено с ошибкой" : "Развёртывание завершено",
            $"длительность: {(report.FinishedAt - report.StartedAt).TotalSeconds:0.0} c");

        return report;
    }
}
