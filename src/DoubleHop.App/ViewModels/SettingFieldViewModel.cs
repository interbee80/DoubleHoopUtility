using DoubleHop.App.Mvvm;
using DoubleHop.Core.Models;

namespace DoubleHop.App.ViewModels;

/// <summary>Поле настройки протокола, редактируемое в UI.</summary>
public sealed class SettingFieldViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly Func<string>? _generate;

    public SettingFieldViewModel(SettingField field, string value, Action changed, Func<string>? generate = null)
    {
        Field = field;
        _value = value;
        _changed = changed;
        _generate = generate;

        GenerateCommand = new RelayCommand(_ => Generate(), _ => CanGenerate);
    }

    public SettingField Field { get; }

    public string Key => Field.Key;
    public string Label => Field.Label;
    public string Hint => Field.Hint;
    public SettingFieldKind Kind => Field.Kind;

    public bool IsSecret => Field.Kind is SettingFieldKind.Secret or SettingFieldKind.PrivateKey;
    public bool IsBoolean => Field.Kind == SettingFieldKind.Boolean;

    /// <summary>Публичный ключ: только чтение, вычисляется из приватного.</summary>
    public bool IsReadOnly => Field.IsReadOnly;

    /// <summary>Приватный ключ: можно сгенерировать новый.</summary>
    public bool IsPrivateKey => Field.Kind == SettingFieldKind.PrivateKey;

    public bool IsText => !IsBoolean && !IsSecret && !IsReadOnly;

    /// <summary>Генерация доступна только при пустом значении (и только для приватных ключей).</summary>
    public bool CanGenerate => IsPrivateKey && string.IsNullOrWhiteSpace(_value);

    public RelayCommand GenerateCommand { get; }

    private string _value;
    public string Value
    {
        get => _value;
        set
        {
            if (!SetProperty(ref _value, value)) return;

            if (IsBoolean) OnPropertyChanged(nameof(BoolValue));
            if (IsPrivateKey) OnPropertyChanged(nameof(CanGenerate));

            _changed();
        }
    }

    /// <summary>Обновляет значение из модели без обратного вызова (иначе получаем цикл).</summary>
    public void SetValueFromModel(string value)
    {
        if (_value == value) return;

        _value = value;
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(Masked));
        if (IsBoolean) OnPropertyChanged(nameof(BoolValue));
        if (IsPrivateKey) OnPropertyChanged(nameof(CanGenerate));
    }

    private void Generate()
    {
        if (!CanGenerate || _generate is null) return;
        Value = _generate();
    }

    public bool BoolValue
    {
        get => string.Equals(_value, "true", StringComparison.OrdinalIgnoreCase);
        set => Value = value ? "true" : "false";
    }

    /// <summary>Короткое отображение значения (секреты маскируются) для карты/списков.</summary>
    public string Masked => Field.Kind switch
    {
        SettingFieldKind.Secret or SettingFieldKind.PrivateKey => Mask(_value),
        SettingFieldKind.Boolean => BoolValue ? "да" : "нет",
        _ => _value
    };

    private static string Mask(string value) =>
        string.IsNullOrEmpty(value) ? "(пусто)"
        : value.Length <= 10 ? "••••"
        : value[..4] + "••••" + value[^4..];
}
