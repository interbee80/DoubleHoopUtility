namespace DoubleHop.Core.Ssh;

/// <summary>Человекочитаемые подсказки к типичным ошибкам SSH-транспорта.</summary>
public static class SshErrorHints
{
    public static string? Explain(string? output)
    {
        if (string.IsNullOrWhiteSpace(output)) return null;

        var text = output.ToLowerInvariant();

        if (text.Contains("configured password was not accepted") ||
            text.Contains("permission denied (publickey") ||
            text.Contains("permission denied (password") ||
            (text.Contains("access denied") && (text.Contains("plink") || text.Contains("keyboard-interactive"))))
        {
            return "Пароль или ключ не приняты узлом. Проверьте пароль в свойствах узла " +
                   "или нажмите «Установить ключ» — вход по ключу надёжнее и не зависит от пароля.";
        }

        if (text.Contains("pull access denied") || text.Contains("repository does not exist"))
        {
            return "Docker-образ недоступен: проверьте поле «Docker-образ» в настройках сервиса " +
                   "или нажмите «Перегенерировать», чтобы вернуть значение по умолчанию.";
        }

        if (text.Contains("tofu не пройден") || text.Contains("не удалось получить host key"))
        {
            return "Не удалось получить host key узла, поэтому подключение отклонено. " +
                   "Повторите «Проверить SSH»: отпечаток запрашивается несколькими способами " +
                   "(ssh-keyscan, рукопожатие ssh, диагностика plink). Если узел новый и вы ему " +
                   "доверяете, включите «Разрешить неизвестный host key».";
        }

        if (text.Contains("host key not in manually configured list") ||
            text.Contains("host key verification failed"))
        {
            return "Отпечаток host key не совпадает с сохранённым. Очистите поле «HOST KEY (SHA256)» " +
                   "в свойствах узла и повторите — отпечаток будет получен заново.";
        }

        if (text.Contains("connection refused"))
            return "SSH-порт закрыт: проверьте адрес, порт и фаервол на узле.";

        if (text.Contains("timed out") || text.Contains("timeout"))
            return "Узел не отвечает по SSH: проверьте доступность адреса и порта.";

        if (text.Contains("plink") && text.Contains("не найден"))
            return "Не найден plink.exe (PuTTY): вход по паролю невозможен. Установите PuTTY или перейдите на ключ.";

        if (text.Contains("no such file") && text.Contains("key"))
            return "Не найден файл приватного ключа. Нажмите «Установить ключ», чтобы создать и установить его заново.";

        return null;
    }
}
