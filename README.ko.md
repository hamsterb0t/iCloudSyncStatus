<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/hero-ko-dark.png">
    <img src="docs/images/hero-ko-light.png" alt="Windows와 macOS의 iCloud Sync Status" width="900">
  </picture>
</p>

<p align="center">
  <a href="https://github.com/hamsterb0t/iCloudSyncStatus/releases/latest"><img src="https://img.shields.io/github/v/release/hamsterb0t/iCloudSyncStatus?style=flat-square&color=2f7bf6" alt="최신 버전"></a>
  <a href="https://github.com/hamsterb0t/iCloudSyncStatus/actions/workflows/build.yml"><img src="https://img.shields.io/github/actions/workflow/status/hamsterb0t/iCloudSyncStatus/build.yml?branch=main&style=flat-square" alt="빌드"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078d4?style=flat-square" alt="Windows 10, 11">
  <img src="https://img.shields.io/badge/macOS-13%2B-555?style=flat-square" alt="macOS 13 이상">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-3aa675?style=flat-square" alt="MIT 라이선스"></a>
</p>

<p align="center"><a href="README.md">English</a> · <b>한국어</b></p>

iCloud Drive는 지금 무엇을 하고 있는지 거의 알려 주지 않습니다. 이 작은 앱은 Windows 트레이나 Mac 메뉴 막대에서 무엇이 얼마나 빠르게 전송되는지, 무엇이 멈췄는지, 어떻게 해결할 수 있는지 보여 줍니다.

## 다운로드

