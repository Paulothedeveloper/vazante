# Vazante

[Português](README.md) | [Privacy](PRIVACY.md) | [Changelog](CHANGELOG.md) | [License](LICENSE)

Windows utility (WPF, .NET 8) to see and free disk space, in Brazilian Portuguese, English, Spanish, French and German.

![Vazante overview](docs/screenshots/visao-geral.png)

## What it does

- Overview: contiguous block map of a drive by category (with waterline texture for free space), capacity bar, and a horizontal bottom dock showing what can be freed.
- Dark and Light themes (*Atlas de Marés*) with live title-bar switching (`Schibsted Grotesk` + `IBM Plex Mono` typography).
- Storage: Windows Explorer style navigation (Back, Forward, Up, clickable/editable address bar with **Copy path**, and direct files listed inside folders), **Icons: List / Medium / Large** switcher, largest files with direct reversible quarantine, and "Other" broken down by file type, all featuring folder/extension badges, sortable **Importance** column (`Do not delete`, `Program`, `Review`, `Safe to clean`), importance filter, and **Can I delete?** details modal (exact bytes, timestamps, attributes, executable metadata).
- Cleanup: moves known caches (Temp, CrashDumps, DirectX/NVIDIA/AMD shaders, Chrome, Edge, Brave, Opera/GX, Vivaldi, Firefox, Discord, VS Code, npm, Yarn, pip, and NuGet) to a quarantine on the same drive; restore or permanently delete later.
- Organize: moves loose files into subfolders by type in the current language (reusing existing category folders), with undo.
- Programs: shows each app's real icon with **Icons: List / Medium / Large** switcher, install path bar with **Copy path** and **Open folder**, **Details** modal (install folder, uninstall command, Registry key), filters by uninstaller/size/publisher, official uninstaller, and deep leftover cleanup with reversible quarantine and automatic `.reg` backup.
- Recycle Bin: restores or deletes only the listed items.
- Recovery: read-only forensic engine for **NTFS** (`$ATTRIBUTE_LIST` + TRIM detection), **exFAT**, **FAT32** (LFN), **formatted / `RAW` drives** (post-Quick-Format `$MFT` remnant reconstruction + 4 MB buffered 512-byte sector carving with real EXIF-safe JPEG, 64-bit ISO BMFF MP4/MOV/CR3 up to 8 GB, camera RAW CR2/CR3/NEF/ARW/DNG/HEIC, and live TRIM zero-fill diagnostics) and **Windows Volume Shadow Copies (VSS)**, with state/category filters and safe in-memory preview before writing to another drive.
- Performance and Activity: memory and process manager with app icons, description/publisher, filter tabs (`Apps`, `Heavy`, `System`), **Live** 3s refresh, **Details** safety verdict modal, actions to **End task / End tree / Set priority / Trim RAM / Open folder** (protecting critical Windows processes), and an auditable **Activity** log with impact summary, linked batch inspection, CSV export, and log clearing.
- Sortable table headers, live tab/list filters, quick select-all / clear controls on checkable lists, always-visible app version in the sidebar footer, and on-demand **Updates** button (GitHub Releases with SHA-256 verification).

### Screenshots

| Other by type | Cleanup | Recovery |
|---|---|---|
| ![Other by type](docs/screenshots/outros-por-tipo.png) | ![Cleanup](docs/screenshots/limpeza.png) | ![Recovery](docs/screenshots/recuperacao.png) |

## Limits

- The quarantine is on the same drive: space is only freed when you delete the batch.
- Recovery needs administrator rights, reads NTFS, exFAT, FAT32, formatted/RAW drives and Volume Shadow Copies (VSS) read-only, and writes only to another drive. Quick-formatted SD cards, USB drives and non-TRIM external drives achieve high recovery; full-formatted or TRIM-zeroed SSD blocks cannot be recovered by any software (Vazante alerts immediately when >= 98% of sectors are zeroed).
- The elevated window only does Recovery.
- Each operation can be cancelled between items; what was done stays done.

## Build and test

Requires Windows and the .NET 8 SDK. From the repository root:

```
dotnet build Vazante.sln -warnaserror
tests\Vazante.Tests\bin\Debug\net8.0-windows\Vazante.Tests.exe
tests\Vazante.UiTests\bin\Debug\net8.0-windows\Vazante.UiTests.exe
```

Tests use temporary folders and fake data. To open the app without touching anything real, set `VAZANTE_SANDBOX` to a folder.

## Install

Requires the .NET 8 Desktop Runtime.

```
dotnet publish src\Vazante.App -c Release -o artifacts\publish
artifacts\publish\Vazante.exe --install
```

Per user, no administrator, in `%LOCALAPPDATA%\Programs\Vazante`, with a Start menu shortcut. Add `--silent` to skip the window (also for `--uninstall`). Installing over a newer version is refused, and nothing changes while the app is open (exit code 3). The quarantine is never deleted; app data is removed only if you tick the option when uninstalling.

## Accepted risk: elevation from a user folder

Because the install is per user, the program folder can be changed without administrator rights. Malware already running in your account could swap a DLL and gain privilege when you approve the Windows prompt for Recovery. Vazante warns before elevating from such a folder. If that is not acceptable, copy the program to a folder only administrators can change and run it from there.

## Contact

contato@paulocodex.com. All rights reserved.
