using System.Collections.ObjectModel;
using System.Windows.Media;
using DoubleHop.App.Mvvm;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Security;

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

            var captured = field;
            Fields.Add(new SettingFieldViewModel(field, value, OnFieldChanged,
                generate: captured.Kind == SettingFieldKind.PrivateKey
                    ? () => WireGuardKeyPair.Generate().PrivateKey
                    : null));
        }

        _accent = ParseColor(Provider.Definition.Accent);

        AddPeerCommand = new RelayCommand(_ => AddPeer());
        RemovePeerCommand = new RelayCommand(p => RemovePeer(p as AwgPeerViewModel ?? SelectedPeer),
            p => (p as AwgPeerViewModel ?? SelectedPeer) is not null);

        ReloadPeers();
    }

    /// <summary>Пересобирает список пиров из модели.</summary>
    public void ReloadPeers()
    {
        Peers.Clear();

        if (!SupportsPeers) return;

        foreach (var peer in Model.Peers)
            Peers.Add(new AwgPeerViewModel(peer, OnPeerChanged, NextPeerAddress) { Service = this });
    }

    private void OnPeerChanged()
    {
        Provider.EnsureSecrets(Model);
        SyncFieldsFromModel();
        RaiseChanged();
    }

    /// <summary>Добавляет пир с новым именем и свободным адресом.</summary>
    public AwgPeerViewModel AddPeer(string? name = null)
    {
        var peer = new AwgPeer
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"устройство {Model.Peers.Count + 1}" : name.Trim(),
            Address = NextPeerAddress(),
            PrivateKey = WireGuardKeyPair.Generate().PrivateKey
        };

        peer.SyncPublicKey();
        Model.Peers.Add(peer);

        var vm = new AwgPeerViewModel(peer, OnPeerChanged, NextPeerAddress) { Service = this };
        Peers.Add(vm);
        SelectedPeer = vm;

        Provider.EnsureSecrets(Model);
        SyncFieldsFromModel();
        RaiseChanged();
        OnPropertyChanged(nameof(Peers));

        return vm;
    }

    public void RemovePeer(AwgPeerViewModel? peer)
    {
        if (peer is null) return;

        Model.Peers.Remove(peer.Model);
        Peers.Remove(peer);

        if (ReferenceEquals(SelectedPeer, peer)) SelectedPeer = Peers.FirstOrDefault();

        Provider.EnsureSecrets(Model);
        SyncFieldsFromModel();
        RaiseChanged();
    }

    /// <summary>Первый свободный адрес в подсети интерфейса.</summary>
    public string NextPeerAddress()
    {
        var serverAddress = Model.Setting("server_address");
        var subnet = DoubleHop.Core.Protocols.Providers.TunnelMath.Subnet(serverAddress);

        var hostBase = subnet.EndsWith("/24", StringComparison.Ordinal) ? subnet[..^4] : "10.20.20.";

        var used = Model.Peers.Select(p => p.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var host = 2; host < 255; host++)
        {
            var candidate = $"{hostBase}{host}/32";
            if (!used.Contains(candidate)) return candidate;
        }

        return $"{hostBase}250/32";
    }

    public PublishedService Model { get; }

    public IProtocolProvider Provider { get; }

    public ProtocolDefinition Definition => Provider.Definition;

    public Guid Id => Model.Id;

    /// <summary>Доступные туннели A ↔ B (для выбора транспорта протокола).</summary>
    public IReadOnlyList<TunnelOption> TunnelOptions =>
        _projectAccessor().Tunnels
            .Select(t => new TunnelOption(t.Id, string.IsNullOrWhiteSpace(t.Name) ? "Туннель" : t.Name))
            .ToList();

    /// <summary>
    /// Выбор туннеля показываем всегда, когда туннель есть: протокол должен явно
    /// знать, через какой туннель A ↔ B уходит его трафик.
    /// </summary>
    public bool HasTunnelChoice => TunnelOptions.Count > 0;

    /// <summary>Туннель, через который идёт протокол (пусто — первый).</summary>
    public Guid? TunnelId
    {
        get => Model.TunnelId ?? TunnelOptions.FirstOrDefault()?.Id;
        set
        {
            if (Model.TunnelId == value) return;
            Model.TunnelId = value;
            OnPropertyChanged();
            RaiseChanged();
        }
    }

    public ObservableCollection<SettingFieldViewModel> Fields { get; } = new();

    /// <summary>Пиры интерфейса AmneziaWG: у каждого своё устройство.</summary>
    public ObservableCollection<AwgPeerViewModel> Peers { get; } = new();

    /// <summary>Секция «Пиры» показывается только у AmneziaWG.</summary>
    public bool SupportsPeers => Model.ProtocolKey.Equals("amneziawg", StringComparison.OrdinalIgnoreCase);

    public AwgPeerViewModel? SelectedPeer { get; set; }

    public RelayCommand AddPeerCommand { get; }
    public RelayCommand RemovePeerCommand { get; }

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

    private bool _syncing;

    private void OnFieldChanged()
    {
        if (_syncing) return;

        foreach (var field in Fields)
            Model.Settings[field.Key] = field.Value;

        // Публичные ключи всегда пересчитываются из приватных
        ApplyDerived();

        RaiseChanged();
    }

    /// <summary>Пересчитывает вычисляемые поля (публичные ключи) и обновляет их в UI.</summary>
    public void ApplyDerived()
    {
        DerivedSettings.Apply(Model, Definition);

        _syncing = true;
        try
        {
            foreach (var field in Fields.Where(f => f.Field.IsDerived))
                field.SetValueFromModel(Model.Setting(field.Key));
        }
        finally
        {
            _syncing = false;
        }
    }

    public void SyncFieldsFromModel()
    {
        _syncing = true;
        try
        {
            foreach (var field in Fields)
                field.SetValueFromModel(Model.Setting(field.Key));
        }
        finally
        {
            _syncing = false;
        }

        ApplyDerived();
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
/// <summary>Пункт выбора туннеля для протокола.</summary>
public sealed record TunnelOption(Guid Id, string Name)
{
    public override string ToString() => Name;
}