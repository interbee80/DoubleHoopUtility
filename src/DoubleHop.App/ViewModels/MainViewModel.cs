using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using DoubleHop.App.Controls;
using DoubleHop.App.Mvvm;
using DoubleHop.Core.Config;
using DoubleHop.Core.Health;
using DoubleHop.Core.Models;
using DoubleHop.Core.Orchestration;
using DoubleHop.Core.Protocols;
using DoubleHop.Core.Ssh;
using DoubleHop.Core.Storage;

namespace DoubleHop.App.ViewModels;

public sealed record LogLine(DateTimeOffset At, LogLevel Level, string Title, string Text)
{
    public string Header => $"{At:HH:mm:ss}  {Level.ToString().ToUpperInvariant(),-7} {Title}";

    public string LevelGlyph => Level switch
    {
        LogLevel.Success => "✓",
        LogLevel.Warning => "!",
        LogLevel.Error => "✕",
        _ => "•"
    };
}

/// <summary>Главная ViewModel: проект, узлы, сервисы, карта, журнал и операции.</summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private ProjectStore _store = new();
    private readonly HealthMonitor _monitor;

    public MainViewModel()
    {
        _monitor = new HealthMonitor(() => Project, TimeSpan.FromSeconds(6));
        _monitor.Updated += OnHealthUpdated;

        AddProtocolCommand = new RelayCommand(p =>
        {
            if (p is string key) AddService(key);
        });

        RemoveServiceCommand = new RelayCommand(
            _ =>
            {
                if (SelectedService is not null) RemoveService(SelectedService);
            },
            _ => SelectedService is not null);

        RegenerateSecretsCommand = new RelayCommand(
            _ => SelectedService?.RegenerateSecrets(),
            _ => SelectedService is not null);
    }

    public RelayCommand AddProtocolCommand { get; }
    public RelayCommand RemoveServiceCommand { get; }
    public RelayCommand RegenerateSecretsCommand { get; }

    public VpnProject Project { get; private set; } = VpnProject.CreateDefault();

    public ObservableCollection<NodeViewModel> Nodes { get; } = new();
    public ObservableCollection<ServiceViewModel> Services { get; } = new();
    public ObservableCollection<LogLine> Log { get; } = new();

    public IReadOnlyList<ProtocolDefinition> ProtocolCatalog => ProtocolRegistry.Definitions;

    private NodeViewModel? _selectedNode;
    public NodeViewModel? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (!SetProperty(ref _selectedNode, value)) return;
            OnPropertyChanged(nameof(HasSelectedNode));
        }
    }

    private ServiceViewModel? _selectedService;
    public ServiceViewModel? SelectedService
    {
        get => _selectedService;
        set
        {
            if (!SetProperty(ref _selectedService, value)) return;
            OnPropertyChanged(nameof(HasSelectedService));
            OnPropertyChanged(nameof(SelectedClientProfile));
            OnPropertyChanged(nameof(SelectedCharacteristics));
            OnPropertyChanged(nameof(SelectedServiceId));
        }
    }

    public bool HasSelectedNode => SelectedNode is not null;
    public bool HasSelectedService => SelectedService is not null;
    public Guid? SelectedServiceId => SelectedService?.Id;

    public string SelectedClientProfile => SelectedService?.ClientProfile ?? "";
    public IReadOnlyList<string> SelectedCharacteristics => SelectedService?.Characteristics ?? Array.Empty<string>();

    private TopologyModel? _topology;
    public TopologyModel? Topology
    {
        get => _topology;
        private set => SetProperty(ref _topology, value);
    }

    private string _statusText = "готово";
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    public string EnvironmentInfo => SshTransportFactory.DescribeEnvironment();
    public string StorePath => _store.FilePath;

    /// <summary>Загружает проект из произвольного файла (например, созданного CLI).</summary>
    public void LoadProjectFrom(string path)
    {
        var store = new ProjectStore(path);
        if (!File.Exists(store.FilePath))
            throw new FileNotFoundException("Файл проекта не найден", path);

        _store = store;
        Project = store.Load();
        ReloadFromProject();
        RefreshTopology();

        OnPropertyChanged(nameof(StorePath));
        AddLog(LogLevel.Success, "Проект открыт", path);
        AddLog(LogLevel.Info, "Проект",
            $"узлов: {Project.Nodes.Count}, протоколов: {Project.Services.Count}");
    }
    public string ToolchainInfo => SshTransportFactory.DescribeEnvironment();

    public ObservableCollection<DeploymentStep> PlanSteps { get; } = new();

    public string SubTitleLine =>
        $"{Project.Entry?.Name ?? "A"} (вход) → {Project.Exit?.Name ?? "B"} (выход) · протоколов: {Services.Count}";

    // ---------- инициализация ----------

    public void Initialize()
    {
        Project = _store.Load();
        ReloadFromProject();
        ApplyHealth(_monitor.Last);
        RefreshTopology();

        AddLog(LogLevel.Info, "Запуск", $"проект: {_store.FilePath}");
        AddLog(LogLevel.Info, "Окружение", SshTransportFactory.DescribeEnvironment());
        AddLog(LogLevel.Info, "Каталог протоколов",
            string.Join(", ", ProtocolRegistry.Definitions.Select(d => $"{d.DisplayName} ({d.Transport})")));

        _monitor.Start();
    }

    public void ReloadFromProject()
    {
        Nodes.Clear();
        Services.Clear();

        foreach (var node in Project.Nodes)
            Nodes.Add(new NodeViewModel(node));

        foreach (var service in Project.Services)
        {
            var vm = new ServiceViewModel(service, () => Project);
            vm.Changed += OnServiceChanged;
            Services.Add(vm);
        }

        SelectedNode = Nodes.FirstOrDefault();
        SelectedService = Services.FirstOrDefault();
    }

    // ---------- сохранение ----------

    public void Save()
    {
        foreach (var node in Nodes) node.CommitSecrets();
        foreach (var service in Services) service.Refresh();

        _store.Save(Project);
        AddLog(LogLevel.Success, "Сохранение", _store.FilePath);
        StatusText = "проект сохранён";
        RefreshTopology();
    }

    /// <summary>Заполняет проект демонстрационной схемой A/B с тремя протоколами.</summary>
    public void SeedDemoProject()
    {
        var project = VpnProject.CreateDefault();

        var entry = project.Entry!;
        entry.PublicAddress = "203.0.113.10";
        entry.Ssh.User = "root";
        entry.Notes = "Демо-узел A: точка входа, HAProxy + nftables";

        var exit = project.Exit!;
        exit.PublicAddress = "198.51.100.20";
        exit.PrivateAddress = "10.8.0.2";
        exit.Ssh.User = "root";
        exit.Notes = "Демо-узел B: AmneziaWG, MTProto, SOCKS5";

        project.Services.Clear();

        var mtproto = ProtocolRegistry.CreateService("mtproto", entry.Id, exit.Id);
        mtproto.PublicPort = 443;
        mtproto.TargetPort = 443;
        project.Services.Add(mtproto);

        var socks = ProtocolRegistry.CreateService("socks5", entry.Id, exit.Id);
        socks.PublicPort = 1080;
        socks.TargetPort = 1080;
        project.Services.Add(socks);

        var awg = ProtocolRegistry.CreateService("amneziawg", entry.Id, exit.Id);
        awg.PublicPort = 51820;
        awg.TargetPort = 51820;
        project.Services.Add(awg);

        Project = project;
        ReloadFromProject();
        RefreshTopology();
        Save();

        AddLog(LogLevel.Success, "Демо-проект",
            "создана схема A(203.0.113.10) → B(198.51.100.20) с MTProto, SOCKS5 и AmneziaWG");
    }

    // ---------- сервисы ----------

    public ServiceViewModel AddService(string protocolKey)
    {
        var entry = Project.Entry!;
        var exit = Project.Exit!;

        var service = ProtocolRegistry.CreateService(protocolKey, entry.Id, exit.Id);
        service.PublicPort = NextFreePort(service.PublicPort);
        Project.Services.Add(service);

        var vm = new ServiceViewModel(service, () => Project);
        vm.Changed += OnServiceChanged;
        Services.Add(vm);

        SelectedService = vm;
        RefreshTopology();

        AddLog(LogLevel.Info, "Протокол добавлен",
            $"{vm.DisplayName}: A:{vm.PublicPort} → B:{vm.TargetPort} ({vm.HopLine})");

        return vm;
    }

    public void RemoveService(ServiceViewModel service)
    {
        service.Changed -= OnServiceChanged;
        Project.Services.Remove(service.Model);
        Services.Remove(service);

        if (SelectedService == service) SelectedService = Services.FirstOrDefault();
        RefreshTopology();
        AddLog(LogLevel.Warning, "Протокол удалён", service.DisplayName);
    }

    private int NextFreePort(int preferred)
    {
        var used = Project.Services.Select(s => s.PublicPort).ToHashSet();
        var port = preferred;
        while (used.Contains(port) && port < 65535) port++;
        return port;
    }

    private void OnServiceChanged()
    {
        RefreshTopology();
        OnPropertyChanged(nameof(SelectedClientProfile));
        OnPropertyChanged(nameof(SelectedCharacteristics));
    }

    public void SelectServiceById(Guid id)
    {
        var service = Services.FirstOrDefault(s => s.Id == id);
        if (service is not null) SelectedService = service;
    }

    public void SelectNodeById(Guid id)
    {
        var node = Nodes.FirstOrDefault(n => n.Id == id);
        if (node is not null) SelectedNode = node;
    }

    // ---------- доступность ----------

    public async Task CheckNowAsync()
    {
        try
        {
            StatusText = "проверка доступности...";
            var snapshot = await _monitor.CheckAsync();
            ApplyHealth(snapshot);
            StatusText = $"проверено в {snapshot.CheckedAt:HH:mm:ss}";
        }
        catch (Exception ex)
        {
            AddLog(LogLevel.Error, "Проверка доступности", ex.Message);
        }
    }

    private void OnHealthUpdated(HealthSnapshot snapshot)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        dispatcher.Invoke(() =>
        {
            ApplyHealth(snapshot);
            StatusText = $"мониторинг: {snapshot.CheckedAt:HH:mm:ss}";
        });
    }

    private void ApplyHealth(HealthSnapshot snapshot)
    {
        foreach (var node in Nodes)
        {
            var health = snapshot.Node(node.Id);
            node.Health = health?.State ?? HealthState.Unknown;
            node.HealthDetail = health?.Detail ?? "нет данных";
        }

        foreach (var service in Services)
        {
            var health = snapshot.Service(service.Id);
            service.Health = health?.State ?? HealthState.Unknown;
            service.HealthDetail = health?.Detail ?? "нет данных";
        }

        RefreshTopology(snapshot);
    }

    // ---------- карта ----------

    public void RefreshTopology(HealthSnapshot? snapshot = null)
    {
        snapshot ??= _monitor.Last;

        var entry = Nodes.FirstOrDefault(n => n.Model.Role == NodeRole.Entry);
        var exit = Nodes.FirstOrDefault(n => n.Model.Role == NodeRole.Exit);
        if (entry is null || exit is null) return;

        var tcp = HaproxyConfigBuilder.TcpServices(Project, entry.Model).Count;
        var udp = UdpRelayBuilder.UdpServices(Project, entry.Model).Count;

        var model = new TopologyModel
        {
            Title = Project.Name,
            Subtitle = $"схема: клиент → {entry.Name} → {exit.Name} → интернет",
            UpdatedAt = snapshot.CheckedAt,
            Entry = new NodeCardModel
            {
                Id = entry.Id,
                Title = $"{entry.Name}",
                Role = "УЗЕЛ A · ТОЧКА ВХОДА",
                Address = entry.PublicAddress,
                Health = entry.Health,
                HealthDetail = entry.HealthDetail,
                Latency = snapshot.Node(entry.Id)?.LatencyMs is { } ms ? $"{ms} мс" : "",
                Chips = new List<string>
                {
                    $"HAProxy: TCP-сервисов {tcp}",
                    $"nftables DNAT: UDP-сервисов {udp}",
                    $"SSH: {entry.SshUser}@{entry.SshHost}:{entry.SshPort}"
                }
            },
            Exit = new NodeCardModel
            {
                Id = exit.Id,
                Title = $"{exit.Name}",
                Role = "УЗЕЛ B · ВЫХОД",
                Address = exit.PublicAddress,
                Health = exit.Health,
                HealthDetail = exit.HealthDetail,
                Latency = snapshot.Node(exit.Id)?.LatencyMs is { } ms2 ? $"{ms2} мс" : "",
                Chips = new List<string>
                {
                    $"сервисов: {Services.Count(s => s.Enabled)}",
                    $"приватный адрес: {(string.IsNullOrWhiteSpace(exit.PrivateAddress) ? "не задан" : exit.PrivateAddress)}",
                    $"SSH: {exit.SshUser}@{exit.SshHost}:{exit.SshPort}"
                }
            }
        };

        foreach (var service in Services)
        {
            model.Lanes.Add(new LaneModel
            {
                ServiceId = service.Id,
                Protocol = service.Definition.ShortName + (string.IsNullOrWhiteSpace(service.Label) ? "" : $" · {service.Label}"),
                Transport = service.Definition.Transport.ToString().ToUpperInvariant(),
                ColorHex = service.Definition.Accent,
                Health = service.Health,
                Enabled = service.Enabled,
                Ports = $"A:{service.PublicPort} → B:{service.TargetPort}",
                Status = StatusOf(service),
                HopKind = service.HopLine,
                Characteristics = service.Characteristics.ToList()
            });
        }

        Topology = model;

        PlanSteps.Clear();
        foreach (var step in DeploymentPlanner.Build(Project).Steps)
            PlanSteps.Add(step);

        OnPropertyChanged(nameof(SubTitleLine));
    }

    private static string StatusOf(ServiceViewModel service)
    {
        if (!service.Enabled) return "выключен";
        var snapshot = service.Health;
        var latency = service.HealthDetail;

        return snapshot switch
        {
            HealthState.Online => latency.Contains('·') ? latency.Split('·').Last().Trim() : "доступен",
            HealthState.Offline => "недоступен",
            HealthState.Degraded => "частично",
            _ => "ожидание"
        };
    }

    // ---------- план и превью ----------

    public DeploymentPlan BuildPlan() => DeploymentPlanner.Build(Project);

    public List<(string Title, string Content)> BuildPreview() => DeploymentPlanner.BuildPreviewDocuments(Project);

    public async Task<DeploymentReport> RunDeploymentAsync(DeploymentPlan plan, bool stopOnError, CancellationToken ct)
    {
        var runner = new DeploymentRunner();
        runner.Log += entry => Dispatch(() => Log.Add(new LogLine(entry.At, entry.Level, entry.Title, entry.Text)));
        runner.StepStarted += step => Dispatch(() => DeploymentStepStarted?.Invoke(step));
        runner.StepFinished += (step, ok) => Dispatch(() => DeploymentStepFinished?.Invoke(step, ok));

        IsBusy = true;
        try
        {
            return await runner.RunAsync(Project, plan, stopOnError, ct);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Шаг развёртывания начался (для подсветки в окне развёртывания).</summary>
    public event Action<DeploymentStep>? DeploymentStepStarted;

    /// <summary>Шаг развёртывания завершился: (шаг, успех).</summary>
    public event Action<DeploymentStep, bool>? DeploymentStepFinished;

    // ---------- SSH ----------

    public async Task TestSshAsync(NodeViewModel node)
    {
        AddLog(LogLevel.Info, $"SSH {node.Name}", $"подключение к {node.SshUser}@{node.SshHost}:{node.SshPort}...");
        var result = await SshSession.TestAsync(node.Model);
        AddLog(result.Success ? LogLevel.Success : LogLevel.Error, $"SSH {node.Name}", result.Combined);

        if (!result.Success && SshErrorHints.Explain(result.Combined) is { } hint)
            AddLog(LogLevel.Warning, $"SSH {node.Name}: подсказка", hint);

        if (result.Success && string.IsNullOrWhiteSpace(node.HostKeyFingerprint))
        {
            node.HostKeyFingerprint = node.Model.Ssh.HostKeyFingerprint;
            AddLog(LogLevel.Info, $"SSH {node.Name}", $"host key запиннен: {node.HostKeyFingerprint}");
        }
    }

    public async Task InstallSshKeyAsync(NodeViewModel node)
    {
        var (keyPath, publicKey, error) = await SshSession.EnsureLocalKeyPairAsync();
        if (publicKey is null)
        {
            AddLog(LogLevel.Error, "SSH-ключ", error ?? "не удалось создать ключ");
            return;
        }

        AddLog(LogLevel.Info, "SSH-ключ", $"публичный ключ: {publicKey[..Math.Min(48, publicKey.Length)]}...");
        var result = await SshSession.InstallPublicKeyAsync(node.Model, publicKey);

        if (result.Success)
        {
            node.PrivateKeyPath = keyPath!;
            node.AuthByKey = true;
            AddLog(LogLevel.Success, "SSH-ключ",
                $"ключ установлен на {node.Name}. Аутентификация переключена на ключ ({keyPath}).");
        }
        else
        {
            AddLog(LogLevel.Error, "SSH-ключ", result.Combined);
        }
    }

    public async Task RunOnNodeAsync(NodeViewModel node, string command, TimeSpan? timeout = null)
    {
        AddLog(LogLevel.Info, $"SSH {node.Name}", "$ " + command);
        var result = await SshSession.RunCommandAsync(node.Model, command, timeout);
        AddLog(result.Success ? LogLevel.Success : LogLevel.Error, $"SSH {node.Name}", result.Combined);
    }

    public async Task VerifyServiceAsync(ServiceViewModel service)
    {
        var exit = Project.FindNode(service.Model.ExitNodeId) ?? Project.Exit;
        var nodeVm = Nodes.FirstOrDefault(n => n.Id == exit?.Id);
        if (nodeVm is null)
        {
            AddLog(LogLevel.Error, "Проверка сервиса", "не найден узел B");
            return;
        }

        AddLog(LogLevel.Info, $"Проверка {service.Definition.ShortName}",
            $"SSH-проверка сервиса на {nodeVm.Name}: {service.VerificationCommand}");
        await RunOnNodeAsync(nodeVm, service.VerificationCommand, TimeSpan.FromSeconds(45));
    }

    // ---------- журнал ----------

    public void AddLog(LogLevel level, string title, string text)
    {
        Dispatch(() => Log.Add(new LogLine(DateTimeOffset.Now, level, title, text)));
        if (Log.Count > 500) Log.RemoveAt(0);
    }

    private static void Dispatch(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess()) action();
        else dispatcher.Invoke(action);
    }

    public void Dispose()
    {
        _monitor.Updated -= OnHealthUpdated;
        _monitor.Dispose();
    }
}
