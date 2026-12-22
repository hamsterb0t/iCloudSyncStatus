<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/hero-en-dark.png">
    <img src="docs/images/hero-en-light.png" alt="iCloud Sync Status on Windows and macOS" width="900">
  </picture>
</p>

<p align="center">
  <a href="https://github.com/hamsterb0t/iCloudSyncStatus/releases/latest"><img src="https://img.shields.io/github/v/release/hamsterb0t/iCloudSyncStatus?style=flat-square&color=2f7bf6" alt="Latest release"></a>
  <a href="https://github.com/hamsterb0t/iCloudSyncStatus/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/hamsterb0t/iCloudSyncStatus/build.yml?branch=main&style=flat-square" alt="Build"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4?style=flat-square" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/macOS-13%2B-555?style=flat-square" alt="macOS 13 or later">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-3aa675?style=flat-square" alt="MIT license"></a>
</p>

<p align="center"><b>English</b> · <a href="README.ko.md">한국어</a></p>

iCloud Drive tells you very little about what it is doing. This small app sits in the Windows tray or the Mac menu bar and shows it: what is moving, how fast, what is stuck, and what you can do about it.

## Download

| | File | Needs |
|---|---|---|
| **Windows** | [`iCloudSyncStatus.exe`](https://github.com/hamsterb0t/iCloudSyncStatus/releases/latest) | Windows 10 or 11 with [iCloud for Windows](https://apps.microsoft.com/detail/9pktq5699m62). No installer: keep the file anywhere and run it. |
| **Mac** | [`iCloudSyncStatus-mac.zip`](https://github.com/hamsterb0t/iCloudSyncStatus/releases/latest) | macOS 13 or later, Apple silicon or Intel. Unzip and move the app to Applications. |

The app is not signed with a paid certificate, so the first start needs one extra step.

- **Windows:** if SmartScreen appears, choose *More info*, then *Run anyway*.
- **Mac:** open the app once, then go to *System Settings › Privacy & Security* and choose *Open Anyway*. When macOS asks for access to iCloud Drive, allow it.

## What it does

**Shows the real state.** Up to date, syncing, stalled or failing, as an icon you can read at a glance. A file that has waited too long (30 minutes, more for large files) is reported, not hidden.

**Shows progress and speed.** How much is left, how fast it goes and how long it will take. [How exact this is](#speed-what-can-be-measured) depends on what iCloud reveals on each system.

**Finds and repairs problems.** On Windows it reads iCloud's own logs and explains each error: a folder deleted on the server, a path that is too long, a file iCloud removed. *Fix all* shows its plan first and makes a backup before it touches anything.

**Repairs split file names.** Names written on a Mac can reach Windows as `ㅎㅏㄴㄱㅡㄹ` instead of `한글`, for example in a message, a ZIP file or on a USB drive. iCloud for Windows cannot upload such files. The app joins the names again, [without risking your sync](#split-file-names).

**Fits in.** Light and dark mode, search, notifications, keyboard and high-DPI support, and ten languages: English, 한국어, 日本語, 简体中文, 繁體中文, Español, Français, Deutsch, Português (Brasil) and Italiano.

### Windows

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/windows-en-dark.png">
  <img src="docs/images/windows-en-light.png" alt="Activity, pending transfers and problems on Windows">
</picture>

### Mac

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/mac-en-dark.png">
  <img src="docs/images/mac-en-light.png" alt="Activity, pending transfers and split file names on a Mac">
</picture>

## Speed: what can be measured

| | Windows | Mac |
|---|---|---|
| Download, per file | Percentage while iCloud writes the file. It often hands over a file in one piece, and then there is nothing in between | Only the start and the end, as far as macOS 27 reports it |
| Download, total | Speed of the data that has arrived | Network speed |
| Upload, per file | Not available. iCloud for Windows does not report it, so the app shows the **average** of finished uploads | Percentage and speed |
| Network speed | Whole PC | Whole Mac |

The app labels averages and whole-computer figures as such. It never shows a guess as a measured value.

## Split file names

macOS often stores `한` as three separate letters (`ㅎ` `ㅏ` `ㄴ`) and `é` as `e` plus an accent. Both forms are valid, but Windows shows the pieces. The app repairs names in iCloud Drive, either when you ask or automatically, and in any other folder you choose, such as a USB drive or an unpacked archive.

A repair must never cause a sync conflict, so the app follows strict rules:

- Only the name changes, in a single step. The contents are never opened or rewritten.
- A file waits until iCloud has finished with it. Files that are open (Windows) or were just saved wait too.
- iCloud for Windows cannot upload a file whose name is split: it keeps retrying and never says so. Once such a file has been still for a minute, the app repairs the name, and the upload starts.
- Such a folder is replaced by a new one with the joined name, and its contents move over one by one. If a folder with that name exists already, the app does not merge the two. You decide.
- One name at a time. If iCloud does not confirm a rename, the app stops and tries again later.
- An existing file is never overwritten. If the repaired name is taken, you decide.
- On a Mac, up to 500 names are repaired per run.
- If another device brings the split name back twice, the app leaves it alone and tells you.
- App packages, such as `.pages`, and hidden folders are not opened.
- Every repair is recorded, and the last run can be undone.

Automatic repair is off until you turn it on.

On a Mac split names are normal, and you can leave them alone if you only sync: iCloud for Windows (tested with version 15.11) creates files from a Mac with joined names. Repair the ones that you send by mail, in a ZIP file or on a USB drive.

## Privacy

The app has no account, no analytics and no update check, and it sends nothing over the network. It reads file names and sync states on your computer. Its data stays in `%LOCALAPPDATA%\iCloudSyncStatus` on Windows and `~/Library/Application Support/iCloudSyncStatus` on a Mac.

## Good to know

- iCloud offers no way for other apps to pause syncing, so there is no pause button.
- On Windows the app starts with the system after its first run. You can turn this off in the settings.
- *Upload again* and log-based error details are available only on Windows, because macOS manages uploads itself.
- On a Mac, the app covers iCloud Drive and, when they are kept in iCloud, Desktop and Documents. It does not cover the private folders of other apps.

## Build it yourself

**Windows.** Nothing to install: the compiler is part of Windows.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File windows\build.ps1 -Test
```

**Mac.** Needs the Xcode command line tools for the app, and Xcode for the tests.

```bash
macos/build.sh
swift test --package-path macos
```

The result is in `dist/`. The Windows tests register a temporary folder with Windows as a real cloud folder, so they check actual sync states rather than simulated ones.

| Folder | Contents |
|---|---|
| `windows/` | C# app and tests |
| `macos/` | Swift app and tests |
| `locales/` | Texts for both apps, one JSON file per language |

To improve a translation, edit its file in `locales/`. The tests check that nothing is missing.

## License

[MIT](LICENSE). This is an unofficial tool. It is not affiliated with or endorsed by Apple. iCloud, macOS and Mac are trademarks of Apple Inc.
