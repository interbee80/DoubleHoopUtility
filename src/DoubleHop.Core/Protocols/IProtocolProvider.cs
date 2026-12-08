using DoubleHop.Core.Models;

namespace DoubleHop.Core.Protocols;

/// <summary>
/// Провайдер протокола: всё, что нужно знать утилите о конкретном типе сервиса.
/// Чтобы добавить новый протокол — реализуйте этот интерфейс и зарегистрируйте его
/// в <see cref="ProtocolRegistry"/>; UI и генераторы конфигов подхватят автоматически.
/// </summary>
public interface IProtocolProvider
{
    ProtocolDefinition Definition { get; }

    /// <summary>Догенерирует секреты/ключи, если они отсутствуют.</summary>
    void EnsureSecrets(PublishedService service);

    /// <summary>Bash-скрипт установки/переустановки сервиса на узле B (идемпотентный).</summary>
    string BuildServerSetupScript(ProtocolContext context);

    /// <summary>Готовый клиентский профиль/ссылка (может содержать секреты).</summary>
    string BuildClientProfile(ProtocolContext context);

    /// <summary>Bash-команда проверки, что сервис жив (используется в health-check по SSH).</summary>
    string BuildVerificationCommand(ProtocolContext context);

    /// <summary>Человекочитаемые характеристики для карты и панели деталей.</summary>
    IReadOnlyList<string> Characteristics(ProtocolContext context);

    /// <summary>
    /// Фрагмент docker-compose для этого сервиса (с отступом 2 пробела).
    /// null — протокол не разворачивается в Docker.
    /// </summary>
    string? BuildComposeService(ProtocolContext context);

    /// <summary>Готовит хост к контейнерному запуску (модули, каталоги, конфиги). Может быть пустым.</summary>
    string? BuildHostPreparationScript(ProtocolContext context);

    /// <summary>
    /// Дополнительные пробросы «публичный порт на A → порт сервиса на B». Основной проброс
    /// у сервиса один (PublicPort → TargetPort), а этот нужен протоколам, которым мало
    /// одного порта: например, web-proxy держит :80 для ACME-челленджа Let's Encrypt.
    /// </summary>
    IReadOnlyList<PortForward> ExtraPortForwards(ProtocolContext context) => Array.Empty<PortForward>();
}
