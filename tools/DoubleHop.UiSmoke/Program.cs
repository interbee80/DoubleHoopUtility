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
        // Ресурсы берём у самого приложения: карточки схемы используют и тему, и стили,
        // и конвертеры — ровно как в настоящем окне.
        var application = new DoubleHop.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.InitializeComponent();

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
        Check("карта: модель содержит пиров и туннели",
            model.Peers.Count > 0 && model.Tunnels.Count > 0,
            $"пиров {model.Peers.Count}, туннелей {model.Tunnels.Count}");
        Check("нет ошибок рендера", !stats.Failed, stats.Error);

        // Демо-схема для проверки списка: файл проекта не трогаем (save: false),
        // иначе проверка сборки перезапишет проект пользователя
        var vm = new DoubleHop.App.ViewModels.MainViewModel();
        vm.SeedDemoProject(save: false);

        // Пиры живут внутри карточки протокола, а не отдельными элементами списка
        var awgService = vm.Services.FirstOrDefault(s => s.SupportsPeers);
        Check("пиры: список схемы содержит протокол с пирами",
            awgService is not null && awgService.Peers.Count > 0,
            awgService?.Peers.Count.ToString() ?? "нет протокола AmneziaWG");

        Check("пиры: не являются отдельными элементами списка схемы",
            !vm.SchemeItems.OfType<DoubleHop.App.ViewModels.AwgPeerViewModel>().Any(), "");

        Check("пиры: у каждого есть приватный и публичный ключ",
            awgService is not null && awgService.Peers.All(p =>
                !string.IsNullOrWhiteSpace(p.PrivateKey) && !string.IsNullOrWhiteSpace(p.PublicKey) &&
                p.PrivateKey != p.PublicKey), "");

        // выбор пира переключает правую панель на его редактор
        if (awgService is not null)
        {
            var peer = awgService.Peers[0];
            vm.SelectPeerCommand.Execute(peer);
            Check("пиры: выбор пира переключает свойства", ReferenceEquals(vm.SelectedItem, peer), "");

            awgService.AddPeer("новое устройство");
            Check("пиры: новое устройство сразу в карточке протокола",
                awgService.Peers.Count >= 2, awgService.Peers.Count.ToString());
        }

        // Карта ↔ список: выбор пира и туннеля должен быть двусторонним
        if (awgService is not null && awgService.Peers.Count > 0)
        {
            var mapPeer = awgService.Peers[0];
            vm.SelectPeerById(mapPeer.Id);
            Check("карта → список: выбор пира по id", ReferenceEquals(vm.SelectedItem, mapPeer), "");
            Check("список → карта: id выбранного пира", vm.SelectedPeerId == mapPeer.Id, "");
        }

        var tunnel = vm.SchemeItems.OfType<DoubleHop.App.ViewModels.TunnelViewModel>().FirstOrDefault();
        if (tunnel is not null)
        {
            vm.SelectTunnelById(tunnel.Id);
            Check("карта → список: выбор туннеля по id", ReferenceEquals(vm.SelectedItem, tunnel), "");
            Check("список → карта: id выбранного туннеля", vm.SelectedTunnelId == tunnel.Id, "");
        }

        // --- удаление пира и протокола ---
        if (awgService is not null)
        {
            awgService.AddPeer("временное устройство");
            var temporary = awgService.Peers.Last();
            var countBefore = awgService.Peers.Count;

            vm.SelectPeerById(temporary.Id);
            awgService.RemovePeer(temporary);

            Check("удаление пира: устройство действительно удалено",
                awgService.Peers.Count == countBefore - 1 && awgService.Peers.All(p => p.Id != temporary.Id),
                $"{countBefore} → {awgService.Peers.Count}");
            Check("удаление пира: выбор ушёл с удалённого устройства",
                !ReferenceEquals(vm.SelectedItem, temporary), "");

            // удаляем все устройства: пустой список не должен сам восстанавливаться
            while (awgService.Peers.Count > 0)
                awgService.RemovePeer(awgService.Peers[0]);

            Check("удаление пира: пустой список пиров не восстанавливается",
                awgService.Peers.Count == 0, awgService.Peers.Count.ToString());

            // протокол удаляется, даже когда в списке выбран его пир
            awgService.AddPeer("для проверки протокола");
            vm.SelectPeerById(awgService.Peers[0].Id);

            Check("удаление протокола: доступно при выбранном пире",
                ReferenceEquals(vm.ServiceForActions, awgService), "");

            var servicesBefore = vm.Services.Count;
            vm.RemoveService(awgService);
            Check("удаление протокола: протокол удалён",
                vm.Services.Count == servicesBefore - 1, $"{servicesBefore} → {vm.Services.Count}");
            Check("удаление протокола: выбор переведён на другой элемент",
                vm.SelectedItem is not null && !ReferenceEquals(vm.SelectedItem, awgService), "");
        }

        // Геометрия полосы протокола: три строки (название, порты, состояние слева-внизу)
        // не должны пересекаться ни при каком масштабе шрифта.
        var rows = LaneTextBands();
        Console.WriteLine($"  полоса {rows.LaneHeight:0}px: заголовок 4→{rows.TitleBottom:0.0}, " +
                          $"порты {rows.PortsTop:0.0}→{rows.PortsBottom:0.0}, состояние {rows.StatusTop:0.0}→{rows.StatusBottom:0.0}");
        Check("полоса: строки не накладываются друг на друга",
            rows.TitleBottom <= rows.PortsTop && rows.PortsBottom <= rows.StatusTop && rows.StatusBottom <= rows.LaneHeight,
            $"title {rows.TitleBottom:0.0}/{rows.PortsTop:0.0}, ports {rows.PortsBottom:0.0}/{rows.StatusTop:0.0}, " +
            $"status {rows.StatusBottom:0.0}/{rows.LaneHeight:0.0}");

        // ---------- карточки схемы: мини-кнопки у протоколов и туннелей ----------
        var cardsVm = new DoubleHop.App.ViewModels.MainViewModel();
        cardsVm.SeedDemoProject(save: false);

        // 272 px — ширина колонки схемы в окне: 300 минус поля панели (14 + 14)
        const int schemeWidth = 272;
        const int schemeHeight = 820;

        var scheme = new DoubleHop.App.Views.SchemeListView
        {
            DataContext = cardsVm,
            Width = schemeWidth,
            Height = schemeHeight
        };

        scheme.Measure(new Size(schemeWidth, schemeHeight));
        scheme.Arrange(new Rect(0, 0, schemeWidth, schemeHeight));
        scheme.UpdateLayout();

        var cardsBitmap = new RenderTargetBitmap(schemeWidth, schemeHeight, 96, 96, PixelFormats.Pbgra32);
        cardsBitmap.Render(scheme);

        var cardsPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "artifacts", "scheme-cards-render.png"));

        Directory.CreateDirectory(Path.GetDirectoryName(cardsPath)!);

        var cardsEncoder = new PngBitmapEncoder();
        cardsEncoder.Frames.Add(BitmapFrame.Create(cardsBitmap));

        using (var stream = File.Create(cardsPath))
            cardsEncoder.Save(stream);

        Console.WriteLine($"PNG карточек схемы: {cardsPath} ({new FileInfo(cardsPath).Length} байт)");

        var miniCards = cardsVm.Tunnels.Count + cardsVm.Services.Count;

        var miniButtons = Descendants<System.Windows.Controls.Button>(scheme)
            .Where(b => Math.Abs(b.Width - 24) < 0.1)
            .ToList();

        Check("карточки: мини-кнопки у каждого протокола и туннеля",
            miniButtons.Count == miniCards * 3, $"карточек {miniCards}, кнопок {miniButtons.Count}");

        // содержимое кнопки — картинка из ресурсов темы
        var icons = miniButtons
            .Select(b => b.Content as System.Windows.Controls.Image)
            .ToList();

        Check("карточки: в каждой мини-кнопке лежит иконка из ресурсов",
            icons.Count == miniButtons.Count && icons.All(i => i is not null && i.Source is not null),
            $"без иконки: {icons.Count(i => i is null || i.Source is null)} из {miniButtons.Count}");

        // ВАЖНО: один и тот же визуальный элемент нельзя положить в несколько кнопок —
        // иначе иконка остаётся только у карточки, созданной последней, а остальные пустеют
        var distinct = icons.OfType<System.Windows.Controls.Image>().Distinct().Count();
        Check("карточки: у каждой кнопки своя иконка (не общий элемент)",
            distinct == icons.Count, $"экземпляров {distinct} из {icons.Count}");

        Check("карточки: иконка отрисована с ненулевым размером",
            icons.All(i => i is not null && i.RenderSize.Width > 0 && i.RenderSize.Height > 0),
            string.Join(", ", icons.Select(i => i?.RenderSize.Width.ToString("0") ?? "null")));

        // иконка должна реально попадать в отрисованную картинку: светлые штрихи на тёмной карточке
        var drawn = icons
            .OfType<System.Windows.Controls.Image>()
            .Select(i => LightPixels(cardsBitmap, schemeWidth, schemeHeight, BoundsOf(i, scheme)))
            .ToList();

        Check("карточки: каждая иконка видна на отрисованной карточке",
            drawn.Count > 0 && drawn.All(d => d > 10), string.Join(", ", drawn));

        var overflow = miniButtons.Count(b => !Fits(b, scheme, schemeWidth));
        Check("карточки: мини-кнопки целиком внутри списка", overflow == 0, $"вылезло: {overflow}");

        // кнопки не должны отнимать у карточки столько места, чтобы обрезались подписи
        var trimmed = Descendants<System.Windows.Controls.TextBlock>(scheme)
            .Where(t => t.TextTrimming != TextTrimming.None)
            .Select(t =>
            {
                var fits = TextFits(t, out var width, out var desired);
                return (Fits: fits, Text: t.Text, Width: width, Desired: desired);
            })
            .Where(x => !x.Fits)
            .Select(x => $"{x.Text} [{x.Width:0}/{x.Desired:0}]")
            .ToList();

        Check("карточки: подписи помещаются рядом с мини-кнопками",
            trimmed.Count == 0, string.Join(" | ", trimmed));

        // Главное окно собирается на настоящих ресурсах: так ловятся опечатки в разметке
        // (неизвестный StaticResource, потерянный обработчик), которые XAML-компилятор пропускает
        var windowLoads = MainWindowLoads(out var windowError);
        Check("главное окно: разметка загружается и схема наполняется", windowLoads, windowError);

        Console.WriteLine(failures == 0 ? "\nРЕНДЕР КАРТЫ OK" : $"\nПРОБЛЕМ: {failures}");
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// Создаёт главное окно (не показывая его) и сразу освобождает: проверяется только
    /// загрузка разметки и то, что список схемы получил элементы.
    /// </summary>
    private static bool MainWindowLoads(out string error)
    {
        error = "";
        DoubleHop.App.MainWindow? window = null;

        try
        {
            window = new DoubleHop.App.MainWindow();
            return window.ViewModel.SchemeItems.Count > 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            window?.ViewModel.Dispose();
        }
    }

    /// <summary>Все потомки указанного типа в визуальном дереве.</summary>
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);

        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);

            if (child is T typed) yield return typed;

            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    /// <summary>Элемент целиком помещается в корень по горизонтали.</summary>
    private static bool Fits(UIElement element, Visual root, double width)
    {
        var bounds = BoundsOf(element, root);
        return !bounds.IsEmpty && bounds.Left >= -0.5 && bounds.Right <= width + 0.5;
    }

    /// <summary>
    /// Текст помещается в отведённую ему ширину: иначе TextTrimming сокращает подпись
    /// многоточием. Меряем без ограничения ширины и возвращаем элемент в раскладку.
    /// </summary>
    private static bool TextFits(System.Windows.Controls.TextBlock block, out double width, out double desired)
    {
        width = block.ActualWidth;

        block.Measure(new Size(double.PositiveInfinity, block.ActualHeight));
        desired = block.DesiredSize.Width;
        block.InvalidateMeasure();

        return desired <= width + 0.5;
    }

    /// <summary>Границы элемента в координатах корня (пустой прямоугольник, если не виден).</summary>
    private static Rect BoundsOf(UIElement element, Visual root)
    {
        try
        {
            return element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
        }
        catch (InvalidOperationException)
        {
            return Rect.Empty;
        }
    }

    /// <summary>Сколько светлых пикселей попало в отрисованный прямоугольник (модули QR).</summary>
    private static int LightPixels(BitmapSource bitmap, int width, int height, Rect area)
    {
        if (area.IsEmpty) return 0;

        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);

        var light = 0;

        for (var y = Math.Max(0, (int)area.Top); y < Math.Min(height, (int)Math.Ceiling(area.Bottom)); y++)
        {
            for (var x = Math.Max(0, (int)area.Left); x < Math.Min(width, (int)Math.Ceiling(area.Right)); x++)
            {
                var index = y * stride + x * 4;
                if (pixels[index] > 150 && pixels[index + 1] > 150 && pixels[index + 2] > 150) light++;
            }
        }

        return light;
    }

    private static TopologyModel BuildDemoModel() => new()
    {
        Title = "DOUBLE_HOP",
        Subtitle = "схема: пиры → протоколы → A → туннели → B → интернет",
        UpdatedAt = DateTimeOffset.Now,
        Peers = new List<PeerCardModel>
        {
            new() { Id = Guid.NewGuid(), Name = "телефон", Address = "10.20.20.2/32", Enabled = true,
                Health = HealthState.Online, Detail = "AmneziaWG: интерфейс awg0" },
            new() { Id = Guid.NewGuid(), Name = "ноутбук", Address = "10.20.20.3/32", Enabled = true,
                Health = HealthState.Online, Detail = "AmneziaWG: интерфейс awg0" }
        },
        Tunnels = new List<TunnelCardModel>
        {
            new() { Id = Guid.NewGuid(), Name = "Туннель 1", Interface = "dhtun", Subnet = "10.100.0.0/24",
                Ports = "A 10.100.0.2 ↔ B 10.100.0.1", Enabled = true, Health = HealthState.Online,
                Detail = "MTU 1380, порт 51820" },
            new() { Id = Guid.NewGuid(), Name = "Туннель 2", Interface = "dhtun2", Subnet = "10.101.0.0/24",
                Ports = "A 10.101.0.2 ↔ B 10.101.0.1", Enabled = true, Health = HealthState.Degraded,
                Detail = "MTU 1380, порт 51821" }
        },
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
