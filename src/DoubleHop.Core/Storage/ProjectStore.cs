using System.Text.Json;
using System.Text.Json.Serialization;
using DoubleHop.Core.Models;
using DoubleHop.Core.Protocols;

namespace DoubleHop.Core.Storage;

/// <summary>Хранение проекта в JSON-файле (секреты внутри — DPAPI-блобы).</summary>
public sealed class ProjectStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string FilePath { get; }

    public ProjectStore(string? filePath = null)
    {
        FilePath = filePath ?? Ssh.AppPaths.StateFile;
    }

    public VpnProject Load()
    {
        try
        {
            if (!File.Exists(FilePath))
                return VpnProject.CreateDefault();

            var json = File.ReadAllText(FilePath);
            var project = JsonSerializer.Deserialize<VpnProject>(json, Options) ?? VpnProject.CreateDefault();
            project.EnsureDoubleHopShell();

            // добираем дефолты и миграции настроек протоколов
            foreach (var service in project.Services)
            {
                ProtocolRegistry.ApplyDefaults(service);

                // миграции внутри протокола: старый одиночный клиент AmneziaWG
                // превращается в первого пира интерфейса
                ProtocolRegistry.TryGet(service.ProtocolKey)?.EnsureSecrets(service);
            }

            return project;
        }
        catch (Exception ex)
        {
            var broken = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMddHHmmss");
            try
            {
                File.Copy(FilePath, broken, overwrite: true);
            }
            catch
            {
                // не смогли сохранить копию — не критично
            }

            var project = VpnProject.CreateDefault();
            project.Name = "DOUBLE_HOP (восстановлен после ошибки чтения)";
            project.Nodes[0].Notes = "Файл проекта не читался: " + ex.Message;
            return project;
        }
    }

    public void Save(VpnProject project)
    {
        project.UpdatedAt = DateTimeOffset.Now;
        project.EnsureDoubleHopShell();

        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(project, Options);
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, FilePath, overwrite: true);
    }

    public static string Serialize(VpnProject project) => JsonSerializer.Serialize(project, Options);
}
