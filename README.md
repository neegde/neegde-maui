# нигде · мобильный плеер с Rutracker

Мобильный музыкальный плеер, который стримит аудио прямо из торрент-роя. Играет без скачивания, не требует подписок и серверов — только BitTorrent и Rutracker.

Ищи через Rutracker. Стримит через MonoTorrent.

---

## Возможности

**Стриминг без скачивания**  
Треки воспроизводятся прямо из торрент-роя по мере загрузки кусков. Данные проходят через локальный HTTP-сервер — работает перемотка.

**Поиск**  
Поиск по Rutracker с авторизацией через встроенный браузер. Поддержка зеркал.

**Плеер**  
Очередь треков, переключение, управление воспроизведением. Системные media-контролы: уведомление, экран блокировки, наушники.

**Библиотека**  
Лайкай треки — сохраняются локально без аккаунта.

**Android Auto**  
Управление прямо с экрана машины.

---

## Установка

Скачай последний `.apk` со страницы [Releases](../../releases).

На устройстве: **Настройки → Приложения → Специальный доступ → Установка неизвестных приложений** — разреши установку для браузера или файлового менеджера, затем открой APK.

Нужен аккаунт Rutracker.

---

## Обратная связь

Баги и предложения — в [Issues](../../issues) или [Telegram](https://t.me/youthcode).

---

## Для разработчиков

**Стек**

| Слой | Технология |
|------|-----------|
| UI | .NET MAUI 10, XAML |
| Паттерн | MVVM (CommunityToolkit.Mvvm) |
| Торренты | MonoTorrent 3 |
| Парсинг | HtmlAgilityPack |
| Плеер | CommunityToolkit.Maui.MediaElement |
| Хранилище | SQLite |

**Структура проекта**

```
neegde-maui/          — MAUI приложение
  Pages/              — Search, Player, TorrentTracks, Library, Settings
  Services/           — NeegdeAppSession, MediaNowPlayingService, LikedTracksStore
  Controls/           — MiniPlayerView
  Platforms/          — Android, iOS, MacCatalyst, Windows
Neegde.Core/          — торрент-клиент, работа с раздачами, клиент Rutracker
```

**Запуск локально**

Требования: .NET SDK 10, MAUI workload, Android SDK.

```bash
dotnet workload install maui-android

dotnet restore
dotnet build neegde-maui/neegde-maui.csproj -f net10.0-android
```

**Сборка релиза**

```bash
dotnet publish neegde-maui/neegde-maui.csproj -f net10.0-android -c Release
```

APK — в `neegde-maui/bin/Release/net10.0-android/`.

**Версионирование**

Версия задаётся в `neegde-maui/neegde-maui.csproj`:

```xml
<ApplicationDisplayVersion>0.1.0</ApplicationDisplayVersion>  <!-- тег релиза -->
<ApplicationVersion>1</ApplicationVersion>                     <!-- целочисленный build number -->
```

Перед релизом обнови оба поля. CI соберёт APK и опубликует релиз автоматически.

**Возможные ошибки сборки**

| Ошибка | Решение |
|--------|---------|
| `XA5300` | Не найден Android SDK. Установи через Android Studio или задай `ANDROID_SDK_ROOT` |
| `NETSDK1045` | Нужен .NET 10 |
