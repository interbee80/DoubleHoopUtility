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

    private readonly List<(Rect Rect, Guid Id, HitKind Kind)> _hits = new();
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

    public static readonly DependencyProperty SelectedPeerIdProperty = DependencyProperty.Register(
        nameof(SelectedPeerId), typeof(Guid?), typeof(TopologyMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Guid? SelectedPeerId
    {
        get => (Guid?)GetValue(SelectedPeerIdProperty);
        set => SetValue(SelectedPeerIdProperty, value);
    }

    public static readonly DependencyProperty SelectedTunnelIdProperty = DependencyProperty.Register(
        nameof(SelectedTunnelId), typeof(Guid?), typeof(TopologyMap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public Guid? SelectedTunnelId
    {
        get => (Guid?)GetValue(SelectedTunnelIdProperty);
        set => SetValue(SelectedTunnelIdProperty, value);
    }

    public event EventHandler<Guid>? ServiceActivated;
    public event EventHandler<Guid>? NodeActivated;
    public event EventHandler<Guid>? PeerActivated;
    public event EventHandler<Guid>? TunnelActivated;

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

        // Колонки схемы: пиры → протоколы → A → туннели → B → интернет
        const double pad = 22;
        const double gap = 24;

        var usable = width - pad * 2;

        // базовые ширины колонок, которые масштабируются под окно
        double peersW = 118, protocolsW = 186, nodeW = 188, tunnelsW = 168, internetW = 116;
        var baseTotal = peersW + protocolsW + nodeW + tunnelsW + nodeW + internetW + gap * 5;

        if (baseTotal > usable)
        {
            var k = usable / baseTotal;
            peersW *= k; protocolsW *= k; nodeW *= k; tunnelsW *= k; internetW *= k;
        }

        var peersX = pad;
        var protocolsX = peersX + peersW + gap;
        var entryX = protocolsX + protocolsW + gap;
        var tunnelsX = entryX + nodeW + gap;
        var exitX = tunnelsX + tunnelsW + gap;
        var internetX = Math.Min(exitX + nodeW + gap, width - pad - internetW);

        const double rowH = 60;

        var lanes = Math.Max(model.Lanes.Count, 1);
        var peersCount = Math.Max(model.Peers.Count, 1);
        var tunnelsCount = Math.Max(model.Tunnels.Count, 1);

        var rowsHeight = Math.Max(
            Math.Max(lanes * rowH, peersCount * 52),
            tunnelsCount * 62);

        var cardHeight = Math.Max(150, Math.Min(rowsHeight + 24, 320));

        var contentTop = 78.0;
        var contentHeight = Math.Max(rowsHeight, cardHeight);
        var availableHeight = height - contentTop - 54;
        if (contentHeight > availableHeight) contentHeight = Math.Max(availableHeight, 120);

        var centerY = contentTop + contentHeight / 2;

        var peersRect = new Rect(peersX, contentTop + 8, peersW, contentHeight - 16);
        var protocolsRect = new Rect(protocolsX, contentTop + 8, protocolsW, contentHeight - 16);
        var tunnelsRect = new Rect(tunnelsX, contentTop + 8, tunnelsW, contentHeight - 16);

        var entryRect = new Rect(entryX, centerY - cardHeight / 2, nodeW, cardHeight);
        var exitRect = new Rect(exitX, centerY - cardHeight / 2, nodeW, cardHeight);
        var internetRect = new Rect(internetX, centerY - 36, internetW, 72);

        // ---- магистрали между колонками ----
        DrawTrunk(dc, new Point(peersRect.Right, centerY), new Point(protocolsRect.Left, centerY), model.Entry.Health);
        DrawTrunk(dc, new Point(protocolsRect.Right, centerY), new Point(entryRect.Left, centerY), model.Entry.Health);
        DrawTrunk(dc, new Point(entryRect.Right, centerY), new Point(tunnelsRect.Left, centerY), model.Entry.Health);
        DrawTrunk(dc, new Point(tunnelsRect.Right, centerY), new Point(exitRect.Left, centerY), model.Exit.Health);
        DrawTrunk(dc, new Point(exitRect.Right, centerY), new Point(internetRect.Left, internetRect.Top + 36), model.Exit.Health);

        // ---- колонка пиров ----
        DrawColumnTitle(dc, "ПИРЫ", peersRect);
        var peerTop = centerY - (model.Peers.Count * 52) / 2.0;

        for (var i = 0; i < model.Peers.Count; i++)
        {
            var rect = new Rect(peersRect.X, peerTop + i * 52, peersRect.Width, 46);
            DrawPeerCard(dc, model.Peers[i], rect);
        }

        if (model.Peers.Count == 0)
            DrawColumnHint(dc, "пиров нет", peersRect);

        // ---- колонка протоколов ----
        DrawColumnTitle(dc, "ПРОТОКОЛЫ", protocolsRect);
        var laneTop = centerY - (model.Lanes.Count * rowH) / 2.0;

        for (var i = 0; i < model.Lanes.Count; i++)
        {
            var lane = model.Lanes[i];
            var rect = new Rect(protocolsRect.X, laneTop + i * rowH, protocolsRect.Width, 54);
            if (rect.Width < 60) continue;

            DrawLane(dc, lane, rect);
            _hits.Add((rect, lane.ServiceId, HitKind.Service));
        }

        if (model.Lanes.Count == 0)
            DrawColumnHint(dc, "протоколов нет", protocolsRect);

        // ---- колонка туннелей ----
        DrawColumnTitle(dc, "ТУННЕЛИ", tunnelsRect);
        var tunnelTop = centerY - (model.Tunnels.Count * 62) / 2.0;

        for (var i = 0; i < model.Tunnels.Count; i++)
        {
            var rect = new Rect(tunnelsRect.X, tunnelTop + i * 62, tunnelsRect.Width, 56);
            DrawTunnelCard(dc, model.Tunnels[i], rect);
        }

        if (model.Tunnels.Count == 0)
            DrawColumnHint(dc, "туннелей нет", tunnelsRect);

        // ---- узлы и интернет ----
        DrawInternet(dc, model, internetRect);
        DrawNodeCard(dc, model.Entry, entryRect, "ВХОД");
        DrawNodeCard(dc, model.Exit, exitRect, "ВЫХОД");

        _hits.Add((entryRect, model.Entry.Id, HitKind.Node));
        _hits.Add((exitRect, model.Exit.Id, HitKind.Node));

        DrawLegend(dc, model, height);
    }

    private void DrawColumnTitle(DrawingContext dc, string title, Rect column) =>
        Text(dc, title, column.X, column.Y - 16, 9.5, DimBrush, FontWeights.SemiBold, column.Width);

    private void DrawColumnHint(DrawingContext dc, string hint, Rect column) =>
        CenterText(dc, hint, column, 10.5, DimBrush, FontWeights.Normal, 0);

    /// <summary>Карточка пира: имя, адрес в туннеле, индикатор состояния.</summary>
    private void DrawPeerCard(DrawingContext dc, PeerCardModel peer, Rect rect)
    {
        var hovered = _hovered == peer.Id;
        var selected = SelectedPeerId == peer.Id;
        var status = HealthBrush(peer.Health);

        var border = selected ? MapBrush("AccentBrush") : peer.Enabled ? status : DimBrush;
        var thickness = selected ? 2.2 : hovered ? 1.6 : 1.1;

        dc.DrawRoundedRectangle(selected || hovered ? HoverBrush : CardBrushAlt,
            new Pen(border, thickness), rect, 9, 9);

        dc.DrawEllipse(peer.Enabled ? status : DimBrush, null, new Point(rect.X + 12, rect.Y + rect.Height / 2), 3.5, 3.5);

        Text(dc, peer.Name, rect.X + 22, rect.Y + 6, 10.5,
            peer.Enabled ? TextBrush : DimBrush, FontWeights.SemiBold, rect.Width - 30);

        Text(dc, peer.Address, rect.X + 22, rect.Y + 23, 9.5, MutedBrush, FontWeights.Normal, rect.Width - 30);
        _hits.Add((rect, peer.Id, HitKind.Peer));
    }

    /// <summary>Карточка туннеля: имя, интерфейс, подсеть.</summary>
    private void DrawTunnelCard(DrawingContext dc, TunnelCardModel tunnel, Rect rect)
    {
        var hovered = _hovered == tunnel.Id;
        var selected = SelectedTunnelId == tunnel.Id;
        var status = HealthBrush(tunnel.Health);

        // пунктирная рамка — туннель это транспорт, а не узел
        var pen = new Pen(selected ? MapBrush("AccentBrush") : tunnel.Enabled ? status : DimBrush,
            selected ? 2.4 : hovered ? 1.8 : 1.2)
        {
            DashStyle = new DashStyle(new double[] { 5, 3 }, 0)
        };

        dc.DrawRoundedRectangle(selected || hovered ? HoverBrush : CardBrushAlt, pen, rect, 9, 9);

        dc.DrawEllipse(tunnel.Enabled ? status : DimBrush, null, new Point(rect.X + 12, rect.Y + rect.Height / 2), 3.5, 3.5);

        Text(dc, tunnel.Name, rect.X + 22, rect.Y + 5, 10.5,
            tunnel.Enabled ? TextBrush : DimBrush, FontWeights.SemiBold, rect.Width - 30);
        Text(dc, $"{tunnel.Interface} · {tunnel.Subnet}", rect.X + 22, rect.Y + 21, 9,
            MutedBrush, FontWeights.Normal, rect.Width - 30);
        Text(dc, tunnel.Ports, rect.X + 22, rect.Y + 34, 8.5, DimBrush, FontWeights.Normal, rect.Width - 30);

        _hits.Add((rect, tunnel.Id, HitKind.Tunnel));
    }
    private void DrawHeader(DrawingContext dc, TopologyModel model, double width)
    {
        Text(dc, model.Title, 22, 16, 20, TextBrush, FontWeights.SemiBold);
        Text(dc, model.Subtitle, 22, 44, 12, MutedBrush);

        var stamp = $"обновлено {model.UpdatedAt:HH:mm:ss}";
        var formatted = MakeText(stamp, 12, MutedBrush);
        dc.DrawText(formatted, new Point(width - 22 - formatted.Width, 20));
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

        ToolTip = hit.Kind switch
        {
            HitKind.Node => Model is null
                ? null
                : (hit.Id == Model.Entry.Id ? Model.Entry : Model.Exit) is { } node
                    ? $"{node.Title} · {node.Role}\n{node.Address}\n{node.HealthDetail}"
                    : null,
            HitKind.Peer => Model?.Peers.FirstOrDefault(p => p.Id == hit.Id)?.Tooltip,
            HitKind.Tunnel => Model?.Tunnels.FirstOrDefault(t => t.Id == hit.Id)?.Tooltip,
            _ => Model?.Lanes.FirstOrDefault(l => l.ServiceId == hit.Id)?.Tooltip
        };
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

        switch (hit.Kind)
        {
            case HitKind.Node:
                NodeActivated?.Invoke(this, hit.Id);
                break;
            case HitKind.Peer:
                PeerActivated?.Invoke(this, hit.Id);
                break;
            case HitKind.Tunnel:
                TunnelActivated?.Invoke(this, hit.Id);
                break;
            default:
                ServiceActivated?.Invoke(this, hit.Id);
                break;
        }
    }
}

/// <summary>Что именно попало под курсор на карте.</summary>
public enum HitKind
{
    Service = 0,
    Node = 1,
    Peer = 2,
    Tunnel = 3
}