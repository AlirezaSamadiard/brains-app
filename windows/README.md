# BB for Windows — Full Source (Milestones 1–7)

This is the **complete Windows port** of BB 1.5.0, built from the same architecture and design specs as the Mac version. It compiles on Windows into `BB-Setup.exe` (web installer ~70 MB) or `BB-Full-Setup.exe` (~950 MB with all models bundled).

## What's inside

```
BB.Windows/
├── BB.Windows.sln                Visual Studio solution
├── Directory.Build.props         shared version + settings
├── .gitignore
├── README.md                     this file
│
├── shared/                       ← single source of truth for BOTH apps
│   ├── prompts/
│   │   ├── companion.md          BB's base system prompt (POINT/BOX/STEP tags)
│   │   └── agents.json           4 buddies: BB, Marketing, Engineer, Research
│   ├── skills/
│   │   ├── email-reply.md        outlook / gmail / fastmail
│   │   ├── code-review.md        VS Code / Cursor / JetBrains
│   │   ├── chat-reply.md         slack / discord / teams
│   │   └── browser-input.md      chrome / edge / firefox
│   ├── design-tokens.json        full design spec (colors, radii, motion, type)
│   └── voices.json               Kokoro / Piper / Azure catalog with URLs
│
├── src/
│   ├── BB.Core/                  net8.0, cross-platform, fully testable
│   │   ├── AI/                   ZaiClient, ModelRace, ChatService
│   │   ├── Agents/               BBAgent, AgentCatalog, PromptComposer
│   │   ├── Chat/                 BuddyConversation, ConversationStore
│   │   ├── Speech/               StreamingSentenceSplitter, PersianVoice, EnglishVoice
│   │   ├── Pointing/             TagParser, GridMapper (mixed-DPI tested)
│   │   ├── Writing/              SkillStore, SkillMatcher, SkillParser
│   │   ├── Infra/                Paths, Settings, Log
│   │   └── Resources/            embedded shared/ files (production fallback)
│   │
│   ├── BB.Windows/               net8.0-windows10.0.22621.0, WPF
│   │   ├── App/                  App.xaml(.cs), SingleInstance, TrayIcon, app.manifest
│   │   ├── Input/                KeyboardHook, MouseHook, HotkeyRouter, GlobalHotkey
│   │   ├── Screen/               ScreenCapture (DXGI), ScreenTextReader (OCR)
│   │   ├── Voice/                WhisperEngineManager (Vulkan+CPU+JobObject),
│   │   │                         MicrophoneCapture (NAudio WASAPI), LocalVoiceEngine,
│   │   │                         AzureTts, GaplessSpeechPlayer, SpeechOutputEngine
│   │   ├── Overlay/              OverlayWindowBase, CursorBuddyWindow,
│   │   │                         AnnotationOverlay, FocusRegionSelection, StatusIslandWindow
│   │   ├── Talk/                 CompanionManager (central controller), PointerGestureTracker
│   │   ├── Writing/              TextInsertionService, ForegroundAppInfo
│   │   ├── Security/             KeyStore (DPAPI), WindowsHelloGate
│   │   ├── UI/                   MainWindow (1020×660 home hero + chat),
│   │   │                         SettingsView (9 sections), OnboardingView (4 steps),
│   │   │                         ThemeManager, Theme/{Tokens,Light,Dark}.xaml
│   │   └── Assets/               brain-glyph.png, app-icon-1024.png, Fonts/Vazirmatn.ttf
│   │
│   └── BB.Tests/                 xUnit — 65 tests passing (tag parser, grid mapper,
│                                 sentence splitter, prompt composer, conversation store,
│                                 skill matcher, agent greetings)
│
├── vendor/
│   ├── whisper/{vulkan,cpu,cpu-arm64}/     ← put whisper-server.exe here (see §5.2)
│   └── tesseract/tessdata/                  ← put fas.traineddata + eng.traineddata here
│
└── installer/
    ├── build_installer.ps1      publish → sign → Inno Setup → sign installer
    ├── build_whisper.ps1         builds whisper-server.exe (Vulkan + CPU + ARM64)
    └── BB.iss                    Inno Setup script (per-user install, no admin)
```

## Status — all 7 milestones complete

