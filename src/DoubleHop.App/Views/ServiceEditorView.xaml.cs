using System.Windows;
using System.Windows.Controls;
using DoubleHop.App.ViewModels;

namespace DoubleHop.App.Views;

public partial class ServiceEditorView : UserControl
{
    public ServiceEditorView()
    {
        InitializeComponent();
    }

    private MainViewModel? MainViewModel => (Application.Current?.MainWindow as MainWindow)?.ViewModel;

    private void OnRegenerateClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServiceViewModel service) return;
        service.RegenerateSecrets();
        MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Info, "Секреты",
            $"{service.Definition.ShortName}: сгенерированы новые значения");
    }

    private async void OnVerifyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServiceViewModel service) return;
        if (MainViewModel is not { } main) return;

        await main.VerifyServiceAsync(service);
    }

    private void OnShareClick(object sender, RoutedEventArgs e)
    {
        if (MainViewModel is not { } main) return;

        var window = new ShareWindow(main) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }

    private void OnCopyFieldClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string value } || string.IsNullOrWhiteSpace(value)) return;

        try
        {
            Clipboard.SetText(value);
            MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Копирование", "значение поля скопировано");
        }
        catch (Exception ex)
        {
            MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Error, "Копирование", ex.Message);
        }
    }
    private void OnAddPeerClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServiceViewModel service) return;

        var peer = service.AddPeer();
        MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Пиры",
            $"{service.Definition.ShortName}: добавлено устройство «{peer.Name}» ({peer.Address})");
    }

    private void OnRemovePeerClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ServiceViewModel service) return;
        if (service.SelectedPeer is not { } peer) return;

        var confirm = MessageBox.Show(
            Window.GetWindow(this)!,
            $"Открепить устройство «{peer.Name}» от интерфейса?\n\nЕго ключ перестанет работать, " +
            "для повторного подключения потребуется новый профиль.",
            "Пиры", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var name = peer.Name;
        var main = MainViewModel;

        service.RemovePeer(peer);

        if (main is not null && ReferenceEquals(main.SelectedItem, peer))
            main.SelectedItem = service;

        main?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Warning, "Пиры",
            $"{service.Definition.ShortName}: устройство «{name}» откреплено");
    }
}