using System.Windows;
using System.Windows.Input;
using DoubleHop.App.ViewModels;
using DoubleHop.Core.Orchestration;
using DoubleHop.Core.Ssh;

namespace DoubleHop.App.Views;

public partial class SshConsoleWindow : Window
{
    private readonly NodeViewModel _node;
    private readonly MainViewModel _main;

    public SshConsoleWindow(NodeViewModel node, MainViewModel main)
    {
        InitializeComponent();

        _node = node;
        _main = main;

        Title = $"SSH — {node.Name} ({node.SshUser}@{node.SshHost}:{node.SshPort})";
        HeaderText.Text = $"{node.Name} · {node.SshUser}@{node.SshHost}:{node.SshPort} · {node.TransportHint}";

        Append($"# консоль DoubleHop, узел {node.Name}");
        Append("# команды выполняются неинтерактивно; каждая — отдельный SSH-сеанс");
        CommandBox.Focus();
    }

    private void Append(string text)
    {
        OutputBox.AppendText(text + Environment.NewLine);
        OutputBox.ScrollToEnd();
    }

    private async Task RunAsync(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return;

        Append($"\n{_node.SshUser}@{_node.SshHost} $ {command}");
        CommandBox.IsEnabled = false;

        try
        {
            var result = await SshSession.RunCommandAsync(_node.Model, command, TimeSpan.FromSeconds(120));
            Append(result.Combined.Length > 0 ? result.Combined : $"(пусто, exit {result.ExitCode})");
            Append($"[exit {result.ExitCode}, {result.Duration.TotalSeconds:0.0} c]");

            _main.AddLog(result.Success ? LogLevel.Success : LogLevel.Error,
                $"SSH {_node.Name}", $"$ {command}\n{result.Combined}");
        }
        catch (Exception ex)
        {
            Append("ОШИБКА: " + ex.Message);
        }
        finally
        {
            CommandBox.IsEnabled = true;
            CommandBox.Focus();
            CommandBox.SelectAll();
        }
    }

    private async void OnRunClick(object sender, RoutedEventArgs e) => await RunAsync(CommandBox.Text);

    private async void OnCommandKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await RunAsync(CommandBox.Text);
    }

    private async void OnQuickCommand(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element || element.Tag is not string command) return;
        CommandBox.Text = command;
        await RunAsync(command);
    }
}