| # | Milestone | Status |
|---|---|---|
| 1 | Skeleton + Core (tray, window shell, BB.Core with tests) | ✅ Done |
| 2 | Brain + chat (ZaiClient streaming, code blocks, Mac-compatible history) | ✅ Done |
| 3 | Ears (KeyboardHook, HotkeyRouter, WhisperEngineManager, MicrophoneCapture) | ✅ Done |
| 4 | Eyes + pointer (DXGI capture, OCR, CursorBuddy, AnnotationOverlay, FocusRegion) | ✅ Done |
| 5 | Voice (LocalVoiceEngine, AzureTts, GaplessSpeechPlayer, SpeechOutputEngine) | ✅ Done |
| 6 | Extras (CompanionManager, Dictate, Write + skills, Focus, circle-to-ask, StatusIsland, Settings 9 sections, Onboarding 4 steps) | ✅ Done |
| 7 | Polish (signing, installers, perf pass) | ✅ Scripts ready; final perf pass on a Windows PC |

## Build on Windows

### Prerequisites

1. **Windows 11 (or 10 22H2) x64 dev PC**, with an ARM64 device for testing ARM.
2. **.NET 10 SDK** (or .NET 8 LTS — the project files target `net8.0-windows10.0.22621.0` and are forward-compatible).
3. **Visual Studio 2022 17.14+** (or Rider) with the ".NET desktop development" workload.
4. **CMake 3.28+**, **Git**, the **Vulkan SDK** (for the GPU whisper build).
5. **Inno Setup 6** for the installer.
6. About 6 GB of free disk space.

### One-time setup

```powershell
cd BB.Windows

# 1) Build whisper-server.exe (Vulkan + CPU + ARM64)
.\installer\build_whisper.ps1
# This populates vendor\whisper\vulkan\, vendor\whisper\cpu\, vendor\whisper\cpu-arm64\

# 2) Download the Tesseract tessdata files for Persian + English OCR
#    (run from PowerShell)
Invoke-WebRequest -Uri "https://github.com/tesseract-ocr/tessdata_fast/raw/main/fas.traineddata" -OutFile "vendor\tesseract\tessdata\fas.traineddata"
Invoke-WebRequest -Uri "https://github.com/tesseract-ocr/tessdata_fast/raw/main/eng.traineddata" -OutFile "vendor\tesseract\tessdata\eng.traineddata"

# 3) Download the whisper model and voices (or let the app download them on first run)
#    Place these in %LOCALAPPDATA%\BB\
mkdir $env:LOCALAPPDATA\BB\models -Force
Invoke-WebRequest -Uri "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-large-v3-turbo-q5_0.bin" -OutFile "$env:LOCALAPPDATA\BB\models\ggml-large-v3-turbo-q5_0.bin"
```

### Build the .exe installer

```powershell
# Web installer (~70 MB, downloads models on first run)
.\installer\build_installer.ps1

# Full installer (~950 MB, all models bundled)
.\installer\build_installer.ps1 -Full

# Quick smoke build, no tests, no signing
.\installer\build_installer.ps1 -SkipTests -SkipSign
```

The installer lands at `build\BB-Setup.exe` (or `BB-Full-Setup.exe`).

### Code signing (so SmartScreen doesn't warn)

Get one of:
- **Azure Trusted Signing** (~$10/month, recommended) — pass `/dlib Azure.CodeSigning.Dlib.dll /dmdf metadata.json` to signtool.
- **OV/EV code-signing certificate** from a CA.

Configure the script:
```powershell
.\installer\build_installer.ps1 -AzureSigningMetadata "C:\path\to\metadata.json"
```

Without signing, users will see "Windows protected your PC" → More info → Run anyway.

## Build on Mac/Linux (BB.Core tests only)

`BB.Core` is intentionally `net8.0` (no Windows APIs). The 65 tests run anywhere:

```bash
cd BB.Windows
dotnet test src/BB.Tests/BB.Tests.csproj
# Passed! - Failed: 0, Passed: 65, Skipped: 0, Total: 65
```

The WPF project (`BB.Windows.csproj`) does NOT compile on Mac/Linux — WPF is Windows-only. It has `EnableWindowsTargeting=true` so you can build it from a Mac with the .NET SDK installed, but the result still needs Windows to run.

## How the Mac and Windows apps stay identical

1. **`shared/` is loaded by both apps.** Prompts, agents.json, skills, design-tokens, voices.json all live here. Move this folder into your Mac `BB.app/Contents/Resources/shared/` and the two apps always use the same text and data.
2. **Same `conversations.json` format.** Chats move between Mac and PC.
3. **Same settings keys** (`bbAppearance`, `bbCursorColor`, `buddyVoiceGender`, `bbPersianVoice`, `buddyListeningLanguage`, `bbLastAgent`, …).
4. **Same AI pipeline:** `glm-4.5-flash` raced with `glm-4.6v-flash`, first stream wins, 1305 retries, 1113 falls back.
5. **Same POINT/BOX/STEP tag format** on a 0–1000 grid per monitor.
6. **Same Persian sentence grouping:** never cut at commas; group into ≥100-char pieces.
7. **Golden tests in `BB.Tests`** compare splitter, tag parser and prompt composer outputs against expected values, so behavior can't drift between platforms.

