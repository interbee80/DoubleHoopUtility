using System.Windows;
using System.Windows.Controls;
using DoubleHop.App.ViewModels;

namespace DoubleHop.App.Views;

public partial class NodeEditorView : UserControl
{
    public NodeEditorView()
    {
        InitializeComponent();

        DataContextChanged += OnDataContextChanged;
        SshPassword.PasswordChanged += OnPasswordChanged;
    }

    private MainViewModel? MainViewModel => (Application.Current?.MainWindow as MainWindow)?.ViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (DataContext is NodeViewModel node && SshPassword.Password != node.PasswordText)
            SshPassword.Password = node.PasswordText;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is NodeViewModel node)
            node.PasswordText = SshPassword.Password;
    }

    private async void OnTestSshClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NodeViewModel node) return;
        if (MainViewModel is not { } main) return;

        await main.TestSshAsync(node);
    }

    private async void OnInstallKeyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NodeViewModel node) return;
        if (MainViewModel is not { } main) return;

        await main.InstallSshKeyAsync(node);
    }

    private void OnConsoleClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NodeViewModel node) return;
        if (MainViewModel is not { } main) return;

        var window = new SshConsoleWindow(node, main)
        {
            Owner = Window.GetWindow(this)
        };

        window.Show();
    }
}
