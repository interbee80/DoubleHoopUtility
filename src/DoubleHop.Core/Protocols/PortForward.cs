namespace DoubleHop.Core.Protocols;

/// <summary>
/// Дополнительный проброс порта: клиент приходит на <paramref name="PublicPort"/> узла A,
/// узел A отдаёт трафик на <paramref name="TargetPort"/> сервиса на узле B.
/// Основной проброс у сервиса один (PublicPort → TargetPort), но некоторым протоколам
/// нужен ещё один порт — например, :80 для ACME-челленджа Let's Encrypt у web-proxy.
/// </summary>
public readonly record struct PortForward(int PublicPort, int TargetPort);
