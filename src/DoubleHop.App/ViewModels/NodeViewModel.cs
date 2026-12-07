using System.IO;
using DoubleHop.Core.Models;
using DoubleHop.Core.Security;
using DoubleHop.Core.Ssh;
using DoubleHop.App.Mvvm;

namespace DoubleHop.App.ViewModels;

/// <summary>Обёртка узла A/B для редактора и карты.</summary>
public sealed class NodeViewModel : ObservableObject
{
    public NodeViewModel(VpsNode model)
    {
        Model = model;
        try
        {
            PasswordText = model.Ssh.Password.Reveal();
        }
        catch
        {
            PasswordText = "";
        }
    }

    public VpsNode Model { get; }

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
        }
    }

    public string RoleLabel => Model.Role == NodeRole.Entry ? "A · точка входа" : "B · выход";

    public string Title => $"{Model.Name} — {RoleLabel}";

    public string PublicAddress
    {
        get => Model.PublicAddress;
        set
        {
            if (Model.PublicAddress == value) return;
            Model.PublicAddress = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string PrivateAddress
    {
        get => Model.PrivateAddress;
        set
        {
            if (Model.PrivateAddress == value) return;
            Model.PrivateAddress = value;
            OnPropertyChanged();
        }
    }

    public string PublicInterface
    {
        get => Model.PublicInterface;
        set
        {
            if (Model.PublicInterface == value) return;
            Model.PublicInterface = value;
            OnPropertyChanged();
        }
    }

    public string Notes
    {
        get => Model.Notes;
        set
        {
            if (Model.Notes == value) return;
            Model.Notes = value;
            OnPropertyChanged();
        }
    }

    public string SshHost
    {
        get => Model.Ssh.Host;
        set
        {
            if (Model.Ssh.Host == value) return;
            Model.Ssh.Host = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public int SshPort
    {
        get => Model.Ssh.Port;
        set
        {
            if (Model.Ssh.Port == value) return;
            Model.Ssh.Port = value;
            OnPropertyChanged();
        }
    }

    public string SshUser
    {
        get => Model.Ssh.User;
        set
        {
            if (Model.Ssh.User == value) return;
            Model.Ssh.User = value;
            OnPropertyChanged();
        }
    }

    public bool AuthByPassword
    {
        get => Model.Ssh.AuthMethod == SshAuthMethod.Password;
        set
        {
            var method = value ? SshAuthMethod.Password : SshAuthMethod.PrivateKey;
            if (Model.Ssh.AuthMethod == method) return;
            Model.Ssh.AuthMethod = method;
            OnPropertyChanged();
            OnPropertyChanged(nameof(AuthByKey));
            OnPropertyChanged(nameof(TransportHint));
        }
    }

    public bool AuthByKey
    {
        get => Model.Ssh.AuthMethod == SshAuthMethod.PrivateKey;
        set => AuthByPassword = !value;
    }

    public string PrivateKeyPath
    {
        get => Model.Ssh.PrivateKeyPath;
        set
        {
            if (Model.Ssh.PrivateKeyPath == value) return;
            Model.Ssh.PrivateKeyPath = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TransportHint));
            OnPropertyChanged(nameof(SshPublicKey));
            OnPropertyChanged(nameof(CanGenerateSshKey));
            OnPropertyChanged(nameof(SshKeyState));
        }
    }

    /// <summary>
    /// Публичная часть SSH-ключа — только чтение: читается из файла приватного ключа.
    /// </summary>
    public string SshPublicKey => SshKeyInfo.PublicKeyOf(PrivateKeyPath);

    /// <summary>Генерировать можно, только если ключа ещё нет.</summary>
    public bool CanGenerateSshKey => string.IsNullOrWhiteSpace(PrivateKeyPath) || !File.Exists(PrivateKeyPath);

    public string SshKeyState =>
        string.IsNullOrWhiteSpace(PrivateKeyPath) ? "ключ не задан"
        : !File.Exists(PrivateKeyPath) ? "файл ключа не найден"
        : "ключ на месте";

    /// <summary>Обновляет все свойства из модели (после операций, менявших модель напрямую).</summary>
    public void Reload()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(RoleLabel));
        OnPropertyChanged(nameof(PublicAddress));
        OnPropertyChanged(nameof(PrivateAddress));
        OnPropertyChanged(nameof(PublicInterface));
        OnPropertyChanged(nameof(Notes));
        OnPropertyChanged(nameof(SshHost));
        OnPropertyChanged(nameof(SshPort));
        OnPropertyChanged(nameof(SshUser));
        OnPropertyChanged(nameof(AuthByPassword));
        OnPropertyChanged(nameof(AuthByKey));
        OnPropertyChanged(nameof(PrivateKeyPath));
        OnPropertyChanged(nameof(SshPublicKey));
        OnPropertyChanged(nameof(CanGenerateSshKey));
        OnPropertyChanged(nameof(SshKeyState));
        OnPropertyChanged(nameof(AllowUnknownHostKey));
        OnPropertyChanged(nameof(HostKeyFingerprint));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(TransportHint));
    }

    /// <summary>Пароль в открытом виде только в памяти; в проект пишется через DPAPI.</summary>
    public string PasswordText { get; set; } = "";

    public bool AllowUnknownHostKey
    {
        get => Model.Ssh.AllowUnknownHostKey;
        set
        {
            if (Model.Ssh.AllowUnknownHostKey == value) return;
            Model.Ssh.AllowUnknownHostKey = value;
            OnPropertyChanged();
        }
    }

    public string HostKeyFingerprint
    {
        get => Model.Ssh.HostKeyFingerprint;
        set
        {
            if (Model.Ssh.HostKeyFingerprint == value) return;
            Model.Ssh.HostKeyFingerprint = value;
            OnPropertyChanged();
        }
    }

    public string AddressForHop => Model.HopAddress;

    public string Summary => $"{Model.PublicAddress}:{Model.Ssh.Port} · {Model.Ssh.User}";

    public string TransportHint => SshTransportFactory.Create(Model).Backend switch
    {
        SshBackend.Plink => "транспорт: plink/pscp (PuTTY)",
        SshBackend.OpenSsh => "транспорт: OpenSSH (ssh/scp)",
        _ => "транспорт: авто"
    };

    private HealthState _health = HealthState.Unknown;
    public HealthState Health
    {
        get => _health;
        set
        {
            if (SetProperty(ref _health, value)) OnPropertyChanged(nameof(HealthText));
        }
    }

    private string _healthDetail = "нет данных";
    public string HealthDetail
    {
        get => _healthDetail;
        set => SetProperty(ref _healthDetail, value);
    }

    public string HealthText => Health switch
    {
        HealthState.Online => "онлайн",
        HealthState.Degraded => "частично",
        HealthState.Offline => "офлайн",
        _ => "неизвестно"
    };

    /// <summary>Синхронизирует модель перед сохранением проекта.</summary>
    public void CommitSecrets()
    {
        Model.Ssh.Password = ProtectedString.FromPlain(PasswordText);
    }
}
