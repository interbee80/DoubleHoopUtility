using DoubleHop.App.Mvvm;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols.Providers;
using DoubleHop.Core.Security;

namespace DoubleHop.App.ViewModels;

/// <summary>
/// Туннель A ↔ B на AmneziaWG: общие параметры обфускации и две стороны.
/// Через него идут все протоколы, поэтому он отдельный элемент схемы.
/// </summary>
public sealed class TunnelViewModel : ObservableObject
{
    private readonly Action _changed;

    public TunnelViewModel(TunnelConfig model, Action changed)
    {
        Model = model;
        _changed = changed;
        Model.EnsureSecrets();
    }

    public TunnelConfig Model { get; }

    public Guid Id => Model.Id;

    public string Name
    {
        get => string.IsNullOrWhiteSpace(Model.Name) ? "Туннель" : Model.Name;
        set
        {
            if (Model.Name == value) return;
            Model.Name = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Title));
            _changed();
        }
    }

    public string Interface
    {
        get => string.IsNullOrWhiteSpace(Model.Interface) ? "dhtun" : Model.Interface;
        set
        {
            if (Model.Interface == value) return;
            Model.Interface = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
            _changed();
        }
    }

    public string Title => Name;
    public string RoleLabel => "AmneziaWG · транспорт для протоколов";

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled == value) return;
            Model.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(StateText));
            _changed();
        }
    }

    // ---------- общие параметры ----------

    public int ListenPort
    {
        get => Model.ListenPort;
        set => SetInt(() => Model.ListenPort, v => Model.ListenPort = v, value, nameof(ListenPort));
    }

    public int Mtu
    {
        get => Model.Mtu;
        set => SetInt(() => Model.Mtu, v => Model.Mtu = v, value, nameof(Mtu));
    }

    public int Jc
    {
        get => Model.Jc;
        set => SetInt(() => Model.Jc, v => Model.Jc = v, value, nameof(Jc));
    }

    public int Jmin
    {
        get => Model.Jmin;
        set => SetInt(() => Model.Jmin, v => Model.Jmin = v, value, nameof(Jmin));
    }

    public int Jmax
    {
        get => Model.Jmax;
        set => SetInt(() => Model.Jmax, v => Model.Jmax = v, value, nameof(Jmax));
    }

    public int S1 { get => Model.S1; set => SetInt(() => Model.S1, v => Model.S1 = v, value, nameof(S1)); }
    public int S2 { get => Model.S2; set => SetInt(() => Model.S2, v => Model.S2 = v, value, nameof(S2)); }
    public int S3 { get => Model.S3; set => SetInt(() => Model.S3, v => Model.S3 = v, value, nameof(S3)); }
    public int S4 { get => Model.S4; set => SetInt(() => Model.S4, v => Model.S4 = v, value, nameof(S4)); }

    public string H1 { get => Model.H1; set => SetText(() => Model.H1, v => Model.H1 = v, value, nameof(H1)); }
    public string H2 { get => Model.H2; set => SetText(() => Model.H2, v => Model.H2 = v, value, nameof(H2)); }
    public string H3 { get => Model.H3; set => SetText(() => Model.H3, v => Model.H3 = v, value, nameof(H3)); }
    public string H4 { get => Model.H4; set => SetText(() => Model.H4, v => Model.H4 = v, value, nameof(H4)); }

    // ---------- сторона A ----------

    public string AddressA
    {
        get => Model.PeerA.Address;
        set => SetText(() => Model.PeerA.Address, v => Model.PeerA.Address = v, value, nameof(AddressA));
    }

    public string PrivateKeyA
    {
        get => Model.PeerA.PrivateKey;
        set
        {
            if (Model.PeerA.PrivateKey == value) return;
            Model.PeerA.PrivateKey = value;
            Model.SyncPublicKeys();

            OnPropertyChanged();
            OnPropertyChanged(nameof(PublicKeyA));
            OnPropertyChanged(nameof(CanGenerateA));
            _changed();
        }
    }

    public string PublicKeyA => Model.PeerA.PublicKey;
    public bool CanGenerateA => string.IsNullOrWhiteSpace(Model.PeerA.PrivateKey);

    // ---------- сторона B ----------

    public string AddressB
    {
        get => Model.PeerB.Address;
        set
        {
            if (Model.PeerB.Address == value) return;
            Model.PeerB.Address = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(Subnet));
            _changed();
        }
    }

    public string PrivateKeyB
    {
        get => Model.PeerB.PrivateKey;
        set
        {
            if (Model.PeerB.PrivateKey == value) return;
            Model.PeerB.PrivateKey = value;
            Model.SyncPublicKeys();

            OnPropertyChanged();
            OnPropertyChanged(nameof(PublicKeyB));
            OnPropertyChanged(nameof(CanGenerateB));
            _changed();
        }
    }

    public string PublicKeyB => Model.PeerB.PublicKey;
    public bool CanGenerateB => string.IsNullOrWhiteSpace(Model.PeerB.PrivateKey);

    public string Subnet => Model.Subnet;
    public string PeerBHost => Model.PeerBHost;

    /// <summary>
    /// Вторая строка карточки: адрес стороны B, MTU и порт туннеля. Состояние вынесено
    /// в <see cref="StateText"/> — у протокола карточка устроена так же.
    /// </summary>
    public string Summary =>
        $"{Model.PeerB.Address} · MTU {Model.Mtu} · порт {Model.ListenPort}";

    /// <summary>Третья строка карточки: включён туннель или нет.</summary>
    public string StateText => Model.Enabled ? "активен" : "выключен";

    /// <summary>Характеристики для панели (и подсказка в списке).</summary>
    public IReadOnlyList<string> Characteristics => new[]
    {
        $"транспорт: AmneziaWG (UDP), порт {Model.ListenPort} на узле B",
        $"адрес A в туннеле: {Model.PeerA.Address}",
        $"адрес B в туннеле: {Model.PeerB.Address}",
        $"подсеть туннеля: {Subnet}",
        $"обфускация: Jc={Model.Jc} Jmin={Model.Jmin} Jmax={Model.Jmax}",
        $"padding: S1={Model.S1} S2={Model.S2}" +
        (Model.S3 > 0 ? $" S3={Model.S3}" : "") +
        (Model.S4 > 0 ? $" S4={Model.S4}" : ""),
        $"MTU: {Model.Mtu}",
        $"через туннель идут: {string.Join(", ", "клиентский AmneziaWG", "MTProto")}"
    };

    /// <summary>Новые ключи обеих сторон (кнопка «Перегенерировать»).</summary>
    public void RegenerateKeys()
    {
        Model.PeerA.PrivateKey = WireGuardKeyPair.Generate().PrivateKey;
        Model.PeerB.PrivateKey = WireGuardKeyPair.Generate().PrivateKey;
        Model.SyncPublicKeys();

        OnPropertyChanged(nameof(PrivateKeyA));
        OnPropertyChanged(nameof(PublicKeyA));
        OnPropertyChanged(nameof(CanGenerateA));
        OnPropertyChanged(nameof(PrivateKeyB));
        OnPropertyChanged(nameof(PublicKeyB));
        OnPropertyChanged(nameof(CanGenerateB));

        _changed();
    }

    /// <summary>Пересчитать параметры после правки полей вручную.</summary>
    public void Normalize()
    {
        Model.Normalize();
        Model.SyncPublicKeys();

        OnPropertyChanged(nameof(ListenPort));
        OnPropertyChanged(nameof(Mtu));
        OnPropertyChanged(nameof(Jc));
        OnPropertyChanged(nameof(Jmin));
        OnPropertyChanged(nameof(Jmax));
        OnPropertyChanged(nameof(S1));
        OnPropertyChanged(nameof(S2));
        OnPropertyChanged(nameof(S3));
        OnPropertyChanged(nameof(S4));
        OnPropertyChanged(nameof(PublicKeyA));
        OnPropertyChanged(nameof(PublicKeyB));
        OnPropertyChanged(nameof(Characteristics));
        OnPropertyChanged(nameof(Summary));

        _changed();
    }

    private void SetInt(Func<int> read, Action<int> write, int value, string property)
    {
        if (read() == value) return;
        write(value);
        OnPropertyChanged(property);
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Characteristics));
        _changed();
    }

    private void SetText(Func<string> read, Action<string> write, string value, string property)
    {
        value ??= "";
        if (read() == value) return;
        write(value);
        OnPropertyChanged(property);
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Characteristics));
        _changed();
    }
}
