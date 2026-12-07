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
}
