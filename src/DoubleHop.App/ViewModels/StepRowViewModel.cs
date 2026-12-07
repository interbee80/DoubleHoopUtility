using DoubleHop.App.Mvvm;
using DoubleHop.Core.Orchestration;

namespace DoubleHop.App.ViewModels;

/// <summary>Визуальный статус шага развёртывания.</summary>
public enum StepStatus
{
    Pending = 0,
    Running = 1,
    Done = 2,
    Failed = 3
}

/// <summary>Строка списка шагов в окне развёртывания (с подсветкой рамки).</summary>
public sealed class StepRowViewModel : ObservableObject
{
    public StepRowViewModel(DeploymentStep step, int index)
    {
        Step = step;
        Index = index;
    }

    public DeploymentStep Step { get; }
    public int Index { get; }

    public string Title => Step.Title;
    public string Notes => Step.Notes ?? "";
    public string Number => $"{Index}.";

    private StepStatus _status = StepStatus.Pending;
    public StepStatus Status
    {
        get => _status;
        set
        {
            if (!SetProperty(ref _status, value)) return;
            OnPropertyChanged(nameof(StatusGlyph));
            OnPropertyChanged(nameof(StatusText));
        }
    }

    public string StatusGlyph => Status switch
    {
        StepStatus.Running => "▶",
        StepStatus.Done => "✓",
        StepStatus.Failed => "✕",
        _ => "•"
    };

    public string StatusText => Status switch
    {
        StepStatus.Running => "выполняется",
        StepStatus.Done => "готово",
        StepStatus.Failed => "ошибка",
        _ => "ожидает"
    };
}
