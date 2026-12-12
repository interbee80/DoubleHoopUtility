using DoubleHop.Core.Models;

namespace DoubleHop.Core.Ssh;

/// <summary>
/// Пароль для встроенного OpenSSH. ssh.exe на Windows не читает пароль из stdin
/// и не умеет неинтерактивный вход сам по себе, но понимает SSH_ASKPASS: мы кладём
/// во временный файл однострочный скрипт, который печатает пароль, и передаём его
/// переменной окружения <c>SSH_ASKPASS</c> вместе с <c>SSH_ASKPASS_REQUIRE=force</c>.
///
/// Так вход по паролю работает без PuTTY: plink нужен был именно для этого.
/// Файл живёт только на время вызова и удаляется в <see cref="Dispose"/>.
/// Экспозиция та же, что у plink с <c>-pw</c>: на время сеанса пароль лежит в файле
/// во временном каталоге пользователя.
/// </summary>
public sealed class AskPassScript : IDisposable
{
    private readonly string _path;

    private AskPassScript(string path, IReadOnlyDictionary<string, string> environment)
    {
        _path = path;
        Environment = environment;
    }

    /// <summary>Переменные окружения для ssh.exe / scp.exe.</summary>
    public IReadOnlyDictionary<string, string> Environment { get; }

    /// <summary>
    /// Нужен ли askpass этому узлу: пароль есть, а вход выполняется по паролю
    /// (при входе по ключу пароль не подставляем, иначе ssh может уйти в другой метод).
    /// </summary>
    public static bool Needed(VpsNode node) =>
        node.Ssh.AuthMethod == SshAuthMethod.Password && HasPassword(node);

    /// <summary>Создаёт скрипт с паролем узла, иначе null (нечего подставлять).</summary>
    public static AskPassScript? For(VpsNode node)
    {
        if (!Needed(node)) return null;

        string password;

        try
        {
            password = node.Ssh.Password.Reveal();
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrEmpty(password)) return null;

        Directory.CreateDirectory(Path.GetTempPath());

        var path = Path.Combine(Path.GetTempPath(), $"dh-askpass-{Guid.NewGuid():N}.cmd");

        // cmd-скрипт печатает пароль одной строкой; эхо самой команды выключено
        File.WriteAllText(path, "@echo off\r\necho " + password + "\r\n");

        var environment = new Dictionary<string, string>
        {
            ["SSH_ASKPASS"] = path,
            ["SSH_ASKPASS_REQUIRE"] = "force",
            // OpenSSH считает askpass-режим активным только при заданном DISPLAY
            ["DISPLAY"] = "localhost:0"
        };

        return new AskPassScript(path, environment);
    }

    private static bool HasPassword(VpsNode node)
    {
        try
        {
            return !string.IsNullOrEmpty(node.Ssh.Password.Reveal());
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            File.Delete(_path);
        }
        catch
        {
            // временный файл; если не удалился — не повод падать
        }
    }
}
