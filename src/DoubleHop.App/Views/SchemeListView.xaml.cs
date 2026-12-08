using System.Windows;
using System.Windows.Controls;
using DoubleHop.App.ViewModels;
using DoubleHop.Core.Orchestration;

namespace DoubleHop.App.Views;

/// <summary>
/// Список схемы: узлы, туннели и протоколы в одном списке с одним селектом.
/// Действия живут в карточках: у протокола и туннеля это мини-кнопки
/// «копировать», «ссылки и QR» (мини-QR) и «удалить» (крестик).
/// </summary>
public partial class SchemeListView : UserControl
{
    public SchemeListView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    // ---------- действия над выбранным элементом (контекстное меню, Ctrl+D) ----------

    /// <summary>Копия выбранного протокола или туннеля.</summary>
    public bool DuplicateSelected() => Duplicate(Item());

    /// <summary>Профили, ссылки и QR выбранного протокола или туннеля.</summary>
    public void ShareSelected() => Share(Item());

    /// <summary>Удаление выбранного: протокол, туннель или устройство.</summary>
    public void DeleteSelected() => Delete(Item());

    // ---------- мини-кнопки карточек ----------

    private void OnCardDuplicateClick(object sender, RoutedEventArgs e) => Duplicate(ItemOf(sender));

    private void OnCardShareClick(object sender, RoutedEventArgs e) => Share(ItemOf(sender));

    private void OnCardDeleteClick(object sender, RoutedEventArgs e) => Delete(ItemOf(sender));

    private void OnAddPeerToServiceClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;
        if (sender is not FrameworkElement { DataContext: ServiceViewModel service }) return;

        var peer = service.AddPeer();
        vm.AddLog(LogLevel.Success, "Пиры",
            $"{service.Definition.ShortName}: добавлено устройство «{peer.Name}» ({peer.Address})");
    }

    private void OnDuplicateClick(object sender, RoutedEventArgs e) => DuplicateSelected();

    private void OnShareClick(object sender, RoutedEventArgs e) => ShareSelected();

    private void OnDeleteClick(object sender, RoutedEventArgs e) => DeleteSelected();

    private async void OnVerifyClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        if (vm.SelectedService is not { } service)
        {
            MessageBox.Show(Window.GetWindow(this),
                "Сначала выберите протокол в списке схемы.",
                "Проверка по SSH", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        await vm.VerifyServiceAsync(service);
    }

    // ---------- реализация действий ----------

    private object? Item() => ViewModel?.SelectedItem;

    private static object? ItemOf(object sender) =>
        sender is FrameworkElement { DataContext: { } item } ? item : null;

    private bool Duplicate(object? item)
    {
        if (ViewModel is not { } vm) return false;

        switch (item)
        {
            case ServiceViewModel service:
                vm.DuplicateService(service);
                return true;

            case TunnelViewModel tunnel:
                vm.DuplicateTunnel(tunnel);
                return true;

            default:
                return false;
        }
    }

    /// <summary>Окно ссылок и QR открывается сразу на том элементе, у которого нажали кнопку.</summary>
    private void Share(object? item)
    {
        if (ViewModel is not { } vm) return;
        if (item is not ServiceViewModel and not TunnelViewModel) return;

        var window = new ShareWindow(vm, item) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void Delete(object? item)
    {
        if (ViewModel is not { } vm) return;

        switch (item)
        {
            case ServiceViewModel service:
                DeleteService(vm, service);
                break;

            case TunnelViewModel tunnel:
                DeleteTunnel(vm, tunnel);
                break;

            case AwgPeerViewModel peer when peer.Service is { } owner:
                DetachPeer(vm, owner, peer);
                break;
        }
    }

    private void DeleteService(MainViewModel vm, ServiceViewModel service)
    {
        var peers = service.Peers.Count;
        var extra = peers > 0 ? $"\n\nВместе с ним будут удалены устройства: {peers}." : "";

        var result = MessageBox.Show(Window.GetWindow(this),
            $"Удалить «{service.DisplayName}» из схемы?{extra}",
            "Удаление протокола", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes) return;

        // уводим выбор с удаляемого протокола (и с его устройств), иначе панель
        // справа останется с данными того, чего уже нет
        var holdsService = ReferenceEquals(vm.SelectedItem, service) ||
                           vm.SelectedItem is AwgPeerViewModel peer && ReferenceEquals(peer.Service, service);

        if (holdsService)
            vm.SelectedItem = vm.SchemeItems.FirstOrDefault(i => !ReferenceEquals(i, service));

        vm.RemoveService(service);
    }

    private void DeleteTunnel(MainViewModel vm, TunnelViewModel tunnel)
    {
        if (vm.Project.Tunnels.Count <= 1)
        {
            MessageBox.Show(Window.GetWindow(this),
                "Последний туннель удалить нельзя: без туннеля A ↔ B схема не работает.\n\n" +
                "Сначала добавьте ещё один туннель, затем удалите ненужный.",
                "Туннели", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(Window.GetWindow(this),
            $"Удалить «{tunnel.Name}» (интерфейс {tunnel.Interface})?\n\n" +
            "Протоколы, привязанные к нему, перейдут на первый туннель, после чего потребуется развёртывание.",
            "Туннели", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        vm.RemoveTunnel(tunnel);
    }

    private void DetachPeer(MainViewModel vm, ServiceViewModel service, AwgPeerViewModel peer)
    {
        var confirm = MessageBox.Show(Window.GetWindow(this),
            $"Открепить устройство «{peer.Title}» от интерфейса?\n\n" +
            "Его ключ перестанет работать, для повторного подключения потребуется новый профиль.",
            "Пиры", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var name = peer.Title;
        service.RemovePeer(peer);

        if (ReferenceEquals(vm.SelectedItem, peer)) vm.SelectedItem = service;

        vm.AddLog(LogLevel.Warning, "Пиры",
            $"устройство «{name}» откреплено от {service.Definition.ShortName}");
    }
}
