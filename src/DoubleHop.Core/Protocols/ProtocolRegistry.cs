using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols.Providers;

namespace DoubleHop.Core.Protocols;

/// <summary>
/// Каталог протоколов. Расширение: добавьте класс-провайдер и одну строку в <see cref="Providers"/>.
/// </summary>
public static class ProtocolRegistry
{
    private static readonly List<IProtocolProvider> Registered = new()
    {
        new AmneziaWgProvider(),
        new MtProtoProvider(),
        new Socks5Provider(),
        new VlessRealityProvider()
    };

    public static IReadOnlyList<IProtocolProvider> Providers => Registered;

    public static IReadOnlyList<ProtocolDefinition> Definitions =>
        Registered.Select(p => p.Definition).ToList();

    public static IProtocolProvider? TryGet(string? key) =>
        Registered.FirstOrDefault(p => string.Equals(p.Definition.Key, key, StringComparison.OrdinalIgnoreCase));

    public static IProtocolProvider Get(string key) =>
        TryGet(key) ?? throw new KeyNotFoundException($"Протокол '{key}' не зарегистрирован.");

    public static ProtocolDefinition DefinitionOf(string key) => Get(key).Definition;

    /// <summary>Создаёт сервис с дефолтными портами и сгенерированными секретами.</summary>
    public static PublishedService CreateService(string protocolKey, Guid entryNodeId, Guid exitNodeId)
    {
        var provider = Get(protocolKey);
        var definition = provider.Definition;

        var service = new PublishedService
        {
            ProtocolKey = definition.Key,
            EntryNodeId = entryNodeId,
            ExitNodeId = exitNodeId,
            PublicPort = definition.DefaultPublicPort,
            TargetPort = definition.DefaultTargetPort
        };

        ApplyDefaults(service);
        provider.EnsureSecrets(service);
        return service;
    }

    /// <summary>Заполняет отсутствующие настройки значениями по умолчанию.</summary>
    public static void ApplyDefaults(PublishedService service)
    {
        var provider = TryGet(service.ProtocolKey);
        if (provider is null) return;

        // Миграция: раньше у AmneziaWG по умолчанию был несуществующий образ,
        // и это значение успело сохраниться в проектах.
        if (string.Equals(service.ProtocolKey, "amneziawg", StringComparison.OrdinalIgnoreCase))
        {
            var image = service.Setting("image");
            if (image is "amneziawg/amneziawg:latest" or "amneziawg/amneziawg")
                service.Set("image", DoubleHop.Core.Protocols.Providers.AmneziaWgProvider.DefaultImage);

            // Миграция: в переходной версии флаг docker по умолчанию был "false",
            // и его значение успело записаться в проекты, хотя означало лишь «по умолчанию».
            // Если контейнер назван по шаблону doublehop-<протокол>, это значение по умолчанию —
            // поднимаем его до актуального (Docker), иначе уважаем выбор пользователя.
            var dockerFlag = service.Setting("docker");
            var container = service.Setting("container");
            var isDefaultContainer = string.IsNullOrWhiteSpace(container) ||
                                     container.Equals("doublehop-" + service.ProtocolKey,
                                         StringComparison.OrdinalIgnoreCase);

            if (dockerFlag.Equals("false", StringComparison.OrdinalIgnoreCase) && isDefaultContainer)
            {
                service.Set("docker", "true");
            }
        }

        foreach (var field in provider.Definition.Fields)
        {
            if (!service.Settings.ContainsKey(field.Key) && !string.IsNullOrEmpty(field.DefaultValue))
                service.Settings[field.Key] = field.DefaultValue;
        }
    }

    public static ProtocolContext CreateContext(VpnProject project, PublishedService service)
    {
        var provider = Get(service.ProtocolKey);
        var entry = project.FindNode(service.EntryNodeId) ?? project.Entry
                    ?? throw new InvalidOperationException("В проекте нет входного узла A.");
        var exit = project.FindNode(service.ExitNodeId) ?? project.Exit
                   ?? throw new InvalidOperationException("В проекте нет выходного узла B.");

        return new ProtocolContext
        {
            Project = project,
            Service = service,
            Entry = entry,
            Exit = exit,
            Definition = provider.Definition
        };
    }
}
