using System.Windows;
using System.Windows.Controls;
using DoubleHop.App.ViewModels;
using DoubleHop.Core.Security;

namespace DoubleHop.App.Views;

public partial class TunnelEditorView : UserControl
{
    public TunnelEditorView()
    {
        InitializeComponent();
    }

    private MainViewModel? MainViewModel => (Application.Current?.MainWindow as MainWindow)?.ViewModel;

    private void OnGenerateKeyAClick(object sender, RoutedEventArgs e) => Generate(isSideA: true);

    private void OnGenerateKeyBClick(object sender, RoutedEventArgs e) => Generate(isSideA: false);

    private void Generate(bool isSideA)
    {
        if (DataContext is not TunnelViewModel tunnel) return;

        var key = WireGuardKeyPair.Generate().PrivateKey;

        if (isSideA)
            tunnel.PrivateKeyA = key;
        else
            tunnel.PrivateKeyB = key;

        tunnel.Normalize();

        MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Туннель",
            $"создан новый приватный ключ стороны {(isSideA ? "A" : "B")}");
    }

    private void OnRegenerateKeysClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not TunnelViewModel tunnel) return;

        var confirm = MessageBox.Show(
            Window.GetWindow(this)!,
            "Перегенерировать ключи обеих сторон туннеля?\n\n" +
            "После сохранения потребуется повторное развёртывание: старые ключи на узлах перестанут работать.",
            "Туннель A ↔ B", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        tunnel.RegenerateKeys();

        MainViewModel?.AddLog(DoubleHop.Core.Orchestration.LogLevel.Warning, "Туннель",
            "ключи обеих сторон перегенерированы — нужно развернуть туннель заново");
    }
}
