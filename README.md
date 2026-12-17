# MyPlayer

FFmpeg 기반의 Windows용 미디어 플레이어입니다. 동영상, 오디오(mp3), 이미지를 한 프로그램에서 보고 들을 수 있습니다.

- .NET 9 WinForms (x64)
- FFmpeg 7.1 ([FFmpeg.AutoGen](https://github.com/Ruslan-B/FFmpeg.AutoGen))로 디코딩
- Direct3D 11 / Direct2D([Vortice](https://github.com/amerkoleci/Vortice.Windows))로 렌더링
- PerMonitorV2 DPI 대응

## 주요 기능

### 레이아웃

메인 창은 보고 있는 미디어에 맞춰 세 가지 레이아웃으로 바뀝니다. **보기 > 레이아웃**에서 고르거나 `Ctrl+Shift+L`로 차례대로 전환합니다. 메뉴에는 현재 레이아웃이 라디오 표시(●)로 나타납니다.

| 레이아웃 | 화면 구성 |
|---|---|
| 비디오 | 동영상 화면 + 하단 재생 컨트롤 막대 |
| 오디오 | 왼쪽: 앨범 아트와 곡 정보 / 오른쪽: 재생 목록 |
| 이미지 | 왼쪽: 이미지 / 오른쪽: 최근 이미지 목록 (재생 컨트롤 막대는 숨김) |

### 동영상

- 지원 형식: mp4, m4v, mov, mkv, avi, webm, wmv, ts
- GPU 하드웨어 디코딩을 지원합니다(D3D11VA, DXVA2, NVIDIA CUDA/CUVID, Intel QSV). 지원되지 않으면 소프트웨어 디코딩으로 재생합니다. **보기 > 설정**에서 켜고 끕니다.
- 탐색 막대로 원하는 위치로 이동하거나, `←`/`→`로 5초씩 이동합니다.
- 일시정지 중에 `Ctrl+.`(`>`) / `Ctrl+,`(`<`)를 누르면 한 프레임씩 앞뒤로 이동합니다.
  - 화면 왼쪽 위에 프레임 정보가 표시됩니다.
  - 해당 프레임 구간의 소리가 짧게 재생됩니다(스크럽 오디오).
  - 키를 누르고 있으면 계속 이동합니다.
- 프레임 없는 전체 화면(`F`)을 지원합니다. 전체 화면에서 `T`를 누르면 항상 맨 위 고정을 켜고 끕니다.

### 오디오 (mp3)

- 앨범 아트(커버 이미지)와 제목, 아티스트 등의 태그를 표시합니다. CP949로 저장된 한글 태그도 올바르게 읽습니다.
- 오디오 파일을 재생하면 **재생 목록**에 자동으로 추가되고, 목록은 저장됩니다.
  - 각 항목의 체크박스로 선택한 곡만 다음 곡 선정에 사용합니다.
  - **셔플**과 **반복** 옵션이 있습니다.
  - 파일을 목록에 끌어다 놓으면 재생하지 않고 목록에만 추가합니다.
  - 동영상 파일도 목록에 넣을 수 있습니다. 목록에서 재생하면 영상 없이 소리만 재생합니다.
  - 우클릭 메뉴: 재생, 목록에서 제거, 파일도 제거, 모두 선택, 모두 해제
- 하단 컨트롤 막대에서 볼륨을 조절하거나 음소거를 켤 수 있습니다. 볼륨과 음소거 상태는 저장됩니다.

### 이미지

- 지원 형식: jpg, jpeg, png, bmp, gif(애니메이션 포함), tif, tiff
- 연 이미지는 **최근 이미지 목록**에 쌓이고 저장됩니다. 오디오 재생 목록과는 따로 관리됩니다.
  - 파일이 없어진 항목은 목록에서 자동으로 지워집니다.
  - 우클릭 메뉴: 열기, 목록에서 제거, 파일도 제거, Copy as path
- `↑`/`↓`로 목록의 이전/다음 이미지를, `←`/`→`로 같은 폴더의 이전/다음 이미지(이름순)를 봅니다.
- `F`를 누르면 프레임 없는 전체 화면으로 봅니다.

### 목록 항목 삭제

오디오 레이아웃과 이미지 레이아웃의 목록에서 쓸 수 있습니다.

- `Del`: 선택한 항목을 목록에서만 지웁니다. 실제 파일은 그대로 둡니다.
- `Ctrl+Del`(또는 우클릭 > **파일도 제거**): 확인 창을 띄운 뒤 실제 파일을 휴지통으로 보냅니다. 확인 창의 기본 버튼은 **예**입니다.

### 창과 실행

- **단일 인스턴스**: MyPlayer는 한 번에 하나만 실행됩니다.
  - 이미 실행 중일 때 다시 실행하면 기존 창을 앞으로 가져오고 새로 실행한 프로세스는 종료합니다. 최소화돼 있으면 복원합니다.
  - 파일과 함께 실행했다면(탐색기 "연결 프로그램" 등) 기존 창에서 그 파일을 엽니다.
- **새 창**(`Ctrl+N`, **파일 > 새 창**): 같은 프로세스 안에 같은 크기와 레이아웃의 창을 하나 더 엽니다.
  - 창마다 따로 재생할 수 있습니다.
  - 설정, 재생 목록, 최근 이미지 목록은 모든 창이 함께 씁니다.
  - 마지막 창을 닫으면 프로그램이 종료됩니다.
- 파일을 창에 끌어다 놓아 열 수 있습니다.
- **다크 테마**(**보기 > 다크 테마**)를 켜면 열린 모든 창에 적용됩니다.
- **윈도우 시작 시 자동 실행**은 **보기 > 설정**에서 켜고 끕니다.
- 창 제목 표시줄에 프로그램 버전이 표시됩니다. 예: `MyPlayer 1.0.41`

### 최신 버전 업데이트

- **새 버전 알림**: 실행하고 5초 뒤에 한 번, 그 뒤로는 실행 중 하루마다 GitHub Releases에서 새 버전이 있는지 확인합니다.
  - 새 버전이 있으면 모든 창의 제목 표시줄에 `[새 버전 x.y.z 있음 - 도움말 > 최신 버전 업데이트]`가 함께 표시됩니다.
  - 확인에 실패하면(오프라인 등) 조용히 넘어가고 다음 주기에 다시 확인합니다.
- **도움말 > 최신 버전 업데이트**: 최신 릴리스를 확인하고, 새 버전이면 내려받아 설치합니다.
  - 내려받은 파일은 GitHub가 알려 주는 SHA-256으로 확인합니다.
  - zip 설치본: MyPlayer를 종료하고 새 파일을 설치 폴더에 덮어쓴 뒤 다시 실행합니다.
    - `ffmpeg` 폴더와 그 밖의 기존 파일은 지우지 않습니다.
    - 설치 폴더에 쓸 수 없으면(Program Files 등) 관리자 권한을 요청합니다.
  - MSIX 설치본: 내려받은 `.msix`를 앱 설치 관리자로 엽니다.

### 탐색기 연결 프로그램 자동 등록

MyPlayer는 실행할 때마다 탐색기 우클릭 메뉴의 **연결 프로그램(Open with)** 목록에 등록돼 있는지 확인하고, 등록돼 있지 않으면 등록합니다. 위의 동영상, 오디오, 이미지 확장자가 모두 대상이고, 등록은 HKCU에만 하므로 관리자 권한이 필요 없습니다.

## 단축키

| 키 | 비디오 | 오디오 | 이미지 |
|---|---|---|---|
| `Space` | 재생/일시정지 | 목록에서 선택한 곡 재생 (이미 재생 중인 곡이거나 선택한 곡이 없으면 재생/일시정지) | — |
| `↑` / `↓` | 볼륨 | 볼륨 (목록에 포커스가 있으면 항목 이동) | 목록의 이전/다음 이미지 |
| `←` / `→` | 5초 뒤로/앞으로 | 5초 뒤로/앞으로 | 같은 폴더의 이전/다음 이미지 |
| `Ctrl+.` / `Ctrl+,` | 다음/이전 프레임 (일시정지 중) | — | — |
| `F` | 전체 화면 | — | 전체 화면 |
| `Del` | — | 목록에서 제거 | 목록에서 제거 |
| `Ctrl+Del` | — | 파일을 휴지통으로 | 파일을 휴지통으로 |

어느 레이아웃에서나 쓸 수 있는 키:

| 키 | 동작 |
|---|---|
| `M` | 음소거 켜기/끄기 |
| `Ctrl+O` | 파일 열기 |
| `Ctrl+N` | 새 창 |
| `Ctrl+Shift+L` | 레이아웃 전환 |
| `Esc` | 전체 화면 나가기 |
| `T` | 항상 맨 위 고정 켜기/끄기 (전체 화면에서만) |

## 데이터 저장 위치

`%APPDATA%\MyPlayer\` 아래에 저장합니다.

| 파일 | 내용 |
|---|---|
| `settings.json` | 볼륨, 음소거, 셔플, 반복, 다크 테마, 하드웨어 가속 |
| `playlist.json` | 오디오 재생 목록 (체크 상태 포함) |
| `images.json` | 최근 이미지 목록 |

## 빌드

요구 사항: Visual Studio 2022 이상 또는 .NET 9 SDK, Windows x64

```
dotnet build src\MyPlayer.csproj -c Release
```

FFmpeg 7.1 공유 라이브러리(x64)는 `lib\`에 있으며, 빌드할 때 출력 폴더의 `ffmpeg\bin\`으로 복사됩니다.

- `avcodec-61.dll`은 크기 때문에 `avcodec-61.zip`으로 압축해 두었습니다.
- 프로그램이 처음 시작할 때 `ffmpeg\bin\avcodec-61.zip`을 그 폴더에 풀고 zip을 지웁니다.
- `avcodec-61.dll`이 이미 있으면 압축을 풀지 않고 zip만 지웁니다.

FFmpeg DLL은 다음 순서로 찾습니다.

1. 실행 파일 옆 `ffmpeg\bin\`
2. `%LOCALAPPDATA%\MyPlayer\ffmpeg\bin\` (설치 폴더에 쓸 수 없는 MSIX 설치본용)
3. 실행 파일 폴더

**FFmpeg 자동 다운로드**: 1, 2번 위치 어디에도 DLL이 없으면 첫 실행 때 GitHub 저장소의 `lib` 폴더에서 자동으로 내려받습니다(약 60MB). 진행 창이 뜨고 중간에 취소할 수 있습니다.

- 저장 위치: 실행 파일 옆 `ffmpeg\bin\`. 그 폴더에 쓸 수 없으면(Program Files, MSIX) `%LOCALAPPDATA%\MyPlayer\ffmpeg\bin\`
- 받는 파일은 고정된 커밋의 주소에서 받고 SHA-256으로 확인합니다. `lib`의 파일을 바꾸면 `src\FFmpegDownloader.cs`의 커밋과 해시도 함께 바꿔야 합니다.

## 릴리스 (GitHub Actions)

`.github/workflows/release.yml`이 Windows 러너에서 릴리스용 **zip**과 **msix**를 만듭니다.

- 릴리스 빌드에는 FFmpeg DLL(`ffmpeg` 폴더)이 들어가지 않습니다(`-p:IncludeFFmpeg=false`). 첫 실행 때 자동으로 내려받습니다.
- .NET 런타임을 포함한 self-contained(win-x64) 빌드입니다.

| 실행 방법 | 결과 |
|---|---|
| `v*` 태그 푸시 (예: `git tag v1.0.37 && git push origin v1.0.37`) | GitHub Release를 만들고 zip, msix, .cer를 올립니다. |
| Actions 탭에서 **Run workflow** | 빌드 결과를 워크플로 아티팩트로만 올립니다. |

**msix 서명**

- 저장소 시크릿 `MSIX_CERT_BASE64`(PFX 파일의 base64)와 `MSIX_CERT_PASSWORD`가 있으면 그 인증서로 서명합니다.
- 시크릿이 없으면 자체 서명 인증서(`CN=MyPlayer`)로 서명하고 `.cer`를 함께 올립니다.
- 자체 서명 패키지를 설치하려면 먼저 `.cer`를 **로컬 컴퓨터 > 신뢰할 수 있는 사람** 저장소에 설치해야 합니다.

로컬에서도 같은 결과물을 만들 수 있습니다. PowerShell 7과 Windows SDK가 필요합니다.

```
pwsh packaging\build-release.ps1 -OutDir artifacts
```

## 폴더 구조

```
MyPlayer.sln
lib/                     FFmpeg 7.1 공유 라이브러리 (x64)
tools/make_icon.py       앱 아이콘(Resources/MyPlayer.ico) 생성 스크립트
src/
  Program.cs             시작 흐름 (단일 인스턴스 → 연결 프로그램 등록 → FFmpeg 초기화)
  PlayerContext.cs       여러 창 관리, 창들이 함께 쓰는 설정과 목록
  SingleInstance.cs      뮤텍스와 이름 있는 파이프로 단일 인스턴스 유지
  MainForm.cs            메인 창 (메뉴, 레이아웃, 단축키, 컨트롤 막대)
  SettingsForm.cs        설정 창
  FFmpegLoader.cs        FFmpeg DLL 로드 (zip 압축 해제 포함)
  FFmpegDownloader.cs    FFmpeg DLL 첫 실행 내려받기
  Updater.cs             최신 버전 확인, 내려받기, 설치
  DownloadProgressForm.cs 내려받기 진행 창
  ShellRegistration.cs   탐색기 연결 프로그램 등록
  StartupRegistration.cs 윈도우 시작 시 자동 실행 등록
  AppSettings.cs, Playlist.cs, RecentImages.cs   저장 데이터
  Theme.cs               라이트/다크 테마
  WaveOutPlayer.cs       오디오 출력
  Controls/              VideoView, SeekBar, PlaylistPanel, RecentImagesPanel
  Playback/              MediaEngine (디코딩·동기화), MasterClock, PacketQueue, MediaProbe, ScrubAudio
  Rendering/             D3DRenderer (Direct3D 11 영상 출력)
```
