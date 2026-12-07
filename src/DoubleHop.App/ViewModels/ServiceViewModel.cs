using System.Collections.ObjectModel;
using System.Windows.Media;
using DoubleHop.App.Mvvm;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;

namespace DoubleHop.App.ViewModels;

/// <summary>Обёртка опубликованного сервиса (протокол на B, проброшенный через A).</summary>
public sealed class ServiceViewModel : ObservableObject
{
    private readonly Func<VpnProject> _projectAccessor;

    public ServiceViewModel(PublishedService model, Func<VpnProject> projectAccessor)
    {
        Model = model;
        _projectAccessor = projectAccessor;
        Provider = ProtocolRegistry.Get(model.ProtocolKey);

        ProtocolRegistry.ApplyDefaults(model);

        foreach (var field in Provider.Definition.Fields)
        {
            var value = model.Setting(field.Key);
            if (string.IsNullOrEmpty(value) && !string.IsNullOrEmpty(field.DefaultValue))
                value = field.DefaultValue;

            Fields.Add(new SettingFieldViewModel(field, value, OnFieldChanged));
        }

        _accent = ParseColor(Provider.Definition.Accent);
    }

    public PublishedService Model { get; }

    public IProtocolProvider Provider { get; }

    public ProtocolDefinition Definition => Provider.Definition;

    public Guid Id => Model.Id;

    public ObservableCollection<SettingFieldViewModel> Fields { get; } = new();

    private readonly Color _accent;
    public Color Accent => _accent;

    private SolidColorBrush? _accentBrush;
    public SolidColorBrush AccentBrush
    {
        get
        {
            if (_accentBrush is null)
            {
                _accentBrush = new SolidColorBrush(_accent);
                _accentBrush.Freeze();
            }

            return _accentBrush;
        }
    }

    public string DisplayName => string.IsNullOrWhiteSpace(Model.Label)
        ? Definition.DisplayName
        : $"{Definition.DisplayName} · {Model.Label}";

    public string Label
    {
        get => Model.Label;
        set
        {
            if (Model.Label == value) return;
            Model.Label = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(DisplayName));
        }
    }

    public int PublicPort
    {
        get => Model.PublicPort;
        set
        {
            if (Model.PublicPort == value) return;
            Model.PublicPort = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PortLine));
            RaiseChanged();
        }
    }

    public int TargetPort
    {
        get => Model.TargetPort;
        set
        {
            if (Model.TargetPort == value) return;
            Model.TargetPort = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PortLine));
            RaiseChanged();
        }
    }

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled == value) return;
            Model.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
            RaiseChanged();
        }
    }

    public string PortLine => $"{Definition.Transport.ToString().ToUpperInvariant()} · A:{PublicPort} → B:{TargetPort}";

    public string HopLine => Definition.HopKind;

    private HealthState _health = HealthState.Unknown;
    public HealthState Health
    {
        get => _health;
        set
        {
            if (SetProperty(ref _health, value)) OnPropertyChanged(nameof(StateText));
        }
    }

    private string _healthDetail = "нет данных";
    public string HealthDetail
    {
        get => _healthDetail;
        set => SetProperty(ref _healthDetail, value);
    }

    public string StateText => !Enabled ? "выключен" : Health switch
    {
        HealthState.Online => "доступен",
        HealthState.Degraded => "частично",
        HealthState.Offline => "недоступен",
        _ => "ожидание"
    };

    public IReadOnlyList<string> Characteristics
    {
        get
        {
            try
            {
                return Provider.Characteristics(ProtocolRegistry.CreateContext(_projectAccessor(), Model));
            }
            catch
            {
                return Array.Empty<string>();
            }
        }
    }

    public string ClientProfile
    {
        get
        {
            try
            {
                return Provider.BuildClientProfile(ProtocolRegistry.CreateContext(_projectAccessor(), Model));
            }
            catch (Exception ex)
            {
                return "Профиль недоступен: " + ex.Message;
            }
        }
    }

    public string VerificationCommand
    {
        get
        {
            try
            {
                return Provider.BuildVerificationCommand(ProtocolRegistry.CreateContext(_projectAccessor(), Model));
            }
            catch
            {
                return "echo n/a";
            }
        }
    }

    /// <summary>Перегенерировать секреты протокола (новые ключи/пароли/secret).</summary>
    public void RegenerateSecrets()
    {
        Provider.EnsureSecrets(Model);
        SyncFieldsFromModel();
        RaiseChanged();
    }

    private void OnFieldChanged()
    {
        foreach (var field in Fields)
            Model.Settings[field.Key] = field.Value;

        RaiseChanged();
    }

    public void SyncFieldsFromModel()
    {
        foreach (var field in Fields)
        {
            var value = Model.Setting(field.Key);
            if (value != field.Value)
            {
                field.Value = value;
            }
        }

        RaiseAll();
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Characteristics));
        OnPropertyChanged(nameof(ClientProfile));
        OnPropertyChanged(nameof(PortLine));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(StateText));
        RaiseChanged();
    }

    public event Action? Changed;

    private void RaiseChanged() => Changed?.Invoke();

    private static Color ParseColor(string hex)
    {
        try
        {
            return (Color)ColorConverter.ConvertFromString(hex)!;
        }
        catch
        {
            return Colors.SlateGray;
        }
    }
}
