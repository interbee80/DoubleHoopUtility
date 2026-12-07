using DoubleHop.Core.Models;

namespace DoubleHop.App.Controls;

/// <summary>Снимок топологии для отрисовки карты.</summary>
public sealed class TopologyModel
{
    public string Title { get; set; } = "DOUBLE_HOP";
    public string Subtitle { get; set; } = "";
    public string ClientLabel { get; set; } = "Клиент";
    public string InternetLabel { get; set; } = "Интернет";
    public NodeCardModel Entry { get; set; } = new();
    public NodeCardModel Exit { get; set; } = new();
    public List<LaneModel> Lanes { get; set; } = new();
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
}

public sealed class NodeCardModel
{
    public Guid Id { get; set; }
    public string Title { get; set; } = "";
    public string Role { get; set; } = "";
    public string Address { get; set; } = "";
    public HealthState Health { get; set; } = HealthState.Unknown;
    public string HealthDetail { get; set; } = "";
    public string Latency { get; set; } = "";
    public List<string> Chips { get; set; } = new();
}

public sealed class LaneModel
{
    public Guid ServiceId { get; set; }
    public string Protocol { get; set; } = "";
    public string Transport { get; set; } = "";
    /// <summary>Акцент протокола (данные). Пусто — карта возьмёт цвет из темы.</summary>
    public string ColorHex { get; set; } = "";
    public HealthState Health { get; set; } = HealthState.Unknown;
    public bool Enabled { get; set; } = true;
    public string Ports { get; set; } = "";
    public string Status { get; set; } = "";
    public string HopKind { get; set; } = "";
    public List<string> Characteristics { get; set; } = new();

    public string Tooltip
    {
        get
        {
            var lines = new List<string>
            {
                $"{Protocol} ({Transport})",
                Enabled ? Ports : "сервис выключен",
                $"хоп: {HopKind}",
                $"состояние: {Status}"
            };
            lines.AddRange(Characteristics.Select(c => "• " + c));
            return string.Join("\n", lines);
        }
    }
}
