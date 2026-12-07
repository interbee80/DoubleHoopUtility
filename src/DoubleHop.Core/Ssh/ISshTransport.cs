using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>SSH-транспорт: plink/pscp (PuTTY) или OpenSSH (ssh/scp).</summary>
public interface ISshTransport
{
    SshBackend Backend { get; }

    /// <summary>Установлен ли соответствующий CLI в системе.</summary>
    bool IsAvailable { get; }

    Task<SshResult> RunCommandAsync(VpsNode node, string command, TimeSpan? timeout = null, CancellationToken ct = default);

    Task<SshResult> UploadFileAsync(VpsNode node, string localPath, string remotePath, TimeSpan? timeout = null, CancellationToken ct = default);
}
