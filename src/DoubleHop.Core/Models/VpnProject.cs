using System.Text.Json.Serialization;

namespace DoubleHop.Core.Models;

/// <summary>Корневой документ проекта утилиты.</summary>
public sealed class VpnProject
{
    public string Name { get; set; } = "DOUBLE_HOP";

    public List<VpsNode> Nodes { get; set; } = new();

    public List<PublishedService> Services { get; set; } = new();

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    [JsonIgnore]
    public VpsNode? Entry => Nodes.FirstOrDefault(n => n.Role == NodeRole.Entry);

    [JsonIgnore]
    public VpsNode? Exit => Nodes.FirstOrDefault(n => n.Role == NodeRole.Exit);

    public VpsNode? FindNode(Guid id) => Nodes.FirstOrDefault(n => n.Id == id);

    public PublishedService? FindService(Guid id) => Services.FirstOrDefault(s => s.Id == id);

    /// <summary>Сервисы, проброшенные через конкретный входной узел.</summary>
    public IEnumerable<PublishedService> ServicesOfEntry(Guid entryId) =>
        Services.Where(s => s.EntryNodeId == entryId);

    /// <summary>Создаёт проект с парой узлов A/B, если узлов ещё нет.</summary>
    public static VpnProject CreateDefault()
    {
        var project = new VpnProject();
        project.EnsureDoubleHopShell();
        return project;
    }

    /// <summary>Гарантирует наличие ровно одного узла A и одного узла B.</summary>
    public void EnsureDoubleHopShell()
    {
        if (Entry is null)
            Nodes.Insert(0, new VpsNode { Name = "A", Role = NodeRole.Entry });

        if (Exit is null)
            Nodes.Add(new VpsNode { Name = "B", Role = NodeRole.Exit });

        var entry = Entry!;
        var exit = Exit!;

        foreach (var service in Services)
        {
            if (service.EntryNodeId == Guid.Empty) service.EntryNodeId = entry.Id;
            if (service.ExitNodeId == Guid.Empty) service.ExitNodeId = exit.Id;
        }
    }
}
