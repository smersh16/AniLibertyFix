# AniLibertyFix

Модуль онлайн-источника AniLiberty для Lampac.

- API: `https://api.anilibria.app`
- Namespace: `AniLibertyFix`
- Конфигурационная секция: `AniLibertyFix`
- ID балансера и глобального поиска: `anilibertyfix`

## Интерфейс

Реализует `IModuleLoaded` и `IModuleOnline`. Модуль подключается только для аниме (`args.isanime`).

## Маршрут

| Маршрут | Назначение |
|---|---|
| `/lite/anilibertyfix` | Поиск релизов и получение списка серий |

## Настройки по умолчанию

- `displayindex = 110`
- `stream_access = apk,cors,web`
- `httpversion = 2`

## Файлы

- `AniLibertyFix.csproj`
- `Controller.cs`
- `ModInit.cs`
- `Model.cs`
- `manifest.json`
