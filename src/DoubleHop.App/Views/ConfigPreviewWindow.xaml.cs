using System.IO;
using System.Windows;
using System.Windows.Controls;
using DoubleHop.App.ViewModels;
using Microsoft.Win32;

namespace DoubleHop.App.Views;

public sealed class PreviewDoc
{
    public string Title { get; init; } = "";
    public string Content { get; init; } = "";
}

public partial class ConfigPreviewWindow : Window
{
    private readonly List<PreviewDoc> _documents;

    public ConfigPreviewWindow(MainViewModel viewModel)
    {
        InitializeComponent();

        _documents = viewModel.BuildPreview()
            .Select(d => new PreviewDoc { Title = d.Title, Content = d.Content })
            .ToList();

        DocList.ItemsSource = _documents;

        if (_documents.Count > 0)
            DocList.SelectedIndex = 0;
        else
            ContentBox.Text = "Нет артефактов: добавьте хотя бы один протокол.";
    }

    private PreviewDoc? Current => DocList.SelectedItem as PreviewDoc;

    private void OnDocSelected(object sender, SelectionChangedEventArgs e) =>
        ContentBox.Text = Current?.Content ?? "";

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (Current is null) return;

        try
        {
            Clipboard.SetText(Current.Content);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Буфер обмена", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        if (Current is null) return;

        var dialog = new SaveFileDialog
        {
            FileName = Sanitize(Current.Title) + ".txt",
            Filter = "Текстовые файлы (*.txt)|*.txt|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            try
            {
                File.WriteAllText(dialog.FileName, Current.Content);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Сохранение", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private static string Sanitize(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
