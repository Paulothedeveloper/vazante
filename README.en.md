# Vazante

[Português](README.md) | [Privacy](PRIVACY.md) | [Changelog](CHANGELOG.md) | [License](LICENSE)

Windows utility (WPF, .NET 8) to see and free disk space, in Brazilian Portuguese, English, Spanish, French and German.

![Vazante overview](docs/screenshots/visao-geral.png)

## What it does

- Overview: contiguous block map of a drive by category (with waterline texture for free space), capacity bar, and a horizontal bottom dock showing what can be freed.
- **New 4.0 Branding (*Drive Array*) + Settings & 5 official themes** (*Cobalt Obsidian*, *Technical Light*, *Emerald Ocean*, *Editorial Paper*, *Graphite Slate*, all WCAG AA verified), new stacked multi-HDD geometric logo (`vazante.ico` 16–256 px + `splash.png`), language, default icon size, hidden files toggle, Recycle Bin confirmation, and on-demand updates (`Ctrl+,`).
- Storage & **Windows Explorer-style Folder Picker:** Back, Forward, Up, **Quick access** (Desktop, Downloads, Documents, Pictures, Videos), **This PC** drive list with HDD icons and free space, clickable/editable address bar with **Copy path**, **New folder**, direct files inside folders, and **right-click context menu** (Move, Rename `F2`, Delete to Recycle Bin `Delete`, Open `/select`, Details), **Icons: List / Medium / Large** switcher, sortable **Importance** column, and **Can I delete?** modal.
- **Smart Cleanup + Versions & Stale:** auto-discovers safe junk across 5 categories (**Browsers and sites** including Service Worker CacheStorage, **Apps and software** Electron/Adobe/Spotify/Teams/Office/JetBrains, **Games and GPU**, **System and logs**, and **Dev tools**) with a **File Inspector**, plus the **Versions & stale** tab to detect **duplicate software projects and AI backup copies** (by folder naming or internal `package.json`/`.sln`/`.csproj`/`Cargo.toml` identity), **older duplicate installers**, **stale inactive builds** (`node_modules`, `bin`, `obj`, `target`, `.next`, `.venv`), and **outdated heavy files**, featuring a side-by-side **Compare** modal (highlighting the newer version kept untouched) and reversible quarantine cleanup.
- Organize: moves loose files into subfolders by type in the current language (reusing existing category folders), with undo.
- Programs: shows each app's real icon with **Icons: List / Medium / Large** switcher, install path bar with **Copy path** and **Open folder**, right-click context menu, **Details** modal, filters, official uninstaller, and deep leftover cleanup with Windows/Edge protected-package detection, locking-process handling, and **on-demand UAC elevation** for `Program Files` and `HKLM`.
- Recycle Bin: restores or deletes only the listed items.
- **High-Precision Forensic Recovery (HDD, External SSD, SD Card / USB & `PhysicalDrive`):** grounded in **PhotoRec / TestDisk** and **The Sleuth Kit**, with a **pre-scan format selector** (`All`, `Photos + Videos`, `Photos & RAW`, `Videos`, `Documents`, `JPG`, `Camera RAW`, `MP4/MOV/MTS`), modern **drive cards** (including unpartitioned `\\.\PhysicalDriveN` disks and honest MTP/PTP phone/camera detection), **whole-cluster allocated skipping** (`exFAT`/`FAT32`/`NTFS`), **16 MB double-buffered reading**, **real EXIF dates on RAW photos and `mvhd` atom dates on MP4/MOV/XAVC videos**, **continuous live telemetry** (2-decimal `%`, `KB/MB/GB`, `MB/s`, current sector, elapsed & ETA), **live streaming of discovered files** with active-only category chips, **instant Date Range (`From / To` + include undated), Real Extension, and Min Size filters**, and a **live side preview inspector** — verified with a **100% Precision / 100% Recall / 0% FP / 100% SHA-256 bit-exact** benchmark.
- **Windows-style Performance and Activity:** clean icon-led tables, **Icons: List / Medium / Large** switcher, **right-click context menu**, multi-selection in Performance (`Type`, `PID`, `CPU`, `Memory`), **Live** 3s refresh, **Details** safety verdict modal, actions to **End task / End tree / Set priority / Trim RAM / Open folder**, and an auditable **Activity** log with vector area icons, batch inspection, CSV export, and log clearing.
- **Top-bar Settings (`Ctrl+,`):** moved out of the sidebar navigation rail to the title bar next to Theme and Language. Sortable table headers, live filters, always-visible app version in the sidebar footer, and on-demand **Updates** button (GitHub Releases with SHA-256 verification).

### Screenshots

| Other by type | Cleanup | Recovery |
|---|---|---|
| ![Other by type](docs/screenshots/outros-por-tipo.png) | ![Cleanup](docs/screenshots/limpeza.png) | ![Recovery](docs/screenshots/recuperacao.png) |

## Limits

- Quarantine goes to another internal NTFS drive when one has room (10% headroom, 5 GB minimum), so space returns right away. Without one it stays on the same drive: space is only freed when you delete the batch.
- Cache cleanup leaves folders with a git repository (`.git`) or in use; they are listed under **Skipped**.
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
