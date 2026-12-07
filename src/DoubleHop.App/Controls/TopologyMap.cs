using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DoubleHop.Core.Models;

namespace DoubleHop.App.Controls;

/// <summary>
/// Визуальная карта DOUBLE_HOP: клиент → узел A → узел B → интернет,
/// с полосами протоколов, их характеристиками и индикацией доступности.
/// </summary>
public sealed class TopologyMap : FrameworkElement
{
    // ---- палитра берётся из Themes/Theme.xaml, в коде hex-значений нет ----
    private static Brush MapBrush(string key) => (Application.Current?.TryFindResource(key) as Brush) ?? FallbackBrush;

    private static readonly Brush FallbackBrush = CreateFallback();

    private static Brush CreateFallback()
    {
        var brush = new SolidColorBrush(Color.FromRgb(0x64, 0x74, 0x8B));
        brush.Freeze();
        return brush;
    }

    private static Brush CardBrush => MapBrush("MapCardBrush");
    private static Brush CardBrushAlt => MapBrush("MapCardAltBrush");
    private static Brush EdgeBrush => MapBrush("MapEdgeBrush");
    private static Brush TextBrush => MapBrush("MapTextBrush");
    private static Brush MutedBrush => MapBrush("MapMutedBrush");
    private static Brush DimBrush => MapBrush("MapDimBrush");
    private static Brush SurfaceBrush => MapBrush("MapSurfaceBrush");
    private static Brush HoverBrush => MapBrush("MapHoverBrush");

    private static Brush OnlineBrush => MapBrush("HealthOnlineBrush");
    private static Brush DegradedBrush => MapBrush("HealthDegradedBrush");
    private static Brush OfflineBrush => MapBrush("HealthOfflineBrush");
    private static Brush UnknownBrush => MapBrush("HealthUnknownBrush");

    private readonly List<(Rect Rect, Guid Id, bool IsNode)> _hits = new();
    private readonly Dictionary<string, Brush> _laneBrushes = new();

    private Guid? _hovered;
    private double _dpi = 1.0;

    public TopologyMap()
    {
        ClipToBounds = true;
        SnapsToDevicePixels = true;
    }

