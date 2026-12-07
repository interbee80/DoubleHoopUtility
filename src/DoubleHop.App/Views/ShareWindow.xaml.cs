using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using DoubleHop.App.ViewModels;
using DoubleHop.Core.Profiles;
using DoubleHop.Core.Qr;
using Microsoft.Win32;

namespace DoubleHop.App.Views;

/// <summary>Окно выдачи клиентских ссылок и конфигов: текст, QR, сохранение в файлы.</summary>
public partial class ShareWindow : Window
{
    private readonly MainViewModel _viewModel;
    private IReadOnlyList<ShareArtifact> _artifacts = Array.Empty<ShareArtifact>();
    private byte[]? _currentPng;

    public ShareWindow(MainViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;
        ServiceList.ItemsSource = viewModel.Services;

        if (viewModel.SelectedService is not null)
            ServiceList.SelectedItem = viewModel.SelectedService;
        else if (viewModel.Services.Count > 0)
            ServiceList.SelectedIndex = 0;
        else
            SubtitleText.Text = "В проекте нет включённых протоколов.";
    }

    private ShareArtifact? Current => ArtifactList.SelectedItem as ShareArtifact;

    private void OnServiceSelected(object sender, SelectionChangedEventArgs e)
    {
        if (ServiceList.SelectedItem is not ServiceViewModel service) return;

        // AmneziaWG: сначала профили устройств (пиров), затем общие артефакты протокола
        var artifacts = new List<ShareArtifact>();

        foreach (var (peer, peerArtifacts) in ShareLinks.BuildPeers(_viewModel.Project, service.Model))
            artifacts.AddRange(peerArtifacts);

        artifacts.AddRange(ShareLinks.Build(_viewModel.Project, service.Model));

        _artifacts = artifacts;
        ArtifactList.ItemsSource = _artifacts;

        var peers = service.Peers.Count;
        SubtitleText.Text = $"{service.DisplayName} · {service.PortLine} · {service.HopLine}" +
                            (peers > 0 ? $" · устройств: {peers}" : "");

        if (_artifacts.Count > 0) ArtifactList.SelectedIndex = 0;
    }

    private void OnArtifactSelected(object sender, SelectionChangedEventArgs e)
    {
        var artifact = Current;
        if (artifact is null) return;

        ArtifactTitle.Text = artifact.Title;
        ContentBox.Text = artifact.Content;

        if (!artifact.HasQr)
        {
            _currentPng = null;
            QrImage.Source = null;
            QrHint.Text = "Для этого артефакта QR не формируется — скопируйте текст.";
            return;
        }

        try
        {
            var payload = artifact.QrPayload!;
            var matrix = QrPresets.Encode(payload);
            var scale = QrPresets.ScaleFor(matrix.Size);
            _currentPng = PngImage.RenderQr(matrix, scale, margin: 3);

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = new MemoryStream(_currentPng);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            QrImage.Source = bitmap;
            var eccLabel = QrPresets.EccFor(payload) == QrEcc.Low ? "L" : "M";
            QrHint.Text = $"QR: версия {matrix.Version}, {matrix.Size}×{matrix.Size} модулей, коррекция {eccLabel}, " +
                          $"{payload.Length} символов. Сканируйте камерой телефона; если не читается — " +
                          "нажмите «Сохранить QR…» и откройте картинку.";
        }
        catch (Exception ex)
        {
            _currentPng = null;
            QrImage.Source = null;
            QrHint.Text = "Не удалось построить QR: " + ex.Message;
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (Current is null) return;

        try
        {
            Clipboard.SetText(Current.Content);
            _viewModel.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Буфер обмена",
                $"скопировано: {Current.Title}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Буфер обмена", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OnSavePngClick(object sender, RoutedEventArgs e)
    {
        if (Current is null || _currentPng is null) return;

        var dialog = new SaveFileDialog
        {
            FileName = Sanitize(Current.Title) + ".png",
            Filter = "PNG (*.png)|*.png"
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllBytes(dialog.FileName, _currentPng);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Сохранение QR", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnSaveFileClick(object sender, RoutedEventArgs e)
    {
        if (Current is null) return;

        var dialog = new SaveFileDialog
        {
            FileName = Current.FileName,
            Filter = Current.Kind == ShareArtifactKind.Config
                ? "Конфигурация (*.conf)|*.conf|Текст (*.txt)|*.txt"
                : "Текст (*.txt)|*.txt"
        };

        if (dialog.ShowDialog(this) != true) return;

        try
        {
            File.WriteAllText(dialog.FileName, Current.Content);
            _viewModel.AddLog(DoubleHop.Core.Orchestration.LogLevel.Success, "Экспорт",
                $"{Current.Title} → {dialog.FileName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Сохранение", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Sanitize(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