| | 파일 | 필요한 환경 |
|---|---|---|
| **Windows** | [`iCloudSyncStatus.exe`](https://github.com/hamsterb0t/iCloudSyncStatus/releases/latest) | Windows 10 또는 11, [Windows용 iCloud](https://apps.microsoft.com/detail/9pktq5699m62). 설치 없이 원하는 곳에 두고 실행합니다. |
| **Mac** | [`iCloudSyncStatus-mac.zip`](https://github.com/hamsterb0t/iCloudSyncStatus/releases/latest) | macOS 13 이상, Apple silicon 또는 Intel. 압축을 풀고 응용 프로그램 폴더로 옮깁니다. |

유료 인증서로 서명하지 않았기 때문에 처음 실행할 때 한 단계가 더 필요합니다.

- **Windows:** SmartScreen 창이 뜨면 *추가 정보*를 누른 뒤 *실행*을 누릅니다.
- **Mac:** 앱을 한 번 연 다음 *시스템 설정 › 개인정보 보호 및 보안*에서 *그래도 열기*를 누릅니다. iCloud Drive 접근 권한을 물으면 허용합니다.

## 주요 기능

**실제 상태를 보여 줍니다.** 최신, 동기화 중, 멈춤, 오류를 아이콘만 보고 알 수 있습니다. 30분(큰 파일은 더 오래) 넘게 올라가지 않은 파일도 숨기지 않고 알려 줍니다.

**진행률과 속도를 보여 줍니다.** 남은 용량, 속도, 예상 시간이 나옵니다. [얼마나 정확한지](#속도-무엇을-측정할-수-있나)는 iCloud가 각 운영체제에서 무엇을 알려 주는지에 따라 다릅니다.

**문제를 찾아 해결합니다.** Windows에서는 iCloud 로그를 읽어 서버에서 삭제된 폴더, 너무 긴 경로, iCloud가 지운 파일 같은 원인을 설명합니다. *모두 고치기*는 계획을 먼저 보여 주고, 파일을 건드리기 전에 백업합니다.

**자모가 분리된 파일명을 고칩니다.** Mac에서 만든 `한글`이 Windows에서 `ㅎㅏㄴㄱㅡㄹ`로 보이는 문제를 [동기화를 위험하게 하지 않고](#자모-분리-복구) 바로잡습니다.

**쓰기 편합니다.** 라이트·다크 모드, 검색, 알림, 키보드와 고해상도 화면을 지원합니다. 한국어, English, 日本語, 简体中文, 繁體中文, Español, Français, Deutsch, Português (Brasil), Italiano의 10개 언어로 쓸 수 있습니다.

### Windows

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/windows-ko-dark.png">
  <img src="docs/images/windows-ko-light.png" alt="Windows의 최근 활동, 대기 중인 전송, 문제 화면">
</picture>

### Mac

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/mac-ko-dark.png">
  <img src="docs/images/mac-ko-light.png" alt="Mac의 최근 활동, 대기 중인 전송, 자모 분리 화면">
</picture>

## 속도: 무엇을 측정할 수 있나

| | Windows | Mac |
|---|---|---|
| 파일별 다운로드 | iCloud가 파일을 쓰는 동안의 진행률. 파일을 한 번에 넘겨줄 때가 많고, 그때는 중간 값이 없습니다 | 시작과 끝만 표시 (macOS 27 기준) |
| 전체 다운로드 | 도착한 데이터로 계산한 속도 | 네트워크 속도 |
| 파일별 업로드 | 측정할 수 없습니다. Windows용 iCloud가 알려 주지 않아서 완료된 업로드의 **평균**을 보여 줍니다 | 진행률과 속도 |
| 네트워크 속도 | PC 전체 | Mac 전체 |

평균값과 컴퓨터 전체 값은 그렇다고 표시합니다. 추정치를 측정값처럼 보여 주지 않습니다.

## 자모 분리 복구

macOS는 `한`을 `ㅎ` `ㅏ` `ㄴ` 세 글자로, `é`를 `e`와 악센트로 나눠 저장할 때가 많습니다. 둘 다 올바른 형식이지만 Windows에서는 조각난 채로 보입니다. 이 앱은 iCloud Drive의 파일명을 직접 누를 때 또는 자동으로 고치고, USB나 압축을 푼 폴더처럼 직접 고른 폴더도 고칩니다.

복구가 동기화 충돌을 일으키면 안 되므로 다음 규칙을 지킵니다.

- 이름만 한 번에 바꿉니다. 파일 내용은 열거나 다시 쓰지 않습니다.
- iCloud가 그 파일의 동기화를 끝낼 때까지 기다립니다. 열려 있는 파일(Windows)과 방금 저장한 파일도 기다립니다.
- Windows용 iCloud는 이름이 분리된 파일을 업로드하지 못하고, 알리지 않은 채 재시도만 되풀이합니다. 이런 파일이 1분 동안 그대로 있으면 앱이 이름을 고치고, 그때부터 업로드가 시작됩니다.
- 이런 폴더는 합쳐진 이름의 새 폴더를 만들어 내용을 하나씩 옮깁니다. 같은 이름의 폴더가 이미 있으면 합치지 않고, 사용자가 정합니다.
- 한 번에 하나씩 바꿉니다. iCloud가 변경을 확인해 주지 않으면 멈추고 나중에 다시 시도합니다.
- 기존 파일을 절대 덮어쓰지 않습니다. 고친 이름이 이미 있으면 사용자가 정합니다.
- Mac에서는 한 번에 최대 500개까지 고칩니다.
- 다른 기기가 분리된 이름을 두 번 되돌려 놓으면 더 건드리지 않고 알려 줍니다.
- `.pages` 같은 앱 패키지의 내부와 숨김 폴더는 건드리지 않습니다.
- 모든 복구를 기록하며, 마지막 복구는 되돌릴 수 있습니다.

자동 복구는 직접 켜기 전까지 꺼져 있습니다.

Mac에서는 분리된 이름이 정상이고, 동기화만 한다면 그대로 둬도 됩니다. Windows용 iCloud(15.11에서 확인)는 Mac에서 온 파일을 합쳐진 이름으로 만듭니다. 메일, ZIP 파일, USB로 보낼 파일만 고치면 됩니다.

## 개인정보

계정, 통계 수집, 업데이트 확인이 없으며 네트워크로 아무것도 보내지 않습니다. 컴퓨터에 있는 파일 이름과 동기화 상태만 읽습니다. 앱 데이터는 Windows에서는 `%LOCALAPPDATA%\iCloudSyncStatus`, Mac에서는 `~/Library/Application Support/iCloudSyncStatus`에만 저장됩니다.

## 알아 두기

- iCloud는 다른 앱이 동기화를 일시 중지할 방법을 제공하지 않습니다. 그래서 일시 중지 버튼이 없습니다.
- Windows에서는 처음 실행한 뒤부터 컴퓨터를 켤 때 함께 시작합니다. 설정에서 끌 수 있습니다.
- *다시 올리기*와 로그 기반 오류 설명은 Windows에서만 됩니다. macOS는 업로드를 직접 관리합니다.
- Mac에서는 iCloud Drive와, iCloud에 보관하는 경우 데스크탑·문서 폴더를 확인합니다. 다른 앱의 전용 폴더는 확인하지 않습니다.

## 직접 빌드하기

**Windows.** 컴파일러가 Windows에 들어 있어 따로 설치할 것이 없습니다.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File windows\build.ps1 -Test
```

**Mac.** 앱을 빌드하려면 Xcode 명령어 라인 도구가, 테스트하려면 Xcode가 필요합니다.

```bash
macos/build.sh
swift test --package-path macos
```

결과물은 `dist/`에 생깁니다. Windows 테스트는 임시 폴더를 실제 클라우드 폴더로 Windows에 등록해서, 흉내 낸 값이 아닌 진짜 동기화 상태로 확인합니다.

| 폴더 | 내용 |
|---|---|
| `windows/` | C# 앱과 테스트 |
| `macos/` | Swift 앱과 테스트 |
| `locales/` | 두 앱이 함께 쓰는 문구, 언어마다 JSON 파일 하나 |

번역을 고치려면 `locales/`의 해당 파일을 수정하면 됩니다. 빠진 문구가 있는지는 테스트가 확인합니다.

## 라이선스

[MIT](LICENSE). 비공식 도구이며 Apple과 제휴하거나 Apple의 승인을 받지 않았습니다. iCloud, macOS, Mac은 Apple Inc.의 상표입니다.
