using DoubleHop.App.Mvvm;
using DoubleHop.Core.Models;
using DoubleHop.Core.Security;

namespace DoubleHop.App.ViewModels;

/// <summary>Пир интерфейса AmneziaWG: одно устройство со своим адресом и ключами.</summary>
public sealed class AwgPeerViewModel : ObservableObject
{
    private readonly Action _changed;

    public AwgPeerViewModel(AwgPeer model, Action changed, Func<string>? nextAddress = null)
    {
        Model = model;
        _changed = changed;
        _nextAddress = nextAddress;

        Model.SyncPublicKey();
        GenerateKeyCommand = new RelayCommand(_ => GenerateKey());
    }

    private readonly Func<string>? _nextAddress;

    public AwgPeer Model { get; }

    /// <summary>Протокол, к интерфейсу которого прикреплён пир.</summary>
    public ServiceViewModel? Service { get; set; }

    /// <summary>Заголовок и подпись для списка схемы.</summary>
    public string Title => string.IsNullOrWhiteSpace(Model.Name) ? "устройство" : Model.Name;

    public string RoleLabel => $"пир · {Service?.Definition.ShortName ?? "AmneziaWG"}";
    public Guid Id => Model.Id;

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name == value) return;
            Model.Name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Title));
            _changed();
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
            _changed();
        }
    }

    public string Address
    {
        get => Model.Address;
        set
        {
            if (Model.Address == value) return;
            Model.Address = value;
            OnPropertyChanged();
            _changed();
        }
    }

    public string PrivateKey
    {
        get => Model.PrivateKey;
        set
        {
            if (Model.PrivateKey == value) return;
            Model.PrivateKey = value;
            Model.SyncPublicKey();

            OnPropertyChanged();
            OnPropertyChanged(nameof(PublicKey));
            OnPropertyChanged(nameof(CanGenerateKey));
            _changed();
        }
    }

    public string PublicKey => Model.PublicKey;

    /// <summary>Ключ можно создать, только если он пуст.</summary>
    public bool CanGenerateKey => string.IsNullOrWhiteSpace(Model.PrivateKey);

    public RelayCommand GenerateKeyCommand { get; }

    /// <summary>Строка состояния для списка: адрес и включённость.</summary>
    public string Summary => $"{(Model.Enabled ? "" : "выключен · ")}{Model.Address}";

    private void GenerateKey()
    {
        if (!CanGenerateKey) return;

        Model.PrivateKey = WireGuardKeyPair.Generate().PrivateKey;
        Model.SyncPublicKey();

        if (string.IsNullOrWhiteSpace(Model.Address) && _nextAddress is not null)
            Model.Address = _nextAddress();

        OnPropertyChanged(nameof(PrivateKey));
        OnPropertyChanged(nameof(PublicKey));
        OnPropertyChanged(nameof(CanGenerateKey));
        OnPropertyChanged(nameof(Summary));
        _changed();
    }
}
