using System.Globalization;
using System.Reflection;
using System.Runtime.Serialization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using DoubleHop.App.ViewModels;
using DoubleHop.Core.Health;
using DoubleHop.Core.Models;
using DoubleHop.Core.Orchestration;

namespace DoubleHop.App;

/// <summary>
/// Кисти берутся только из Themes/Theme.xaml — в коде не должно быть hex-значений.
/// </summary>
internal static class ThemeBrushes
{
    public static Brush Get(string key)
    {
        if (Application.Current?.TryFindResource(key) is Brush brush)
            return brush;

        // запасной вариант, если ресурс ещё не загружен (дизайнер, тесты)
        var fallback = new SolidColorBrush(Colors.Gray);
        fallback.Freeze();
        return fallback;
    }
}

/// <summary>Флаг включённости: зелёный при true, серый при false (кисти из темы).</summary>
public sealed class BoolToAccentBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        ThemeBrushes.Get(value is true ? "SuccessBrush" : "TextDimBrush");

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
/// <summary>Показывает элемент, только если значение не пустое (для выбранного пира).</summary>
public sealed class NullToVisCollapsedConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is null ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
public sealed class HealthToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        ThemeBrushes.Get(value switch
        {
            HealthState.Online => "HealthOnlineBrush",
            HealthState.Degraded => "HealthDegradedBrush",
            HealthState.Offline => "HealthOfflineBrush",
            _ => "HealthUnknownBrush"
        });

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class LogLevelToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        ThemeBrushes.Get(value switch
        {
            LogLevel.Success => "LogSuccessBrush",
            LogLevel.Warning => "LogWarningBrush",
            LogLevel.Error => "LogErrorBrush",
            _ => "LogInfoBrush"
        });

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class StepStatusToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        ThemeBrushes.Get(value switch
        {
            StepStatus.Running => "StepRunningBrush",
            StepStatus.Done => "StepDoneBrush",
            StepStatus.Failed => "StepFailedBrush",
            _ => "StepPendingBrush"
        });

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class StepStatusToThicknessConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is StepStatus.Running or StepStatus.Done or StepStatus.Failed
            ? new Thickness(1.4)
            : new Thickness(1);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class ChipsToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is System.Collections.IEnumerable items)
            return string.Join(Environment.NewLine, items.Cast<object>().Select(o => "• " + o));

        return value?.ToString() ?? "";
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}