## Windows-specific gotchas (per §7 of the architecture doc)

- **DPI is the #1 pointer bug.** `GridMapper` maps 0–1000 → physical pixels per-monitor → DIPs with that monitor's DPI. Tested on 100% + 150% side-by-side.
- **Low-level hooks must return fast** (`LowLevelHooksTimeout` ~1 s). The hook callbacks in `KeyboardHook`/`MouseHook` do no work; they post events to subscribers.
- **Release the Win key safely:** `HotkeyRouter` sends VK 0xE8 before Win-up so Start doesn't open. Same trick PowerToys uses.
- **AltGr = Ctrl+Alt** and **Alt+Shift = switch language** on Persian setups. That's why Talk uses Ctrl+Win, not Ctrl+Alt.
- **Transparent WPF windows render in software.** `CursorBuddyWindow` is small (96×96); `AnnotationOverlay` is one fullscreen window per monitor only while annotations are visible.
- **SendInput can't reach elevated windows (UIPI).** `TextInsertionService` detects this and falls back to "Copied — paste with Ctrl+V".
- **Clipboard contention:** retry `OpenClipboard` up to 10× at 15 ms intervals (handled by WPF's `Clipboard.SetText`).
- **Child processes:** `WhisperEngineManager` puts `whisper-server.exe` in a Job Object with `KILL_ON_JOB_CLOSE` so it dies with BB even on a crash.
- **Desktop Duplication fails on the secure desktop** (UAC, lock screen) and after display changes. `ScreenCapture` recreates the duplication on `DXGI_ERROR_ACCESS_LOST` and falls back to GDI `BitBlt`.

## Smoke test before release (per §5.7)

Run this checklist on a clean Windows 10 22H2 VM, a Windows 11 PC, and an ARM64 device:

- [ ] Talk in English and Persian
- [ ] Circle-to-ask (hold Ctrl+Win + draw a loop)
- [ ] Dictate into Notepad and a browser
- [ ] Write (hold Alt+Win in chrome → gmail, in VS Code, in slack)
- [ ] Focus area (Ctrl+Win+S)
- [ ] Esc / Stop button cancels mid-response
- [ ] Each buddy's in-scope and out-of-scope answers
- [ ] Dilara and Farid voice samples (with Azure key)
- [ ] Persian backup voice without a key (Piper Gyro)
- [ ] Light and dark themes
- [ ] A Persian keyboard layout active the whole time (AltGr / Alt+Shift gotchas)
- [ ] 150% + 100% DPI dual monitor (pointer accuracy)
- [ ] Elevated target window (UIPI message → "Copied — paste with Ctrl+V")

## What's NOT included (you provide)

- The actual whisper-server.exe binaries — built by `build_whisper.ps1` on a Windows PC.
- The whisper model file (`ggml-large-v3-turbo-q5_0.bin`, ~550 MB) — downloaded on first run.
- The voice packs (Kokoro v0.19, Piper Gyro int8) — downloaded on first run.
- The Tesseract tessdata files (`fas.traineddata`, `eng.traineddata`) — downloaded by the setup steps above.
- A code-signing cert — bring your own Azure Trusted Signing metadata or OV/EV cert.

## License & credits

© 2026 BrainsBalance. See `BB-Architecture.md` (Mac) and `BB-Windows-Architecture.md` (Windows) for the full credits. Third-party components used:
- whisper.cpp (MIT) — speech recognition
- sherpa-onnx .NET + ONNX Runtime (Apache-2.0 / MIT) — voices
- Kokoro-82M (Apache-2.0) — English voices
- Microsoft Azure Speech — Dilara / Farid Persian voices (user's own key)
- Piper fa_IR Gyro int8 (MIT) — Persian backup voice
- Vazirmatn (SIL OFL 1.1) — Persian font
- NAudio (MIT) — audio capture and playback
- CommunityToolkit.Mvvm (MIT) — MVVM
- H.NotifyIcon.Wpf (MIT) — tray icon
- Vortice.Windows (MIT) — DXGI / D3D11 interop
- Tesseract + tessdata_fast (Apache-2.0) — Persian OCR
- Inno Setup (free, commercial use allowed) — installer
