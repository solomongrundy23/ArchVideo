# ArchVideo

Видеоплеер для Windows на **WinUI 3**, построенный на архитектуре [ArchPlayer](../ArchPlayer) и движке **libVLC** — том же ядре, что использует VLC media player.

![WinUI 3](https://img.shields.io/badge/WinUI-3-blue) ![.NET](https://img.shields.io/badge/.NET-8-purple) ![libVLC](https://img.shields.io/badge/engine-libVLC-orange)

## Что реализовано

| Блок | Возможности |
|---|---|
| **Воспроизведение** | Play / Pause / Stop, следующий / предыдущий файл, перемотка, громкость, mute, скорость 0.25×–2×, повтор, перемешивание |
| **Форматы** | Все популярные контейнеры и кодеки силами libVLC: MP4, MKV, AVI, MOV, WMV, WebM, FLV, TS/M2TS, MPEG, OGV, VOB, 3GP, DIVX, ASF, RM и др.; видео H.264/AVC, H.265/HEVC, VP8, VP9, AV1, MPEG-1/2/4, VC-1, WMV3, Theora, MJPEG; аудио AAC, MP3, AC-3, E-AC-3, TrueHD, DTS/DTS-HD, Opus, Vorbis, FLAC, ALAC, PCM, WMA; субтитры SRT, ASS/SSA, VobSub и встроенные |
| **HDR** | HDR10, HLG, Dolby Vision: libVLC декодирует HDR-поток; в меню «Ещё» переключается `tone-mapping` (`auto` / `clipped`). Вывод идёт в 8-битный SDR-swapchain WinUI, поэтому HDR на HDR-дисплей не выводится (см. «Ограничения») |
| **Dolby Atmos** | Bitstream-passthrough (SPDIF/HDMI) через WASAPI: DD+/E-AC-3 (JOC) и TrueHD с Atmos-метаданными передаются на AVR/саундбар без пересчёта. Включается в меню «Ещё» → «Dolby Atmos / passthrough (HDMI)» |
| **Дорожки** | Выбор аудиодорожки, субтитров (включая «выкл»), видеодорожки; подключение внешних файлов субтитров (`.srt`, `.ass`, `.ssa`, `.sub`, `.vtt`) |
| **Изображение** | Соотношение сторон (по умолчанию / 16:9 / 4:3 / 21:9 / 1:1), полноэкранный режим (`F` / `F11`), снимок кадра в PNG в `Изображения\ArchVideo` |
| **Информация** | Панель с контейнером и описанием всех дорожек: кодек (FourCC → понятное имя), разрешение, FPS, битрейт, каналы, частота, язык |
| **Плейлист** | Боковая панель со списком, добавление файлов и папок (рекурсивно), drag & drop в окно, удаление/очистка, автопереход, сохранение между запусками |
| **Удобство** | Автоскрытие панели управления при воспроизведении (возвращается при движении мыши и наведении на элементы), запоминание последнего файла и позиции (с показом кадра на паузе), открытие файла аргументом командной строки, сохранение настроек в `%LOCALAPPDATA%\ArchVideo\settings.json` |
| **Интерфейс** | Mica-фон, тёмная тема, кастомный title bar, компактная панель управления поверх видео (WinUI `SwapChainPanel` позволяет накладывать XAML поверх кадра) |

## Что исправлено в 1.0.1

- **Перемотка** работает мышью (клик и перетаскивание ползунка), клавиатурой (`←`/`→`, `Ctrl+←`/`Ctrl+→`) и с пульта/медиа-клавиш. Запросы перемотки ставятся в очередь и применяются, когда плеер готов, поэтому перемотка на паузе и сразу после загрузки больше не теряется.
- **Загрузка на паузе** (в т. ч. восстановление последней позиции при запуске) показывает кадр в целевой позиции; после перемотки на паузе кадр обновляется.
- **Полноэкранный режим** — настоящий edge-to-edge без белой рамки и с корректным восстановлением позиции/размера окна; кадр на паузе перерисовывается при изменении размера окна и при выходе из полноэкранного режима.
- **Интерфейс** — исправлена раскладка title bar (drag-область и кнопки не перекрываются), панель управления и боковая панель; подсказки и ширины выпадающих списков дорожек/скорости; после Stop показывается чистый чёрный экран вместо последнего кадра, списки дорожек очищаются.
- **Автоскрытие панели управления** — панель появляется при движении мыши над видео и не скрывается, пока курсор над ней.
- **Клавиатура** — фокус ввода захватывается при старте, `Space`/`M`/стрелки/`F` работают сразу после запуска; `M` — mute.

## Как VLC работает с кодеками

VLC разделён на ядро и модули-плагины (`modules/` в исходниках VLC), а `libVLC` — это встраиваемое ядро (лицензия LGPL), поверх которого работает и сам VLC, и этот плеер через .NET-обёртку **LibVLCSharp**.

- **Демультиплексоры** (`modules/demux/`) определяют контейнер (MP4, Matroska, AVI, MPEG-TS, Ogg, FLV…) и разбирают его на дорожки. Большинство форматов идёт через FFmpeg (`libavformat`), часть — собственными модулями VLC.
- **Декодеры** (`modules/codec/`) декодируют видеопотоки через FFmpeg (`libavcodec`) или аппаратно через `avcodec` c D3D11VA/DXVA2, а аудио — через FFmpeg и специализированные модули (DTS, TrueHD/MLP, E-AC-3 и т. д.).
- **Видеовыход** на Windows — `direct3d11`: кадр выводится в D3D11-swapchain. В WinUI-приложении LibVLCSharp создаёт `SwapChainPanel`, передаёт libVLC его нативные указатели (`--winrt-d3dcontext`, `--winrt-swapchain`) и libVLC рисует прямо в него.
- **Аудиовыход** на десктопе — WASAPI (`mmdevice`). Для Dolby Atmos битстрим включается опцией `--spdif` (per-media `:spdif`), тогда DD+/E-AC-3/TrueHD/DTS-HD уходят на HDMI/SPDIF без декодирования в PCM.
- **Субтитры** — модули `text_renderer`/`subsdec` (SRT, ASS/SSA, VobSub и т. д.); внешние файлы подключаются как `MediaSlave` (`MediaSlaveType.Subtitle`).

## Горячие клавиши

| Клавиши | Действие |
|---|---|
| `Space` | Играть / пауза |
| `←` / `→` | Перемотка −5 / +5 секунд |
| `Ctrl+←` / `Ctrl+→` | Перемотка −30 / +30 секунд |
| `↑` / `↓`, `Ctrl+↑` / `Ctrl+↓` | Громкость +5 / −5 |
| `Ctrl+N` / `Ctrl+P` | Следующий / предыдущий файл |
| `Ctrl+M` | Mute |
| `Ctrl+O` / `Ctrl+Shift+O` | Открыть файл / папку |
| `F` / `F11` | Полноэкранный режим |
| `Esc` | Выйти из полноэкранного режима |

## Сборка и запуск

Требования: Windows 10 1809+ / Windows 11, [.NET SDK 8.0+](https://dotnet.microsoft.com/download).

```powershell
cd source\repos\ArchVideo
dotnet build ArchVideo.sln -c Release
.\bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\ArchVideo.exe
```

Сборка **unpackaged** и **self-contained** (`WindowsAppSDKSelfContained`), поэтому установка Windows App Runtime не нужна. Нативные библиотеки libVLC (`libvlc\win-x64`) копируются в выходную папку автоматически из пакета `VideoLAN.LibVLC.Windows`.

Запуск с файлом:

```powershell
.\ArchVideo.exe "C:\Videos\movie.mkv"
```

Установщик (Inno Setup):

```powershell
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" ArchVideo.iss
# → dist\ArchVideo-Setup-1.0.1.exe
```

## Структура

```
ArchVideo.csproj           WinUI 3 / .NET 8, unpackaged, x64
ArchVideo.iss              установщик Inno Setup
App.xaml(.cs)              точка входа, тёмная тема, лог необработанных исключений
MainWindow.xaml(.cs)       окно, плеер, транспорт, дорожки, настройки, fullscreen
MainWindow.Playlist.cs     плейлист, открытие файлов/папок, drag & drop, субтитры
MainWindow.Input.cs        горячие клавиши
Models/VideoItem.cs        элемент плейлиста
Models/AppSettings.cs      настройки
Services/PlaybackEngine.cs обёртка LibVLC: Media → MediaPlayer → VideoView, HDR/Atmos
Services/CodecInfo.cs      FourCC → понятные имена кодеков, описание дорожек
Services/SettingsStore.cs  JSON в LocalAppData
```

## Ограничения

- WinUI `VideoView` из LibVLCSharp использует 8-битный BGRA-swapchain (SDR). HDR-потоки (HDR10, HLG, Dolby Vision) декодируются libVLC, но выводятся в SDR; нативное HDR-выведение требует собственного 10-битного D3D11-swapchain (в планах). Опция `:tone-mapping` в libVLC 3.x поддерживается видеовыходом лишь частично, поэтому корректность tone mapping зависит от конкретного потока и драйвера.
- Dolby Atmos passthrough работает при подключении по HDMI к ресиверу/саундбару с поддержкой Atmos и включённой опции «Dolby Atmos / passthrough»; при выводе на обычные динамики звук декодируется в PCM (с сохранением DD+/TrueHD).
- Нет встроенного эквалайзера/аудиофильтров и потокового воспроизведения по URL (архитектура позволяет добавить поверх `PlaybackEngine`).
