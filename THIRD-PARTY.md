# Компоненты и лицензии

Audio Router написан на C# и использует системные API Windows и стандартную библиотеку .NET 10 с Windows Forms. Отдельных сторонних библиотек и устанавливаемых драйверов нет. Автономный архив включает опубликованную Microsoft среду .NET и поставляемые с ней `dotnet-LICENSE.txt` и `dotnet-ThirdPartyNotices.txt`. Исходники WinForms распространяются по лицензии MIT. [Репозиторий WinForms](https://github.com/dotnet/winforms/blob/main/LICENSE.TXT)

Интерфейсные знаки и иконка Audio Router созданы для проекта. Иконки управляемых приложений предоставляет Windows из локальных ресурсов.

## Изученные реализации

Все три запрошенных репозитория были доступны на GitHub во время разработки. Их код, значки и библиотеки не включены в поставку.

- EarTrumpet. Проверена конфигурация WinRT для Windows 11 с разными идентификаторами интерфейсов по версиям Windows. Лицензия включает условия MIT с перечисленными исключениями. [Репозиторий](https://github.com/File-New-Project/EarTrumpet) · [Лицензия](https://github.com/File-New-Project/EarTrumpet/blob/master/LICENSE)
- Rdect/VolumeMixer, в README приведена версия 1.0.0. Изучены индивидуальное назначение и возврат к системному выходу. В списке файлов открытой страницы лицензия не указана. [Репозиторий](https://github.com/Rdect/VolumeMixer)
- TaskbarAudioSwitcher, в README приведена версия 3.7.1. Сверены сигнатуры WinRT ABI, номера слотов, роли и формат SWD-идентификатора. Указана собственная лицензия для личного некоммерческого использования. [Репозиторий](https://github.com/karumommik/TaskbarAudioSwitcher) · [Лицензия](https://github.com/karumommik/TaskbarAudioSwitcher/blob/main/LICENSE)

Для подписки на аудиосессии использовано рекомендованное Microsoft MTA и первоначальное перечисление сессий. Привязка фактического потока берётся из сессии на конкретном выходе. [Уведомления Core Audio](https://learn.microsoft.com/en-us/windows/win32/api/audiopolicy/nf-audiopolicy-iaudiosessionmanager2-registersessionnotification) · [Маршрутизация потоков Windows](https://learn.microsoft.com/en-us/windows/win32/coreaudio/stream-routing)
