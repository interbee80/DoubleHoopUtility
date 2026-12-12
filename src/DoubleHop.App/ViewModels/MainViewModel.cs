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
            if (p is ProtocolType key) AddService(key);
        });

        SelectPeerCommand = new RelayCommand(p =>
        {
            if (p is AwgPeerViewModel peer) SelectedItem = peer;
        });

        AddTunnelCommand = new RelayCommand(_ => AddTunnel());
        RemoveTunnelCommand = new RelayCommand(
            _ => RemoveTunnel(SelectedTunnel),
            _ => SelectedTunnel is not null && Project.Tunnels.Count > 1);

        RemoveServiceCommand = new RelayCommand(
            _ =>
            {
                if (ServiceForActions is { } service) RemoveService(service);
            },
            _ => ServiceForActions is not null);

        RegenerateSecretsCommand = new RelayCommand(
            _ => SelectedService?.RegenerateSecrets(),
            _ => SelectedService is not null);
    }

    public RelayCommand AddTunnelCommand { get; }
    public RelayCommand RemoveTunnelCommand { get; }

    /// <summary>Выбор пира из списка внутри карточки протокола.</summary>
    public RelayCommand SelectPeerCommand { get; }

    public RelayCommand AddProtocolCommand { get; }
    public RelayCommand RemoveServiceCommand { get; }
    public RelayCommand RegenerateSecretsCommand { get; }

    public VpnProject Project { get; private set; } = VpnProject.CreateDefault();

    public ObservableCollection<NodeViewModel> Nodes { get; } = new();
    public ObservableCollection<ServiceViewModel> Services { get; } = new();
    public ObservableCollection<LogLine> Log { get; } = new();

    /// <summary>Единый список схемы: сначала узлы, затем протоколы. Один селект на всё.</summary>
    public ObservableCollection<object> SchemeItems { get; } = new();

    private TunnelViewModel? _tunnel;
    public TunnelViewModel? Tunnel => _tunnel;

    /// <summary>Туннели A ↔ B как элементы схемы (нужны окну «Ссылки и QR»).</summary>
    public IReadOnlyList<TunnelViewModel> Tunnels => SchemeItems.OfType<TunnelViewModel>().ToArray();

    public IReadOnlyList<ProtocolDefinition> ProtocolCatalog => ProtocolRegistry.Definitions;

    private object? _selectedItem;
    public object? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (!SetProperty(ref _selectedItem, value)) return;

            OnPropertyChanged(nameof(SelectedNode));
            OnPropertyChanged(nameof(SelectedService));
            OnPropertyChanged(nameof(HasSelectedNode));
            OnPropertyChanged(nameof(HasSelectedService));
            OnPropertyChanged(nameof(SelectedServiceId));
            OnPropertyChanged(nameof(SelectedNodeId));
            OnPropertyChanged(nameof(SelectedPeerId));
            OnPropertyChanged(nameof(SelectedTunnelId));
            OnPropertyChanged(nameof(ServiceForActions));
        }
    }

    public NodeViewModel? SelectedNode => SelectedItem as NodeViewModel;
    public ServiceViewModel? SelectedService => SelectedItem as ServiceViewModel;

    /// <summary>
    /// Протокол для операций удаления: сам протокол либо тот, чей пир сейчас выбран —
    /// иначе кнопка удаления молча ничего не делает, когда в списке выбран пир.
    /// </summary>
    public ServiceViewModel? ServiceForActions =>
        SelectedService ?? (SelectedItem as AwgPeerViewModel)?.Service;
    public TunnelViewModel? SelectedTunnel => SelectedItem as TunnelViewModel;

    public bool HasSelectedNode => SelectedNode is not null;
    public bool HasSelectedService => SelectedService is not null;
    public Guid? SelectedServiceId => SelectedService?.Id;
    public Guid? SelectedNodeId => SelectedNode?.Id;
    public Guid? SelectedPeerId => (SelectedItem as AwgPeerViewModel)?.Id;
    public Guid? SelectedTunnelId => SelectedTunnel?.Id;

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
        SchemeItems.Clear();

        Project.EnsureTunnels();

        // туннелей может быть несколько — каждый отдельным элементом схемы
        foreach (var tunnel in Project.Tunnels)
            SchemeItems.Add(new TunnelViewModel(tunnel, OnTunnelChanged));

        _tunnel = SchemeItems.OfType<TunnelViewModel>().FirstOrDefault();

        foreach (var node in Project.Nodes)
        {
            var vm = new NodeViewModel(node);
            Nodes.Add(vm);
            SchemeItems.Add(vm);
        }

        foreach (var service in Project.Services)
        {
            // Протокол может быть неизвестен (старый проект, новая версия каталога,
            // битая настройка) — из-за одного такого сервиса окно падать не должно.
            try
            {
                var vm = new ServiceViewModel(service, () => Project);
                vm.Changed += OnServiceChanged;
                Services.Add(vm);
                SchemeItems.Add(vm);
            }
            catch (Exception ex)
            {
                AddLog(LogLevel.Error, "Протокол недоступен",
                    $"{service.ProtocolKey}: сервис пропущен в списке схемы — {ex.Message}");
            }
        }

        SelectedItem = SchemeItems.FirstOrDefault();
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

    /// <summary>
    /// Заполняет проект демонстрационной схемой A/B с тремя протоколами.
    /// </summary>
    /// <param name="save">Сохранять проект в файл: проверкам интерфейса файл не нужен.</param>
    public void SeedDemoProject(bool save = true)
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

        var mtproto = ProtocolRegistry.CreateService(ProtocolType.mtproto, entry.Id, exit.Id);
        mtproto.PublicPort = 443;
        mtproto.TargetPort = 443;
        project.Services.Add(mtproto);

        var socks = ProtocolRegistry.CreateService(ProtocolType.socks5, entry.Id, exit.Id);
        socks.PublicPort = 1080;
        socks.TargetPort = 1080;
        project.Services.Add(socks);

        var awg = ProtocolRegistry.CreateService(ProtocolType.amneziawg, entry.Id, exit.Id);
        awg.PublicPort = 51820;
        awg.TargetPort = 51820;
        project.Services.Add(awg);

        Project = project;
        ReloadFromProject();
        RefreshTopology();

        if (save) Save();

        AddLog(LogLevel.Success, "Демо-проект",
            "создана схема A(203.0.113.10) → B(198.51.100.20) с MTProto, SOCKS5 и AmneziaWG");
    }

    // ---------- сервисы ----------

    public ServiceViewModel AddService(ProtocolType protocolKey)
    {
        var entry = Project.Entry!;
        var exit = Project.Exit!;

        var service = ProtocolRegistry.CreateService(protocolKey, entry.Id, exit.Id);
        service.PublicPort = NextFreePort(service.PublicPort);
        Project.Services.Add(service);

        var vm = new ServiceViewModel(service, () => Project);
        vm.Changed += OnServiceChanged;
        Services.Add(vm);
        SchemeItems.Add(vm);

        SelectedItem = vm;
        RefreshTopology();

        AddLog(LogLevel.Info, "Протокол добавлен",
            $"{vm.DisplayName}: A:{vm.PublicPort} → B:{vm.TargetPort} ({vm.HopLine})");

        return vm;
    }

    /// <summary>
    /// <summary>Добавляет ещё один туннель A ↔ B со своим интерфейсом, подсетью и портом.</summary>
    public TunnelViewModel AddTunnel()
    {
        var index = Project.Tunnels.Count + 1;

        var tunnel = new TunnelConfig
        {
            Name = $"Туннель {index}",
            Interface = index == 1 ? TunnelBuilder.DefaultInterface : $"dhtun{index}",
            ListenPort = NextFreeTunnelPort(),
            PeerA = new TunnelPeer { Address = $"10.{100 + index}.0.2/24" },
            PeerB = new TunnelPeer { Address = $"10.{100 + index}.0.1/24" }
        };

        tunnel.EnsureSecrets();
        Project.Tunnels.Add(tunnel);

        var vm = new TunnelViewModel(tunnel, OnTunnelChanged);
        var insertAt = SchemeItems.OfType<TunnelViewModel>().Count();
        SchemeItems.Insert(insertAt, vm);

        SelectedItem = vm;
        Save();
        RefreshTopology();

        AddLog(LogLevel.Success, "Туннель добавлен",
            $"{tunnel.Name}: интерфейс {tunnel.Interface}, {tunnel.PeerB.Address}, порт {tunnel.ListenPort}");

        return vm;
    }

    /// <summary>
    /// Копия туннеля: параметры обфускации переносятся, но интерфейс, подсеть, порт
    /// и ключи новые — иначе два туннеля не смогут работать на одних узлах.
    /// </summary>
    public TunnelViewModel DuplicateTunnel(TunnelViewModel source)
    {
        var index = Project.Tunnels.Count + 1;

        var copy = source.Model.Clone();
        copy.Name = $"{(string.IsNullOrWhiteSpace(source.Model.Name) ? "Туннель" : source.Model.Name)} (копия)";
        copy.Interface = $"dhtun{index}";
        copy.ListenPort = NextFreeTunnelPort();
        copy.PeerA = new TunnelPeer { Address = $"10.{100 + index}.0.2/24" };
        copy.PeerB = new TunnelPeer { Address = $"10.{100 + index}.0.1/24" };
        copy.EnsureSecrets();

        Project.Tunnels.Add(copy);

        var vm = new TunnelViewModel(copy, OnTunnelChanged);
        var insertAt = SchemeItems.IndexOf(source);
        SchemeItems.Insert(insertAt >= 0 ? insertAt + 1 : SchemeItems.Count, vm);

        SelectedItem = vm;
        Save();
        RefreshTopology();

        AddLog(LogLevel.Success, "Туннель скопирован",
            $"{source.Name} → {copy.Name}: интерфейс {copy.Interface}, {copy.PeerB.Address}, порт {copy.ListenPort}");

        return vm;
    }
    /// <summary>Убирает туннель; последний удалить нельзя — схема без туннеля не работает.</summary>
    public void RemoveTunnel(TunnelViewModel? tunnel)
    {
        if (tunnel is null || Project.Tunnels.Count <= 1) return;

        var wasSelected = ReferenceEquals(SelectedItem, tunnel);

        Project.Tunnels.Remove(tunnel.Model);
        SchemeItems.Remove(tunnel);

        foreach (var service in Project.Services.Where(s => s.TunnelId == tunnel.Id))
            service.TunnelId = Project.Tunnels[0].Id;

        // выбор уводим только с удалённого туннеля: копия соседнего его не трогает
        if (wasSelected) SelectedItem = SchemeItems.FirstOrDefault();
        Save();
        RefreshTopology();

        AddLog(LogLevel.Warning, "Туннель удалён", tunnel.Name);
    }

    private int NextFreeTunnelPort()
    {
        var used = Project.Tunnels.Select(t => t.ListenPort).ToHashSet();
        var port = 51820;

        while (used.Contains(port) && port < 65000) port++;
        return port;
    }
    /// Копия протокола: настройки переносятся как есть, меняются только идентификатор,
    /// публичный порт (чтобы не конфликтовал) и метка.
    /// </summary>
    public ServiceViewModel DuplicateService(ServiceViewModel source)
    {
        var copy = new PublishedService
        {
            ProtocolKey = source.Model.ProtocolKey,
            EntryNodeId = source.Model.EntryNodeId,
            ExitNodeId = source.Model.ExitNodeId,
            TargetPort = source.Model.TargetPort,
            PublicPort = NextFreePort(source.Model.PublicPort + 1),
            Enabled = source.Model.Enabled,
            Label = NextFreeLabel(source)
        };

        foreach (var pair in source.Model.Settings)
            copy.Settings[pair.Key] = pair.Value;

        // Ключи и прочие секреты остаются своими: копия не должна делить криптографию
        // с оригиналом, иначе два протокола будут выдавать себя за один и тот же узел.
        ClearSecrets(copy);
        ProtocolRegistry.Get(copy.ProtocolKey).EnsureSecrets(copy);

        // Туннельный протокол нельзя копировать «как есть»: два одинаковых контейнера и
        // интерфейса на одном узле — это один хоп, а не два. Копии даём своё имя,
        // свой интерфейс, свою подсеть и свой порт.
        if (copy.ProtocolKey == ProtocolType.amneziawg)
            MakeTunnelCopyDistinct(copy, source.Model.ProtocolKey);

        Project.Services.Add(copy);

        var vm = new ServiceViewModel(copy, () => Project);
        vm.Changed += OnServiceChanged;

        Services.Add(vm);
        SchemeItems.Add(vm);

        // вставляем копию сразу после оригинала в общем списке схемы
        var originIndex = SchemeItems.IndexOf(source);
        if (originIndex >= 0)
        {
            SchemeItems.Remove(vm);
            SchemeItems.Insert(originIndex + 1, vm);
        }

        SelectedItem = vm;
        RefreshTopology();

        AddLog(LogLevel.Success, "Протокол скопирован",
            $"{source.DisplayName} → {vm.DisplayName}: A:{vm.PublicPort} → B:{vm.TargetPort}");

        return vm;
    }

    /// <summary>
    /// Делает копию туннельного протокола самостоятельным хопом: уникальные контейнер,
    /// имя интерфейса, подсеть туннеля и порт назначения на узле B.
    /// </summary>
    private void MakeTunnelCopyDistinct(PublishedService copy, ProtocolType protocolKey)
    {
        var others = Project.Services
            .Where(s => !ReferenceEquals(s, copy) && s.ProtocolKey == protocolKey)
            .ToList();

        var usedContainers = others.Select(s => s.Setting("container")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedIfaces = others.Select(s => s.Setting("iface")).Where(v => v.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedTargetPorts = others.Select(s => s.TargetPort).ToHashSet();

        // контейнер: doublehop-amneziawg → doublehop-amneziawg-2
        var baseContainer = string.IsNullOrWhiteSpace(copy.Setting("container"))
            ? "doublehop-amneziawg"
            : copy.Setting("container");

        var container = baseContainer;
        var index = 2;
        while (usedContainers.Contains(container))
        {
            container = $"{baseContainer.TrimEnd('-')}-{index}";
            index++;
        }

        copy.Set("container", container);

        // интерфейс: awg0 → awg1, awg2…
        var iface = 0;
        while (usedIfaces.Contains($"awg{iface}")) iface++;
        copy.Set("iface", $"awg{iface}");

        // подсеть туннеля: берём следующий свободный второй октет
        var usedSubnets = others
            .Select(s => SubnetOf(s.Setting("server_address")))
            .Where(v => v.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var (server, client) = NextFreeTunnelSubnet(usedSubnets);
        copy.Set("server_address", server);
        copy.Set("client_address", client);

        // порт на узле B — тоже свой
        var targetPort = copy.TargetPort;
        while (usedTargetPorts.Contains(targetPort) && targetPort < 65535) targetPort++;
        copy.TargetPort = targetPort;
    }

    /// <summary>Подсеть адреса вида 10.66.66.1/24 → 10.66.66.0/24.</summary>
    private static string SubnetOf(string address)
    {
        var parts = address.Split('/');
        if (parts.Length != 2) return "";

        var octets = parts[0].Split('.');
        if (octets.Length != 4 || !int.TryParse(parts[1], out var prefix)) return "";

        if (prefix >= 24)
            return $"{octets[0]}.{octets[1]}.{octets[2]}.0/24";

        if (prefix >= 16)
            return $"{octets[0]}.{octets[1]}.0.0/16";

        return $"{octets[0]}.0.0.0/8";
    }

    /// <summary>Следующая свободная подсеть туннеля (серверный и клиентский адреса).</summary>
    private static (string Server, string Client) NextFreeTunnelSubnet(IReadOnlySet<string> used)
    {
        for (var second = 20; second < 250; second++)
        {
            var candidate = $"10.{second}.10.0/24";
            if (used.Contains(candidate)) continue;

            return ($"10.{second}.10.1/24", $"10.{second}.10.2/32");
        }

        return ("10.250.10.1/24", "10.250.10.2/32");
    }

    /// <summary>
    /// Очищает сгенерированные секреты сервиса, чтобы копия получила собственные
    /// (иначе два протокола делили бы ключи и выдавали себя за один узел).
    /// </summary>
    private static void ClearSecrets(PublishedService service)
    {
        var definition = ProtocolRegistry.Get(service.ProtocolKey).Definition;

        foreach (var field in definition.Fields.Where(f => f.IsGenerated && !f.IsDerived))
            service.Set(field.Key, "");
    }

    /// <summary>Метка копии: «основной» → «основной (копия)», далее с номером.</summary>
    private string NextFreeLabel(ServiceViewModel source)
    {
        var baseLabel = string.IsNullOrWhiteSpace(source.Model.Label)
            ? source.Definition.ShortName
            : source.Model.Label;

        var taken = Project.Services.Select(s => s.Label).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidate = $"{baseLabel} (копия)";
        var index = 2;
        while (taken.Contains(candidate))
        {
            candidate = $"{baseLabel} (копия {index})";
            index++;
        }

        return candidate;
    }

    public void RemoveService(ServiceViewModel service)
    {
        service.Changed -= OnServiceChanged;
        Project.Services.Remove(service.Model);
        Services.Remove(service);
        SchemeItems.Remove(service);

        if (ReferenceEquals(SelectedItem, service)) SelectedItem = SchemeItems.FirstOrDefault();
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
        // пир мог быть удалён — тогда держать его выбранным нельзя
        if (SelectedItem is AwgPeerViewModel peer &&
            !Services.Any(s => s.Peers.Contains(peer)))
        {
            SelectedItem = peer.Service ?? (object?)Services.FirstOrDefault() ?? SchemeItems.FirstOrDefault();
        }

        RefreshTopology();
    }

    private void OnTunnelChanged()
    {
        Project.EnsureTunnels();
        RefreshTopology();
        OnPropertyChanged(nameof(Tunnel));
    }

    /// <summary>Выбор туннеля кликом по карте.</summary>
    public void SelectTunnelById(Guid id)
    {
        var tunnel = SchemeItems.OfType<TunnelViewModel>().FirstOrDefault(t => t.Id == id);
        if (tunnel is not null) SelectedItem = tunnel;
    }

    /// <summary>Выбор пира кликом по карте.</summary>
    public void SelectPeerById(Guid id)
    {
        foreach (var service in Services.Where(s => s.SupportsPeers))
        {
            var peer = service.Peers.FirstOrDefault(p => p.Id == id);
            if (peer is not null)
            {
                SelectedItem = peer;
                return;
            }
        }
    }

    public void SelectServiceById(Guid id)
    {
        var service = Services.FirstOrDefault(s => s.Id == id);
        if (service is not null) SelectedItem = service;
    }

    public void SelectNodeById(Guid id)
    {
        var node = Nodes.FirstOrDefault(n => n.Id == id);
        if (node is not null) SelectedItem = node;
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
            Subtitle = $"схема: пиры → протоколы → {entry.Name} → туннели → {exit.Name} → интернет",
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

        // --- пиры интерфейсов AmneziaWG: самое левое звено схемы ---
        foreach (var service in Services.Where(s => s.SupportsPeers))
        {
            foreach (var peer in service.Peers)
            {
                model.Peers.Add(new PeerCardModel
                {
                    Id = peer.Id,
                    Name = string.IsNullOrWhiteSpace(peer.Name) ? "устройство" : peer.Name,
                    Address = peer.Address,
                    Enabled = peer.Enabled,
                    Health = peer.Enabled ? service.Health : HealthState.Unknown,
                    Detail = $"{service.Definition.ShortName}: интерфейс {service.Model.Setting("iface")}"
                });
            }
        }

        // --- туннели A ↔ B: между узлами ---
        foreach (var tunnel in Project.Tunnels)
        {
            model.Tunnels.Add(new TunnelCardModel
            {
                Id = tunnel.Id,
                Name = string.IsNullOrWhiteSpace(tunnel.Name) ? "Туннель" : tunnel.Name,
                Interface = string.IsNullOrWhiteSpace(tunnel.Interface) ? "dhtun" : tunnel.Interface,
                Subnet = DoubleHop.Core.Protocols.Providers.TunnelMath.Subnet(tunnel.PeerB.Address),
                Ports = $"A {tunnel.PeerA.Address} ↔ B {tunnel.PeerB.Address}",
                Enabled = tunnel.Enabled,
                Health = entry.Health == HealthState.Online && exit.Health == HealthState.Online
                    ? HealthState.Online
                    : HealthState.Unknown,
                Detail = $"MTU {tunnel.Mtu}, порт {tunnel.ListenPort}"
            });
        }

        Topology = model;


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

    /// <summary>Сбрасывает запинненный host key узла (и запись в known_hosts).</summary>
    public async Task ResetHostKeyAsync(NodeViewModel node)
    {
        var previous = node.HostKeyFingerprint;
        var knownHostsCleared = await HostKeyService.ResetAsync(node.Model);

        node.Reload();
        Save();

        AddLog(LogLevel.Success, $"Host key {node.Name}",
            previous.Length > 0 ? $"отпечаток сброшен (был {previous})" : "отпечаток и так был пуст");
        AddLog(LogLevel.Info, $"Host key {node.Name}",
            knownHostsCleared ? "запись удалена из known_hosts" : "в known_hosts записи не было");

        StatusText = "host key сброшен — нажмите «Проверить SSH», чтобы запинить заново";
    }

    public async Task TestSshAsync(NodeViewModel node)
    {
        AddLog(LogLevel.Info, $"SSH {node.Name}", $"подключение к {node.SshUser}@{node.SshHost}:{node.SshPort}...");
        AddLog(LogLevel.Info, $"SSH {node.Name}", SshTransportFactory.Describe(node.Model));
        var result = await SshSession.TestAsync(node.Model);

        if (result.Success && string.IsNullOrWhiteSpace(node.HostKeyFingerprint))
        {
            // OpenSSH-транспорт сам отпечаток не запрашивает — берём его явно
            // (ssh-keyscan, диагностика plink или наш known_hosts).
            var fingerprint = await HostKeyService.EnsureAsync(node.Model);

            if (!string.IsNullOrWhiteSpace(fingerprint))
            {
                node.HostKeyFingerprint = fingerprint;
                node.Reload();
                AddLog(LogLevel.Info, $"SSH {node.Name}", $"host key запиннен: {fingerprint}");
            }
            else
            {
                AddLog(LogLevel.Warning, $"SSH {node.Name}",
                    "подключение прошло, но отпечаток host key получить не удалось");
            }
        }

        AddLog(result.Success ? LogLevel.Success : LogLevel.Error, $"SSH {node.Name}", result.Combined);

        if (!result.Success && SshErrorHints.Explain(result.Combined) is { } hint)
            AddLog(LogLevel.Warning, $"SSH {node.Name}: подсказка", hint);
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
        AddLog(LogLevel.Info, $"SSH-ключ {node.Name}",
            $"ставим ключ: {SshTransportFactory.Describe(node.Model)}");

        StatusText = $"установка ключа на {node.Name}...";
        var result = await SshSession.InstallPublicKeyAsync(node.Model, publicKey);

        // по ходу подключения мог запинниться host key — показываем его в свойствах узла
        node.Reload();

        if (result.Success && result.Combined.Contains("KEY_INSTALLED", StringComparison.Ordinal))
        {
            node.PrivateKeyPath = keyPath!;
            node.AuthByKey = true;
            node.Reload();
            Save();

            AddLog(LogLevel.Success, "SSH-ключ",
                $"ключ установлен на {node.Name}. Аутентификация переключена на ключ ({keyPath}).");
            StatusText = $"ключ установлен на {node.Name}";

            return;
        }

        AddLog(LogLevel.Error, "SSH-ключ", result.Success
            ? "команда прошла, но подтверждения установки нет: " + result.Combined
            : result.Combined);

        if (SshErrorHints.Explain(result.Combined) is { } keyHint)
            AddLog(LogLevel.Warning, "SSH-ключ: подсказка", keyHint);

        StatusText = $"ключ на {node.Name} установить не удалось";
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
        var line = new LogLine(DateTimeOffset.Now, level, title, text);

        // ВАЖНО: и добавление, и обрезка — строго в UI-потоке.
        // Иначе ObservableCollection меняется из фонового потока, и WPF падает
        // с «ItemsControl не соответствует своему источнику элементов».
        Dispatch(() =>
        {
            // сначала обрезаем, потом добавляем: одна строка — одно изменение коллекции
            while (Log.Count >= 500)
                Log.RemoveAt(0);

            Log.Add(line);
        });

        AppendToJournalFile(line);
    }

    private static readonly object JournalLock = new();

    /// <summary>Дублирует журнал в файл — чтобы разбирать сбои без скриншотов.</summary>
    private static void AppendToJournalFile(LogLine line)
    {
        try
        {
            var path = AppPaths.JournalFile;

            lock (JournalLock)
            {
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 2 * 1024 * 1024)
                    File.WriteAllText(path, "");

                File.AppendAllText(path,
                    $"{line.At:yyyy-MM-dd HH:mm:ss}  {line.Level.ToString().ToUpperInvariant(),-7} " +
                    $"{line.Title} | {line.Text.Replace("\r\n", "\n").Replace("\n", " / ")}{Environment.NewLine}");
            }
        }
        catch
        {
            // журнал на диске вспомогательный: его сбой не должен ломать приложение
        }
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
