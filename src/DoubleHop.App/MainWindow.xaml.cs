using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DoubleHop.App.ViewModels;
using DoubleHop.App.Views;

namespace DoubleHop.App;

public partial class MainWindow : Window
{
    public MainViewModel ViewModel { get; }

    public MainWindow()
    {
        InitializeComponent();

        ViewModel = new MainViewModel();
        DataContext = ViewModel;
        ViewModel.Initialize();

        Map.ServiceActivated += (_, id) => ViewModel.SelectServiceById(id);
        Map.PeerActivated += (_, id) => ViewModel.SelectPeerById(id);
        Map.TunnelActivated += (_, id) => ViewModel.SelectTunnelById(id);
        Map.NodeActivated += (_, id) => ViewModel.SelectNodeById(id);

        ViewModel.Log.CollectionChanged += OnLogChanged;
        Loaded += (_, _) => ScrollLogToEnd();

        var args = Environment.GetCommandLineArgs();

        var projectIndex = Array.FindIndex(args, a => a.Equals("--project", StringComparison.OrdinalIgnoreCase));
        if (projectIndex >= 0 && projectIndex + 1 < args.Length)
        {
            try
            {
                ViewModel.LoadProjectFrom(args[projectIndex + 1]);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Открытие проекта", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        else if (args.Contains("--demo", StringComparer.OrdinalIgnoreCase) && ViewModel.Services.Count == 0)
        {
            ViewModel.SeedDemoProject();
        }

        if (args.Contains("--share", StringComparer.OrdinalIgnoreCase))
        {
            Loaded += (_, _) =>
            {
                var window = new ShareWindow(ViewModel) { Owner = this };
                window.ShowDialog();
            };
        }

        if (args.Contains("--deploy", StringComparer.OrdinalIgnoreCase))
        {
            Loaded += (_, _) =>
            {
                var window = new DeploymentWindow(ViewModel, autoStart: true) { Owner = this };
                window.ShowDialog();
            };
        }
    }

    private bool _scrollPending;

    /// <summary>
    /// Прокрутку нельзя делать внутри обработчика CollectionChanged: изменение коллекции
    /// ещё не завершено, а прокрутка запускает перерасчёт разметки — WPF падает с
    /// «ItemsControl не соответствует своему источнику элементов». Поэтому откладываем
    /// её до момента, когда очередь диспетчера опустеет.
    /// </summary>
    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) return;
        if (_scrollPending) return;

        _scrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _scrollPending = false;
            ScrollLogToEnd();
        }));
    }

    private void ScrollLogToEnd() => LogScroll.ScrollToEnd();

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        try
        {
            ViewModel.Save();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Сохранение проекта", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        await Task.CompletedTask;
    }

    private async void OnCheckClick(object sender, RoutedEventArgs e) => await ViewModel.CheckNowAsync();

    private void OnPreviewClick(object sender, RoutedEventArgs e)
    {
        var window = new ConfigPreviewWindow(ViewModel) { Owner = this };
        window.ShowDialog();
    }

    private void OnShareClick(object sender, RoutedEventArgs e)
    {
        var window = new ShareWindow(ViewModel) { Owner = this };
        window.ShowDialog();
    }

    private void OnDeployClick(object sender, RoutedEventArgs e)
    {
        var window = new DeploymentWindow(ViewModel) { Owner = this };
        window.ShowDialog();
    }

    private void OnDeleteServiceClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ServiceForActions is not { } service)
        {
            MessageBox.Show(this,
                "Сначала выберите протокол (или устройство внутри него) в списке схемы.",
                "Удаление протокола", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var peers = service.Peers.Count;
        var extra = peers > 0 ? $"\n\nВместе с ним будут удалены устройства: {peers}." : "";

        var result = MessageBox.Show(this,
            $"Удалить «{service.DisplayName}» из схемы?{extra}",
            "Удаление протокола", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        // уводим выбор с удаляемого протокола, иначе панель останется с его данными
        ViewModel.SelectedItem = ViewModel.SchemeItems.FirstOrDefault(i => !ReferenceEquals(i, service));
        ViewModel.RemoveService(service);
    }

    /// <summary>Копия выбранного протокола (пункт контекстного меню и Ctrl+D).</summary>
    private void OnDuplicateProtocolClick(object sender, RoutedEventArgs e) => DuplicateSelectedProtocol();

    private void OnDuplicateShortcut(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.D ||
            (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) == 0)
        {
            return;
        }

        if (DuplicateSelectedProtocol()) e.Handled = true;
    }

    private bool DuplicateSelectedProtocol()
    {
        if (ViewModel.SelectedService is not { } service) return false;

        ViewModel.DuplicateService(service);
        return true;
    }

    private void OnShareSelectedClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedService is null) return;
        OnShareClick(sender, e);
    }

    private async void OnVerifySelectedClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedService is not { } service) return;

        await ViewModel.VerifyServiceAsync(service);
    }

    private void OnClearLogClick(object sender, RoutedEventArgs e) => ViewModel.Log.Clear();

    private void OnOpenProjectClick(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Открыть проект DoubleHop",
            Filter = "Проект DoubleHop (*.json)|*.json|Все файлы (*.*)|*.*",
            InitialDirectory = ViewModel.StorePath is { Length: > 0 } path
                ? Path.GetDirectoryName(path)
                : null
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            ViewModel.LoadProjectFrom(dialog.FileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Открытие проекта", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnSeedDemoClick(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(this,
            "Заполнить проект демонстрационной схемой A/B с MTProto, SOCKS5 и AmneziaWG?\n\n" +
            "Текущий проект будет заменён (сохраняется в файл проекта).",
            "Демо-данные", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        ViewModel.SeedDemoProject();
    }
    private void OnAddTunnelClick(object sender, RoutedEventArgs e) => ViewModel.AddTunnel();

    private void OnRemoveTunnelClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedTunnel is not { } tunnel) return;

        var confirm = MessageBox.Show(this,
            $"Удалить «{tunnel.Name}» (интерфейс {tunnel.Interface})?\n\n" +
            "Протоколы, привязанные к нему, перейдут на первый туннель, после чего потребуется развёртывание.",
            "Туннели", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm == MessageBoxResult.Yes)
            ViewModel.RemoveTunnel(tunnel);
    }
    private void OnAddPeerToServiceClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ServiceViewModel service }) return;

        var peer = service.AddPeer();
        ViewModel.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Пиры",
            $"{service.Definition.ShortName}: добавлено устройство «{peer.Name}» ({peer.Address})");
    }
}