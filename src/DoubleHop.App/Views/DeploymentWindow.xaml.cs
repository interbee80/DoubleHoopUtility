using System.Collections.Specialized;
using System.Windows;
using DoubleHop.App.ViewModels;
using DoubleHop.Core.Orchestration;

namespace DoubleHop.App.Views;

public partial class DeploymentWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly DeploymentPlan _plan;
    private readonly List<StepRowViewModel> _rows;
    private CancellationTokenSource? _cts;
    private bool _running;
    private readonly bool _autoStart;

    public DeploymentWindow(MainViewModel viewModel, bool autoStart = false)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _autoStart = autoStart;
        _plan = viewModel.BuildPlan();

        PlanTitle.Text = _plan.Title;
        PlanSummary.Text = $"шагов: {_plan.Steps.Count}" +
                           (_plan.Warnings.Count > 0 ? $" · предупреждений: {_plan.Warnings.Count}" : "");

        _rows = _plan.Steps.Select((step, i) => new StepRowViewModel(step, i + 1)).ToList();
        StepList.ItemsSource = _rows;

        // Замечания к схеме — на виду до запуска: конфликт портов ломает развёртывание
        if (_plan.Warnings.Count > 0)
        {
            WarningsList.ItemsSource = _plan.Warnings;
            WarningsPanel.Visibility = Visibility.Visible;
        }

        foreach (var warning in _plan.Warnings)
            Append($"[!] {warning}");

        Append("Готово к запуску. Проверьте шаги и нажмите «Начать».");
        _viewModel.Log.CollectionChanged += OnLogChanged;
        _viewModel.DeploymentStepStarted += OnStepStarted;
        _viewModel.DeploymentStepFinished += OnStepFinished;

        Closed += (_, _) =>
        {
            _viewModel.Log.CollectionChanged -= OnLogChanged;
            _viewModel.DeploymentStepStarted -= OnStepStarted;
            _viewModel.DeploymentStepFinished -= OnStepFinished;
        };

        if (_autoStart)
            Loaded += async (_, _) => await StartDeploymentAsync(skipConfirmation: true);
    }

    private StepRowViewModel? RowOf(DeploymentStep step) =>
        _rows.FirstOrDefault(r => ReferenceEquals(r.Step, step));

    private void OnStepStarted(DeploymentStep step)
    {
        var row = RowOf(step);
        if (row is null) return;

        row.Status = StepStatus.Running;
        StepList.ScrollIntoView(row);
    }

    private void OnStepFinished(DeploymentStep step, bool success)
    {
        var row = RowOf(step);
        if (row is not null)
            row.Status = success ? StepStatus.Done : StepStatus.Failed;
    }

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_running || e.NewItems is null) return;

        foreach (var item in e.NewItems.OfType<LogLine>())
            Append(FormatEntry(item));
    }

    /// <summary>Строка консоли: время, уровень фиксированной ширины, заголовок и тело с отступом.</summary>
    private static string FormatEntry(LogLine line)
    {
        var builder = new System.Text.StringBuilder();

        builder.Append(line.At.ToString("HH:mm:ss"))
               .Append("  ")
               .Append(line.Level.ToString().ToUpperInvariant().PadRight(7))
               .Append(' ')
               .Append(line.Title.Replace("\r\n", " "))
               .Append('\n');

        if (!string.IsNullOrWhiteSpace(line.Text))
        {
            foreach (var raw in line.Text.Replace("\r\n", "\n").Split('\n'))
                builder.Append("    ").Append(raw.TrimEnd()).Append('\n');
        }

        return builder.ToString().TrimEnd('\n');
    }

    private void Append(string text)
    {
        OutputBox.AppendText(text + Environment.NewLine);
        OutputBox.ScrollToEnd();
    }

    private async void OnStartClick(object sender, RoutedEventArgs e) => await StartDeploymentAsync(skipConfirmation: false);

    private async Task StartDeploymentAsync(bool skipConfirmation)
    {
        if (_running) return;

        if (!skipConfirmation)
        {
            var confirm = MessageBox.Show(this,
                $"Выполнить {_plan.Steps.Count} шаг(ов) на узлах схемы через SSH?",
                "Развёртывание", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;
        }

        _running = true;
        StartButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        _cts = new CancellationTokenSource();

        try
        {
            var report = await _viewModel.RunDeploymentAsync(_plan, StopOnErrorBox.IsChecked == true, _cts.Token);
            Append(report.Success ? "\n=== УСПЕХ ===" : "\n=== ЕСТЬ ОШИБКИ ===");
        }
        catch (OperationCanceledException)
        {
            Append("\n=== ПРЕРВАНО ===");
        }
        catch (Exception ex)
        {
            Append("\n=== ИСКЛЮЧЕНИЕ: " + ex.Message + " ===");
        }
        finally
        {
            _running = false;
            StartButton.IsEnabled = true;
            CancelButton.IsEnabled = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Append("[отмена запрошена]");
    }
}
