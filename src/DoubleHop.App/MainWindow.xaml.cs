using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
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

    private void OnLogChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            ScrollLogToEnd();
    }

    private void ScrollLogToEnd()
    {
        if (LogList.Items.Count == 0) return;
        LogList.ScrollIntoView(LogList.Items[^1]);
    }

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
        if (ViewModel.SelectedService is null) return;

        var result = MessageBox.Show(this,
            $"Удалить «{ViewModel.SelectedService.DisplayName}» из схемы?",
            "Удаление протокола", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
            ViewModel.RemoveService(ViewModel.SelectedService);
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

    private void OnCopyProfileClick(object sender, RoutedEventArgs e)
    {
        var text = ViewModel.SelectedClientProfile;
        if (string.IsNullOrWhiteSpace(text)) return;

        try
        {
            Clipboard.SetText(text);
            ViewModel.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Буфер обмена",
                "профиль клиента скопирован");
        }
        catch (Exception ex)
        {
            ViewModel.AddLog(DoubleHop.Core.Orchestration.LogLevel.Error, "Буфер обмена", ex.Message);
        }
    }
}
