using System.Windows;
using System.Windows.Controls;
using DoubleHop.App.ViewModels;

namespace DoubleHop.App.Views;

public partial class PeerEditorView : UserControl
{
    public PeerEditorView()
    {
        InitializeComponent();
    }

    private MainViewModel? MainViewModel => (Application.Current?.MainWindow as MainWindow)?.ViewModel;

    private void OnCopyPublicKeyClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string key } || string.IsNullOrWhiteSpace(key)) return;

        try
        {
            Clipboard.SetText(key);
            MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Копирование",
                "публичный ключ пира скопирован");
        }
        catch (Exception ex)
        {
            MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Error, "Копирование", ex.Message);
        }
    }

    private void OnShareClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AwgPeerViewModel peer) return;
        if (MainViewModel is not { } main) return;
        if (peer.Service is null) return;

        // в окне ссылок выбираем протокол этого пира
        main.SelectedItem = peer.Service;

        var window = new ShareWindow(main) { Owner = Window.GetWindow(this) };
        window.ShowDialog();
    }
    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AwgPeerViewModel peer) return;
        if (peer.Service is not { } service) return;

        var confirm = MessageBox.Show(
            Window.GetWindow(this)!,
            $"Открепить устройство «{peer.Title}» от интерфейса?\n\n" +
            "Ключ перестанет работать, для повторного подключения потребуется новый профиль.",
            "Пиры", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        var name = peer.Title;
        var main = MainViewModel;

        service.RemovePeer(peer);

        // выбор переводим на сам протокол: редактор удалённого пира показывать нельзя
        if (main is not null && ReferenceEquals(main.SelectedItem, peer))
            main.SelectedItem = service;

        main?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Warning, "Пиры",
            $"устройство «{name}» откреплено от {service.Definition.ShortName}");
    }
}