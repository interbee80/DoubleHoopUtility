using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DoubleHop.App.Controls;
using DoubleHop.Core.Models;

namespace DoubleHop.UiSmoke;

/// <summary>
/// Проверка рендера карты без показа окна: строит TopologyModel с демо-схемой,
/// рисует контрол в RenderTargetBitmap, сохраняет PNG и валидирует пиксели.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main()
    {
        // Карта берёт палитру из темы, поэтому ресурсы должны быть загружены,
        // как в реальном приложении.
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/DoubleHop;component/Themes/Theme.xaml", UriKind.Absolute)
        });

        var outputPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "artifacts", "map-render.png"));

        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

        var model = BuildDemoModel();
        const int width = 1280;
        const int height = 620;

        var map = new TopologyMap
        {
            Model = model,
            Width = width,
            Height = height
        };

        map.Measure(new Size(width, height));
        map.Arrange(new Rect(0, 0, width, height));
        map.UpdateLayout();

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(map);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));

        using (var stream = File.Create(outputPath))
            encoder.Save(stream);

        var stats = Analyze(bitmap, width, height);

        Console.WriteLine($"PNG: {outputPath} ({new FileInfo(outputPath).Length} байт)");
        Console.WriteLine($"уникальных цветов: {stats.DistinctColors}");
        Console.WriteLine($"непустых пикселей: {stats.NonEmptyPixels}");

        var failures = 0;

        void Check(string name, bool ok, string? detail = null)
        {
            Console.WriteLine(ok ? $"  [ok]   {name}" : $"  [FAIL] {name}{(detail is null ? "" : " :: " + detail)}");
            if (!ok) failures++;
        }

        Check("карта отрисована (много цветов)", stats.DistinctColors > 200, stats.DistinctColors.ToString());
        Check("фон карты тёмный", stats.BackgroundPixel is { } bg && bg.R < 40 && bg.G < 40 && bg.B < 50,
            stats.BackgroundPixel?.ToString() ?? "n/a");
        Check("акцент AmneziaWG (зелёный) присутствует", stats.HasGreen, "");
        Check("акцент MTProto (синий) присутствует", stats.HasBlue, "");
        Check("акцент SOCKS5 (сиреневый) присутствует", stats.HasPurple, "");
        Check("есть светлый текст", stats.HasLightText, "");
        Check("нет ошибок рендера", !stats.Failed, stats.Error);

        // Геометрия полосы протокола: три строки (название, порты, состояние слева-внизу)
        // не должны пересекаться ни при каком масштабе шрифта.
        var rows = LaneTextBands();
        Console.WriteLine($"  полоса {rows.LaneHeight:0}px: заголовок 4→{rows.TitleBottom:0.0}, " +
                          $"порты {rows.PortsTop:0.0}→{rows.PortsBottom:0.0}, состояние {rows.StatusTop:0.0}→{rows.StatusBottom:0.0}");
        Check("полоса: строки не накладываются друг на друга",
            rows.TitleBottom <= rows.PortsTop && rows.PortsBottom <= rows.StatusTop && rows.StatusBottom <= rows.LaneHeight,
            $"title {rows.TitleBottom:0.0}/{rows.PortsTop:0.0}, ports {rows.PortsBottom:0.0}/{rows.StatusTop:0.0}, " +
            $"status {rows.StatusBottom:0.0}/{rows.LaneHeight:0.0}");

        Console.WriteLine(failures == 0 ? "\nРЕНДЕР КАРТЫ OK" : $"\nПРОБЛЕМ: {failures}");
        return failures == 0 ? 0 : 1;
    }

    private static TopologyModel BuildDemoModel() => new()
    {
        Title = "DOUBLE_HOP",
        Subtitle = "схема: клиент → A → B → интернет",
        UpdatedAt = DateTimeOffset.Now,
        Entry = new NodeCardModel
        {
            Id = Guid.NewGuid(),
            Title = "A",
            Role = "УЗЕЛ A · ТОЧКА ВХОДА",
            Address = "203.0.113.10",
            Health = HealthState.Online,
            HealthDetail = "SSH 203.0.113.10:22 доступен",
            Latency = "18 мс",
            Chips = new List<string>
            {
                "HAProxy: TCP-сервисов 2",
                "nftables DNAT: UDP-сервисов 1",
                "SSH: root@203.0.113.10:22"
            }
        },
        Exit = new NodeCardModel
        {
            Id = Guid.NewGuid(),
            Title = "B",
            Role = "УЗЕЛ B · ВЫХОД",
            Address = "198.51.100.20",
            Health = HealthState.Online,
            HealthDetail = "SSH 198.51.100.20:22 доступен",
            Latency = "42 мс",
            Chips = new List<string>
            {
                "сервисов: 3",
                "приватный адрес: 10.8.0.2",
                "SSH: root@198.51.100.20:22"
            }
        },
        Lanes = new List<LaneModel>
        {
            new()
            {
                ServiceId = Guid.NewGuid(),
                Protocol = "MTProto",
                Transport = "TCP",
                ColorHex = "#2AABEE",
                Health = HealthState.Online,
                Enabled = true,
                Ports = "A:443 → B:443",
                Status = "22 мс",
                HopKind = "HAProxy TCP (L4)",
                Characteristics = new List<string> { "secret: dd••••", "воркеров: 4" }
            },
            new()
            {
                ServiceId = Guid.NewGuid(),
                Protocol = "SOCKS5",
                Transport = "TCP",
                ColorHex = "#9B8CFF",
                Health = HealthState.Offline,
                Enabled = true,
                Ports = "A:1080 → B:1080",
                Status = "недоступен",
                HopKind = "HAProxy TCP (L4)",
                Characteristics = new List<string> { "логин: dh_abc123" }
            },
            new()
            {
                ServiceId = Guid.NewGuid(),
                Protocol = "AmneziaWG",
                Transport = "UDP",
                ColorHex = "#4ADE80",
                Health = HealthState.Unknown,
                Enabled = true,
                Ports = "A:51820 → B:51820",
                Status = "ожидание",
                HopKind = "nftables DNAT (UDP)",
                Characteristics = new List<string> { "Jc=5 S1=30 S2=50", "MTU: 1420" }
            }
        }
    };

    /// <summary>
    /// Повторяет вертикальную раскладку DrawLane и возвращает границы текстовых полос,
    /// чтобы проверить отсутствие наложений.
    /// </summary>
    private static (double TitleBottom, double PortsTop, double PortsBottom, double StatusTop, double StatusBottom, double LaneHeight)
        LaneTextBands()
    {
        const double laneHeight = 58;
        const double titleTop = 4;
        const double portsTop = 23;
        var statusTop = laneHeight - 15; // rect.Bottom - 15

        double Measure(string text, double size) =>
            new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                size, Brushes.Black, 1.0).Height;

        var titleBottom = titleTop + Measure("AmneziaWG · основной", 12.5);
        var portsBottom = portsTop + Measure("A:51820 → B:51820", 10.5);
        var statusBottom = statusTop + Measure("недоступен", 10.5);

        return (titleBottom, portsTop, portsBottom, statusTop, statusBottom, laneHeight);
    }

    private sealed class Stats
    {        public int DistinctColors;
        public int NonEmptyPixels;
        public Color? BackgroundPixel;
        public bool HasGreen;
        public bool HasBlue;
        public bool HasPurple;
        public bool HasLightText;
        public bool Failed;
        public string? Error;
    }

    private static Stats Analyze(BitmapSource bitmap, int width, int height)
    {
        var stats = new Stats();

        try
        {
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);

            var colors = new HashSet<uint>();

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var index = y * stride + x * 4;
                    var b = pixels[index];
                    var g = pixels[index + 1];
                    var r = pixels[index + 2];
                    var a = pixels[index + 3];

                    if (a == 0) continue;

                    stats.NonEmptyPixels++;
                    colors.Add((uint)((r << 16) | (g << 8) | b));

                    if (r > 200 && g > 200 && b > 200) stats.HasLightText = true;
                    else if (g > 150 && r < 140 && b < 160) stats.HasGreen = true;
                    else if (b > 180 && r < 120 && g > 120) stats.HasBlue = true;
                    else if (b > 200 && r > 120 && r < 190 && g < 160) stats.HasPurple = true;
                }
            }

            stats.DistinctColors = colors.Count;
            stats.BackgroundPixel = ReadColor(pixels, stride, 2, 2);
        }
        catch (Exception ex)
        {
            stats.Failed = true;
            stats.Error = ex.Message;
        }

        return stats;
    }

    private static Color ReadColor(byte[] pixels, int stride, int x, int y)
    {
        var index = y * stride + x * 4;
        return Color.FromArgb(pixels[index + 3], pixels[index + 2], pixels[index + 1], pixels[index]);
    }
}
