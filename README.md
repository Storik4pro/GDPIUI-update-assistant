>Для обновления требуется постоянное подключение к интернету

# Прежде чем начать работу

Рекомендуется выполнять обновление/откат через соответствующие приложения (GoodbyeDPI-UI/CDPIUI). 

Чтобы выполнить обновление из под GoodbyeDPI-UI, загрузите последнюю версию GoodbyeDPI-UI и следуйте подсказкам на странице обновления приложения

Чтобы выполнить откат из под CDPIUI, загрузите последнюю версию CDPIUI и следуйте подсказкам по `cdpiui://Store/Settings/Memory/Rollback`.

# Обновление вручную

## Обновление GoodbyeDPI-UI до CDPIUI

Запустите `UpdateHelperFromGDPIUI.exe` и следуйте шагам мастера. Команда ниже задаёт папку GoodbyeDPI-UI и сохраняет старую версию после обновления.

```bat
.\UpdateHelperFromGDPIUI.exe --goodbyedpi-path "C:\Tools\GoodbyeDPI UI" --no-remove
```

- `--goodbyedpi-path <путь>` — папка GoodbyeDPI-UI или путь к его EXE. Мастер пропустит выбор папки.
- `--source <папка>` — подставляет папку GoodbyeDPI-UI, оставляя возможность изменить её в мастере.
- `--no-remove` — сохраняет GoodbyeDPI-UI после обновления. Флажок удаления будет недоступен.

### Только отладка 

- `--cdpiuipath <файл>` — использует локальный `.msi` или Portable `.zip` после скачивания и проверки пакета релиза.
- `--force-os-unsupported` — имитирует неподдерживаемую версию Windows.
- `--force-framework-missing` — имитирует отсутствие .NET Framework.
- `--force-desktop-runtime-missing` (или `--force-runtime-missing`) — имитирует отсутствие .NET Desktop Runtime.
- `--force-disk-space-insufficient` / `--force-disk-space-unknown` — имитируют нехватку места или невозможность его проверить.
- `--force-requirements-ready` — помечает все системные требования как выполненные.

## Откат к GoodbyeDPI-UI

Запустите `GDPIUI-Rollback.exe` из резервной копии `.old`. Если EXE лежит отдельно, укажите путь к копии или к папке CDPIUI.

```bat
.\GDPIUI-Rollback.exe --backup-path "C:\Tools\CDPI UI\.old"
.\GDPIUI-Rollback.exe --cdpiui-path "C:\Tools\CDPI UI"
```

- `--backup-path <папка>` — путь к резервной копии `.old`.
- `--cdpiui-path <папка>` — путь к папке CDPIUI, внутри которой находится `.old`.

Из `GDPIUI-Rollback.dat` мастер возьмёт способ восстановления и папку назначения. Если такового нет, требуется выбрать вручную.

*Some content may be generated using AI*
