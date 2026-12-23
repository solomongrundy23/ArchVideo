# ArchVideo

Видеоплеер для Windows на **WinUI 3**, построенный на архитектуре [ArchPlayer](../ArchPlayer) и движке **libVLC** — том же ядре, что использует VLC media player.

![WinUI 3](https://img.shields.io/badge/WinUI-3-blue) ![.NET](https://img.shields.io/badge/.NET-8-purple) ![libVLC](https://img.shields.io/badge/engine-libVLC-orange)

## Что реализовано

| Блок | Возможности |
|---|---|
| **Воспроизведение** | Play / Pause / Stop, следующий / предыдущий файл, перемотка, громкость, mute, скорость 0.25×–2×, повтор, перемешивание |
| **Форматы** | Все популярные контейнеры и кодеки силами libVLC: MP4, MKV, AVI, MOV, WMV, WebM, FLV, TS/M2TS, MPEG, OGV, VOB, 3GP, DIVX, ASF, RM и др.; видео H.264/AVC, H.265/HEVC, VP8, VP9, AV1, MPEG-1/2/4, VC-1, WMV3, Theora, MJPEG; аудио AAC, MP3, AC-3, E-AC-3, TrueHD, DTS/DTS-HD, Opus, Vorbis, FLAC, ALAC, PCM, WMA; субтитры SRT, ASS/SSA, VobSub и встроенные |
| **HDR** | HDR10, HLG, Dolby Vision: libVLC декодирует HDR и тонально отображает (tone mapping) в SDR для 8-битного swapchain WinUI. Тональное отображение включается/выключается в меню «Ещё» |
| **Dolby Atmos** | Bitstream-passthrough (SPDIF/HDMI) через WASAPI: DD+/E-AC-3 (JOC) и TrueHD с Atmos-метаданными передаются на AVR/саундбар без пересчёта. Включается в меню «Ещё» → «Dolby Atmos / passthrough (HDMI)» |
| **Дорожки** | Выбор аудиодорожки, субтитров (включая «выкл»), видеодорожки; подключение внешних файлов субтитров (`.srt`, `.ass`, `.ssa`, `.sub`, `.vtt`) |
| **Изображение** | Соотношение сторон (по умолчанию / 16:9 / 4:3 / 21:9 / 1:1), полноэкранный режим (`F` / `F11`), снимок кадра в PNG в `Изображения\ArchVideo` |
| **Информация** | Панель с контейнером и описанием всех дорожек: кодек (FourCC → понятное имя), разрешение, FPS, битрейт, каналы, частота, язык |
| **Плейлист** | Боковая панель со списком, добавление файлов и папок (рекурсивно), drag & drop в окно, удаление/очистка, автопереход, сохранение между запусками |
| **Удобство** | Автоскрытие панели управления при воспроизведении, запоминание последнего файла и позиции, открытие файла аргументом командной строки, сохранение настроек в `%LOCALAPPDATA%\ArchVideo\settings.json` |
| **Интерфейс** | Mica-фон, тёмная тема, кастомный title bar, компактная панель управления поверх видео (WinUI `SwapChainPanel` позволяет накладывать XAML поверх кадра) |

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
# → dist\ArchVideo-Setup-1.0.0.exe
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

- WinUI `VideoView` из LibVLCSharp использует 8-битный BGRA-swapchain, поэтому HDR-контент воспроизводится с tone mapping в SDR; вывод 10-битного HDR10 на HDR-дисплей требует собственного D3D11-swapchain (в планах).
- Dolby Atmos passthrough работает при подключении по HDMI к ресиверу/саундбару с поддержкой Atmos и включённой опции «Dolby Atmos / passthrough»; при выводе на обычные динамики звук декодируется в PCM (с сохранением DD+/TrueHD).
- Нет встроенного эквалайзера/аудиофильтров и потокового воспроизведения по URL (архитектура позволяет добавить поверх `PlaybackEngine`).