    public static readonly DependencyProperty ModelProperty = DependencyProperty.Register(
        nameof(Model), typeof(TopologyModel), typeof(TopologyMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public TopologyModel? Model
    {
        get => (TopologyModel?)GetValue(ModelProperty);
        set => SetValue(ModelProperty, value);
    }

    public static readonly DependencyProperty SelectedServiceIdProperty = DependencyProperty.Register(
        nameof(SelectedServiceId), typeof(Guid?), typeof(TopologyMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Guid? SelectedServiceId
    {
        get => (Guid?)GetValue(SelectedServiceIdProperty);
        set => SetValue(SelectedServiceIdProperty, value);
    }

    public static readonly DependencyProperty SelectedNodeIdProperty = DependencyProperty.Register(
        nameof(SelectedNodeId), typeof(Guid?), typeof(TopologyMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Guid? SelectedNodeId
    {
        get => (Guid?)GetValue(SelectedNodeIdProperty);
        set => SetValue(SelectedNodeIdProperty, value);
    }

    public event EventHandler<Guid>? ServiceActivated;
    public event EventHandler<Guid>? NodeActivated;

    protected override void OnRender(DrawingContext dc)
    {
        _dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        _hits.Clear();

        var width = ActualWidth;
        var height = ActualHeight;
        dc.DrawRectangle(SurfaceBrush, null, new Rect(0, 0, width, height));

        var model = Model;
        if (model is null || width < 240 || height < 160) return;

        DrawHeader(dc, model, width);

        const double pad = 22;
        const double clientW = 128;
        const double internetW = 140;
        double cardW = 238;
        double laneGap = 232;

        var available = width - pad * 2 - clientW - internetW - 112;
        var needed = cardW * 2 + laneGap;
        if (needed > available)
        {
            laneGap = Math.Max(130, available - cardW * 2);
            if (cardW * 2 + laneGap > available)
                cardW = Math.Max(150, (available - laneGap) / 2);
        }

        var lanes = Math.Max(model.Lanes.Count, 1);
        const double rowH = 64;
        var lanesHeight = lanes * rowH;
        var cardHeight = Math.Max(168, 104 + Math.Min(lanes, 6) * 20);

        var contentTop = 78.0;
        var contentHeight = Math.Max(lanesHeight, cardHeight);
        var availableHeight = height - contentTop - 54;
        if (contentHeight > availableHeight) contentHeight = Math.Max(availableHeight, 120);

        var centerY = contentTop + contentHeight / 2;

        var clientX = pad;
        var entryX = clientX + clientW + 56;
        var exitX = entryX + cardW + laneGap;
        var internetX = width - pad - internetW;

        var entryRect = new Rect(entryX, centerY - cardHeight / 2, cardW, cardHeight);
        var exitRect = new Rect(exitX, centerY - cardHeight / 2, cardW, cardHeight);
        var clientRect = new Rect(clientX, centerY - 36, clientW, 72);
        var internetRect = new Rect(internetX, centerY - 36, internetW, 72);

        // ---- магистрали ----
        DrawTrunk(dc, new Point(clientRect.Right, clientRect.Top + 36), new Point(entryRect.Left, entryRect.Top + cardHeight / 2), model.Entry.Health);
        DrawTrunk(dc, new Point(exitRect.Right, exitRect.Top + cardHeight / 2), new Point(internetRect.Left, internetRect.Top + 36), model.Exit.Health);

        // ---- полосы протоколов ----
        var laneTop = centerY - lanesHeight / 2 + 8;
        for (var i = 0; i < model.Lanes.Count; i++)
        {
            var lane = model.Lanes[i];
            var rect = new Rect(entryRect.Right + 12, laneTop + i * rowH, exitRect.Left - entryRect.Right - 24, 58);
            if (rect.Width < 60) continue;
            DrawLane(dc, lane, rect);
            _hits.Add((rect, lane.ServiceId, false));
        }

        if (model.Lanes.Count == 0)
        {
            var rect = new Rect(entryRect.Right + 12, laneTop, Math.Max(exitRect.Left - entryRect.Right - 24, 80), 58);
            DrawEmptyLane(dc, rect);
        }

        // ---- узлы ----
        DrawClient(dc, model, clientRect);
        DrawInternet(dc, model, internetRect);
        DrawNodeCard(dc, model.Entry, entryRect, "ВХОД");
        DrawNodeCard(dc, model.Exit, exitRect, "ВЫХОД");

        _hits.Add((entryRect, model.Entry.Id, true));
        _hits.Add((exitRect, model.Exit.Id, true));

        DrawLegend(dc, model, height);
    }

    private void DrawHeader(DrawingContext dc, TopologyModel model, double width)
    {
        Text(dc, model.Title, 22, 16, 20, TextBrush, FontWeights.SemiBold);
        Text(dc, model.Subtitle, 22, 44, 12, MutedBrush);

        var stamp = $"обновлено {model.UpdatedAt:HH:mm:ss}";
        var formatted = MakeText(stamp, 12, MutedBrush);
        dc.DrawText(formatted, new Point(width - 22 - formatted.Width, 20));
    }

    private void DrawClient(DrawingContext dc, TopologyModel model, Rect rect)
    {
        dc.DrawRoundedRectangle(CardBrushAlt, new Pen(EdgeBrush, 1), rect, 12, 12);
        CenterText(dc, model.ClientLabel, rect, 14, TextBrush, FontWeights.SemiBold, -8);
        CenterText(dc, "браузер / Telegram", rect, 11, MutedBrush, FontWeights.Normal, 10);
    }

    private void DrawInternet(DrawingContext dc, TopologyModel model, Rect rect)
    {
        dc.DrawRoundedRectangle(CardBrushAlt, new Pen(EdgeBrush, 1), rect, 12, 12);
        CenterText(dc, model.InternetLabel, rect, 14, TextBrush, FontWeights.SemiBold, -8);
        CenterText(dc, "выход в сеть", rect, 11, MutedBrush, FontWeights.Normal, 10);
    }

    private void DrawNodeCard(DrawingContext dc, NodeCardModel node, Rect rect, string role)
    {
        var hovered = _hovered == node.Id;
        var selected = SelectedNodeId == node.Id;
        var healthBrush = HealthBrush(node.Health);

        // выбранный узел подсвечиваем акцентом, наведение — просто светлее фон
        var border = selected ? MapBrush("AccentBrush") : healthBrush;
        var thickness = selected ? 2.4 : hovered ? 2 : 1.4;

        dc.DrawRoundedRectangle(selected ? HoverBrush : CardBrush, new Pen(border, thickness), rect, 14, 14);

        // цветовая метка здоровья слева
        dc.DrawRoundedRectangle(healthBrush, null, new Rect(rect.X + 12, rect.Y + 16, 4, rect.Height - 32), 2, 2);

        Text(dc, node.Title, rect.X + 26, rect.Y + 14, 17, TextBrush, FontWeights.SemiBold, rect.Width - 46);
        Text(dc, role, rect.X + 26, rect.Y + 38, 10.5, DimBrush, FontWeights.SemiBold);
        Text(dc, node.Address.Length > 0 ? node.Address : "адрес не задан", rect.X + 26, rect.Y + 54, 13, MutedBrush, FontWeights.Normal, rect.Width - 46);

        var statusText = node.Health switch
        {
            HealthState.Online => "онлайн" + (node.Latency.Length > 0 ? $" · {node.Latency}" : ""),
            HealthState.Degraded => "частично",
            HealthState.Offline => "офлайн",
            _ => "нет данных"
        };

        dc.DrawEllipse(healthBrush, null, new Point(rect.X + 32, rect.Y + 82), 4.5, 4.5);
        Text(dc, statusText, rect.X + 44, rect.Y + 74, 12, healthBrush, FontWeights.SemiBold);
        Text(dc, node.HealthDetail, rect.X + 44, rect.Y + 92, 10.5, DimBrush, FontWeights.Normal, rect.Width - 58);

        var chipY = rect.Y + 112;
        foreach (var chip in node.Chips.Take(6))
        {
            if (chipY + 16 > rect.Bottom - 8) break;
            Text(dc, "• " + chip, rect.X + 26, chipY, 11, MutedBrush, FontWeights.Normal, rect.Width - 42);
            chipY += 17;
        }
    }

    private void DrawLane(DrawingContext dc, LaneModel lane, Rect rect)
    {
        var accent = LaneBrush(lane.ColorHex);
        var status = HealthBrush(lane.Health);
        var selected = _hovered == lane.ServiceId || SelectedServiceId == lane.ServiceId;
        var dim = !lane.Enabled;

        var fill = selected ? HoverBrush : CardBrushAlt;
        var border = dim ? DimBrush : accent;

        var pen = lane.Transport == "UDP"
            ? new Pen(border, selected ? 2 : 1.2) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) }
            : new Pen(border, selected ? 2 : 1.2);

        dc.DrawRoundedRectangle(fill, pen, rect, 10, 10);

        // акцентная полоса протокола
        dc.DrawRoundedRectangle(dim ? DimBrush : accent, null, new Rect(rect.X, rect.Y + 8, 4, rect.Height - 16), 2, 2);

        const double left = 14;
        const double right = 14;
        var contentWidth = rect.Width - left - right;

        // строка 1: протокол слева, тип хопа справа (рисуем, только если помещается)
        var hopText = MakeText(lane.HopKind, 9.5, DimBrush);
        var hopFits = hopText.Width + 24 < contentWidth * 0.6;
        var titleWidth = hopFits ? contentWidth - hopText.Width - 12 : contentWidth;

        Text(dc, lane.Protocol, rect.X + left, rect.Y + 4, 12.5,
            dim ? DimBrush : TextBrush, FontWeights.SemiBold, titleWidth);

        if (hopFits)
        {
            dc.DrawText(hopText, new Point(rect.Right - right - hopText.Width, rect.Y + 7));
        }

        // строка 2: порты
        Text(dc, lane.Ports, rect.X + left, rect.Y + 23, 10.5, MutedBrush, FontWeights.Normal, contentWidth);

        // строка 3 (левый низ): индикатор и состояние
        var statusText = lane.Enabled ? lane.Status : "выключен";
        var statusBrush = dim ? DimBrush : status;
        var baseline = rect.Bottom - 15;

        dc.DrawEllipse(statusBrush, null, new Point(rect.X + left + 4, baseline + 6), 4, 4);
        Text(dc, statusText, rect.X + left + 14, baseline, 10.5, statusBrush, FontWeights.SemiBold, contentWidth - 14);
    }

    private void DrawEmptyLane(DrawingContext dc, Rect rect)
    {
        var pen = new Pen(DimBrush, 1.2) { DashStyle = new DashStyle(new double[] { 5, 4 }, 0) };
        dc.DrawRoundedRectangle(null, pen, rect, 10, 10);
        var text = MakeText("протоколы не добавлены — нажмите «Добавить протокол»", 12, DimBrush);
        dc.DrawText(text, new Point(rect.X + Math.Max(12, (rect.Width - text.Width) / 2), rect.Y + 12));
    }

    private void DrawTrunk(DrawingContext dc, Point from, Point to, HealthState state)
    {
        var brush = HealthBrush(state);
        var pen = new Pen(new SolidColorBrush(((SolidColorBrush)brush).Color) { Opacity = 0.55 }, 2.4)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();

        var midX = (from.X + to.X) / 2;
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(from, false, false);
            ctx.BezierTo(new Point(midX, from.Y), new Point(midX, to.Y), to, true, false);
        }

        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private void DrawLegend(DrawingContext dc, TopologyModel model, double height)
    {
        var y = height - 30;
        var x = 22.0;

        var legend = new (string Text, HealthState State)[]
        {
            ("доступен", HealthState.Online),
            ("недоступен", HealthState.Offline),
            ("нет данных", HealthState.Unknown)
        };

        foreach (var (text, state) in legend)
        {
            dc.DrawEllipse(HealthBrush(state), null, new Point(x + 4, y + 7), 4, 4);
            Text(dc, text, x + 14, y, 11, MutedBrush);
            x += 14 + MakeText(text, 11, MutedBrush).Width + 22;
        }

        var udp = MakeText("пунктир — UDP-хоп через nftables", 11, DimBrush);
        dc.DrawText(udp, new Point(Math.Max(x, ActualWidth - 22 - udp.Width), y));
    }

    private void Text(DrawingContext dc, string text, double x, double y, double size, Brush brush,
        FontWeight? weight = null, double? maxWidth = null)
    {
        dc.DrawText(MakeText(text, size, brush, weight, maxWidth), new Point(x, y));
    }

    private void CenterText(DrawingContext dc, string text, Rect rect, double size, Brush brush, FontWeight weight, double offsetY)
    {
        var formatted = MakeText(text, size, brush, weight, rect.Width - 16);
        dc.DrawText(formatted, new Point(rect.X + (rect.Width - formatted.Width) / 2, rect.Y + rect.Height / 2 + offsetY - size / 2));
    }

    private FormattedText MakeText(string text, double size, Brush brush, FontWeight? weight = null, double? maxWidth = null)
    {
        var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight ?? FontWeights.Normal, FontStretches.Normal);
        return new FormattedText(text ?? "", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, size, brush, _dpi)
        {
            // MaxTextWidth = Infinity недопустим для TextFormatter — всегда задаём конечную ширину.
            MaxTextWidth = maxWidth is > 8 ? maxWidth.Value : 100_000,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis
        };
    }

    /// <summary>Цвет полосы берётся из акцента протокола (данные), а не из темы.</summary>
    private Brush LaneBrush(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return UnknownBrush;
        if (_laneBrushes.TryGetValue(hex, out var cached)) return cached;

        Brush brush;
        try
        {
            var created = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
            created.Freeze();
            brush = created;
        }
        catch
        {
            brush = UnknownBrush;
        }

        _laneBrushes[hex] = brush;
        return brush;
    }

    private static Brush HealthBrush(HealthState state) => state switch
    {
        HealthState.Online => OnlineBrush,
        HealthState.Degraded => DegradedBrush,
        HealthState.Offline => OfflineBrush,
        _ => UnknownBrush
    };


    // ---- взаимодействие ----

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(position));

        var newHover = hit.Rect.IsEmpty ? (Guid?)null : hit.Id;
        if (newHover != _hovered)
        {
            _hovered = newHover;
            InvalidateVisual();
        }

        if (newHover is null)
        {
            ToolTip = null;
            Cursor = Cursors.Arrow;
            return;
        }

        Cursor = Cursors.Hand;

        if (hit.IsNode)
        {
            var node = Model is null ? null : (hit.Id == Model.Entry.Id ? Model.Entry : Model.Exit);
            ToolTip = node is null ? null : $"{node.Title} · {node.Role}\n{node.Address}\n{node.HealthDetail}";
        }
        else
        {
            var lane = Model?.Lanes.FirstOrDefault(l => l.ServiceId == hit.Id);
            ToolTip = lane?.Tooltip;
        }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hovered is null) return;
        _hovered = null;
        ToolTip = null;
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        var position = e.GetPosition(this);
        var hit = _hits.FirstOrDefault(h => h.Rect.Contains(position));
        if (hit.Rect.IsEmpty) return;

        if (hit.IsNode) NodeActivated?.Invoke(this, hit.Id);
        else ServiceActivated?.Invoke(this, hit.Id);
    }
}
