using DoubleHop.App.Mvvm;
using DoubleHop.Core.Models;

namespace DoubleHop.App.ViewModels;

/// <summary>Поле настройки протокола, редактируемое в UI.</summary>
public sealed class SettingFieldViewModel : ObservableObject
{
    private readonly Action _changed;

    public SettingFieldViewModel(SettingField field, string value, Action changed)
    {
        Field = field;
        _value = value;
        _changed = changed;
    }

    public SettingField Field { get; }

    public string Key => Field.Key;
    public string Label => Field.Label;
    public string Hint => Field.Hint;
    public SettingFieldKind Kind => Field.Kind;
    public bool IsSecret => Field.Kind == SettingFieldKind.Secret;
    public bool IsBoolean => Field.Kind == SettingFieldKind.Boolean;
    public bool IsText => !IsBoolean && !IsSecret;

    private string _value;
    public string Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value)) return;
            if (IsBoolean) OnPropertyChanged(nameof(BoolValue));
            _changed();
        }
    }

    public bool BoolValue
    {
        get => string.Equals(_value, "true", StringComparison.OrdinalIgnoreCase);
        set => Value = value ? "true" : "false";
    }

    /// <summary>Короткое отображение значения (секреты маскируются) для карты/списков.</summary>
    public string Masked => Field.Kind switch
    {
        SettingFieldKind.Secret => Mask(_value),
        SettingFieldKind.Boolean => BoolValue ? "да" : "нет",
        _ => _value
    };

    private static string Mask(string value) =>
        string.IsNullOrEmpty(value) ? "(пусто)"
        : value.Length <= 10 ? "••••"
        : value[..4] + "••••" + value[^4..];
}
