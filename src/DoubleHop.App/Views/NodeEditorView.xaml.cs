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

    private async void OnResetHostKeyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NodeViewModel node) return;
        if (MainViewModel is not { } main) return;

        var confirm = MessageBox.Show(
            $"Сбросить host key узла «{node.Name}»?\n\n" +
            "Отпечаток будет удалён из проекта и из known_hosts. При следующем подключении " +
            "ключ узла будет принят заново (TOFU).",
            "Сброс host key", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        await main.ResetHostKeyAsync(node);
    }

    private async void OnInstallKeyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NodeViewModel node) return;
        if (MainViewModel is not { } main) return;

        await main.InstallSshKeyAsync(node);
    }

    /// <summary>Создаёт новый приватный ключ (доступно, только если ключа ещё нет).</summary>
    private async void OnGenerateSshKeyClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not NodeViewModel node) return;
        if (MainViewModel is not { } main) return;

        var (keyPath, publicKey, error) = await DoubleHop.Core.Ssh.SshSession.EnsureLocalKeyPairAsync();

        if (publicKey is null || keyPath is null)
        {
            MessageBox.Show(Window.GetWindow(this)!, error ?? "не удалось создать ключ", "Генерация ключа",
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        node.PrivateKeyPath = keyPath;
        node.AuthByKey = true;
        node.Reload();

        main.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "SSH-ключ",
            $"создан новый ключ для {node.Name}: {keyPath}");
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
