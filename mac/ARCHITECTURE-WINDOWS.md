# BB for Windows — Architecture & Developer Guide

**Goal:** a Windows version of BB that looks, sounds and behaves **exactly like the Mac version 1.5.0**: same window, same buddies, same voices, same pointer, same prompts, same storage layout. Only the operating-system plumbing changes underneath.

This is the Windows companion to `BB-Architecture.md` (the Mac guide). Section numbers follow the Mac guide where they can, so the two read side by side. When this guide says "same as Mac", the Mac guide is the reference.

---

> **Design:** the Windows UI must follow `BB-Design/BB-Design.md` exactly — it lists every color token, size, font, animation and string, the only allowed platform differences (§13), and WPF implementation notes (§14). Compare each screen against `BB-Design/screens/*.png` before release.

## 1. At a glance

| | macOS (today) | Windows (this plan) |
|---|---|---|
| OS | macOS 14.2+ | **Windows 10 22H2+ and Windows 11**, x64 and ARM64 |
| Language / UI | Swift 5 · SwiftUI + AppKit | **C# 13 / .NET 10 (LTS) · WPF** (MVVM with CommunityToolkit.Mvvm) |
| App type | Dock + menu-bar app | Taskbar + **system-tray** app, single instance |
| Build | `swiftc` + `build_dmg.sh` | `dotnet publish` (self-contained) + `build_installer.ps1` |
| AI brain | Z.ai `glm-4.5-flash`, raced with `glm-4.6v-flash` | **same** (same HTTP API, same prompts) |
| Speech → text | whisper.cpp server (Metal) | **whisper-server.exe** (Vulkan GPU, with a CPU fallback), same model |
| Text → speech | Kokoro (English), Azure Dilara/Farid (Persian), Piper Gyro backup | **same models**, through the official sherpa-onnx .NET package + the same Azure REST |
| Screen | ScreenCaptureKit + Apple Vision OCR | **DXGI Desktop Duplication** + **Windows.Media.Ocr** (English) / **Tesseract `fas`** (Persian) |
| Storage | `~/Library/Application Support/BB/` | `%APPDATA%\BB\` (small data) + `%LOCALAPPDATA%\BB\` (models, logs) |
| Key protection | 0600 file + Touch ID | **DPAPI**-encrypted file + **Windows Hello** |
| Distribution | `.dmg` (web ~25 MB, full ~900 MB) | **Signed installer** `BB-Setup.exe` (web ~70 MB, full ~950 MB) |

**Why WPF and not WinUI 3 or Electron:**
- WPF has mature transparent click-through windows (needed for the pointer and the annotations).
- It has per-paragraph right-to-left text (needed for Persian) and is easy to theme to match the Mac design exactly.
- It ships as a self-contained app with no runtime install.
- Electron would use 3–5× the memory, against BB's "light on your machine" promise.

---

## 2. Feature parity map (Mac → Windows)

| Feature | Mac shortcut | **Windows shortcut (default)** | Windows code |
|---|---|---|---|
| **Talk**: ask about the screen, BB answers and points | hold ⌃⌥ | hold **Ctrl + Win** | `CompanionManager`, `ZaiClient`, `SpeechOutputEngine`, `CursorBuddyWindow` |
| **Circle to ask** | ⌃⌥ + mouse | **Ctrl + Win** + mouse | `PointerGestureTracker` |
| **Dictate** at the cursor | hold fn 🌐 | hold **Right Ctrl** | `DictationManager`, `TextInsertionService` |
| **Write with screen** | hold ⌥⌘ | hold **Alt + Win** | `ScreenWriter`, `SkillStore` |
| **Focus area** | ⌥⇧S | **Ctrl + Win + S** | `FocusRegionSelection` |
| **Stop** | Esc / Stop button | **Esc** / Stop button | `CompanionManager.StopCurrentResponse` |
| Highlight boxes and numbered steps | from the AI | same | `AnnotationOverlay` |
| Chat window, history, typing | menu-bar click | **tray click** / taskbar | `MainWindow`, `ConversationStore`, `ComposerTextBox` |
| Status pill | wraps the notch | **top-center pill** (Windows has no notch) | `StatusIslandWindow` |
| Settings (9 sections) | in window | same 9 sections, same layout | `SettingsView` |
| Specialist buddies | + menu / home picker | same | `BBAgent`, `ConversationStore.AgentForNewConversation` |
| Skills | Settings › Skills | same `.md` files | `SkillStore` |

### 2.1 Why the shortcuts differ (Windows gotchas)

- **Ctrl + Alt is AltGr on Windows.** On the Persian, German and other layouts, Ctrl+Alt types characters. Holding it to talk would break typing for Persian users, so Talk uses **Ctrl + Win**.
- **Alt + Shift switches the keyboard language** on most Persian setups, so ⌥⇧S can't be copied; Focus uses **Ctrl + Win + S**.
- **Win + Shift + S is the Snipping Tool.** Another reason the Focus shortcut differs.
- **fn is handled by the keyboard firmware** and never reaches Windows. Dictate uses **Right Ctrl**, which is rarely held on its own.
- **A Win-key combo opens the Start menu on release.** BB sends a harmless dummy key (VK 0xE8) before the Win key is released, the same trick PowerToys uses.
- **All shortcuts are remappable** in Settings › Shortcuts, as on the Mac.

---

## 3. Solution layout

```
BB.Windows/
├── BB.Windows.sln
├── shared/                         ← single source of truth for BOTH apps (see §10)
│   ├── prompts/companion.md        BB's base system prompt
│   ├── prompts/agents.json         buddies: names, greetings, colors, training
│   ├── skills/*.md                 built-in skills
│   ├── design-tokens.json          colors, sizes, radii, fonts
│   └── voices.json                 voice catalog and download URLs
├── src/
│   ├── BB.Core/                    net10.0, no Windows APIs, unit-testable
│   │   ├── AI/          ZaiClient, ClaudeClient, ModelRace, SseReader
│   │   ├── Agents/      BBAgent, AgentCatalog (loads agents.json), PromptComposer
│   │   ├── Chat/        ConversationStore, BuddyConversation, BuddyChatMessage
│   │   ├── Speech/      StreamingSentenceSplitter, SpokenLanguage, PersianVoice
│   │   ├── Pointing/    TagParser (POINT/BOX/STEP), GridMapper (0–1000 → pixels)
│   │   ├── Writing/     SkillStore, SkillMatcher
│   │   └── Infra/       Paths, Settings (JSON), Log
│   ├── BB.Windows/                 net10.0-windows10.0.22621, WPF app
│   │   ├── App/         App.xaml(.cs), SingleInstance, TrayIcon, StartupRegistration
│   │   ├── Talk/        CompanionManager, PointerGestureTracker
│   │   ├── Input/       KeyboardHook, MouseHook, HotkeyRouter, GlobalHotkey
│   │   ├── Screen/      ScreenCapture (DXGI + GDI fallback), ScreenTextReader (OCR), MonitorInfo
│   │   ├── Voice/       MicrophoneCapture, WhisperEngineManager, LocalVoiceEngine,
│   │   │                GaplessSpeechPlayer, SpeechOutputEngine, AzureTts
│   │   ├── Overlay/     CursorBuddyWindow, AnnotationOverlay, FocusRegionSelection,
│   │   │                OverlayWindowBase (click-through, no-activate)
│   │   ├── UI/          MainWindow, Sidebar, HomeHero, ConversationView, ChatMessageView,
│   │   │                CodeBlockView, ComposerTextBox, SettingsView, OnboardingView,
│   │   │                StatusIslandWindow, MascotView, AgentAvatar, Theme/*.xaml
│   │   ├── Writing/     ScreenWriter, TextInsertionService, ForegroundAppInfo
│   │   ├── Security/    KeyStore (DPAPI), WindowsHelloGate
│   │   └── Assets/      brain.png, AppIcon.ico, Fonts/Vazirmatn.ttf, Vazirmatn.CompositeFont
│   └── BB.Tests/                   xUnit: splitter, tag parser, grid mapper, prompt composer, store
├── vendor/
│   ├── whisper/                    whisper-server.exe (vulkan + cpu builds), ggml dlls
│   └── tesseract/                  tessdata/fas.traineddata, eng.traineddata
└── installer/
    ├── BB.iss                      Inno Setup script (web + full editions)
    └── build_installer.ps1         publish → sign → installer → sign
```

### 3.1 Mac file → Windows class map

| Mac (Swift) | Windows (C#) | Notes |
|---|---|---|
| `BBApp.swift` (AppDelegate) | `App.xaml.cs` | wiring, single instance, tray, startup |
| `StatusItemController` | `TrayIcon` (H.NotifyIcon.Wpf) | left click toggles the window, right click opens the menu |
| `BBHotkeyRouter` (CGEvent tap) | `KeyboardHook` (`WH_KEYBOARD_LL`) + `HotkeyRouter` | listen-only, never swallows keys except the Win-release dummy |
| Carbon `RegisterEventHotKey` | `GlobalHotkey` (`RegisterHotKey`) | Focus area |
| `CompanionManager` | `CompanionManager` (ObservableObject) | same states: Idle → Listening → Processing → Responding |
| `PointerGestureTracker` | `PointerGestureTracker` + `MouseHook` (`WH_MOUSE_LL`) | hooked only while Talk is held |
| `CompanionScreenCaptureUtility` | `ScreenCapture` | DXGI Desktop Duplication per monitor, JPEG via WIC |
| `ScreenTextReader` (Vision) | `ScreenTextReader` | Windows.Media.Ocr + Tesseract `fas` |
| `ZaiAPI` / `ClaudeAPI` | `ZaiClient` / `ClaudeClient` (BB.Core) | `HttpClient` + SSE reader |
| `WhisperTranscriptionProvider` | `WhisperEngineManager` | child process `whisper-server.exe` |
| `BuddyDictationManager` | `MicrophoneCapture` + `DictationManager` | NAudio WASAPI → 16 kHz mono |
| `SpeechOutputEngine` | `SpeechOutputEngine` | same provider order and splitter |
| `LocalVoiceEngine` | `LocalVoiceEngine` | `org.k2fsa.sherpa.onnx` NuGet, same models |
| `GaplessSpeechPlayer` | `GaplessSpeechPlayer` | NAudio `WasapiOut` + `BufferedWaveProvider` |
| `PersianVoice`, `BBAgent` | same names (BB.Core) | data from `shared/` |
| `OverlayWindow` | `CursorBuddyWindow` | small moving window, not full-screen (see §4.4) |
| `AnnotationOverlay` | `AnnotationOverlay` | one transparent window per monitor, only while showing |
| `FocusRegionSelection` | `FocusRegionSelection` | full-screen dim + drag; Esc cancels |
| `NotchIslandController` | `StatusIslandWindow` | top-center pill with Stop |
| `BuddyMainWindow` | `MainWindow` + child views | same 1020×660 layout |
| `BBSettingsView` | `SettingsView` | same 9 sections and cards |
| `OnboardingView` | `OnboardingView` | meet BB → microphone → key → shortcuts |
| `BBComposerTextEditor` (NSTextView) | `ComposerTextBox` (RichTextBox) | per-paragraph RTL, Enter sends |
| `BBTheme`, `DesignSystem` | `Theme/Light.xaml`, `Theme/Dark.xaml`, `Tokens.xaml` | generated from `design-tokens.json` |
| `BuddyMascotView` | `MascotView` | brain glyph opacity mask + storyboard animations |
| `ConversationStore` | `ConversationStore` (BB.Core) | **same JSON format**; chats can move between Mac and PC |
| `SkillStore`, `ScreenWriter`, `TextInsertionService` | same names | — |
| `APIKeyStore` | `KeyStore` + `WindowsHelloGate` | DPAPI + Windows Hello |
| `BBLog` | `Log` | `%LOCALAPPDATA%\BB\Logs\BB.log`, rotated at 2 MB |

---

## 4. Architecture

### 4.1 Big picture

```
            ┌──────────────────────────── App.xaml.cs ─────────────────────────────┐
            │ single instance · theme · fonts · tray · starts engines lazily      │
            └─────────┬───────────────────────┬───────────────────────┬───────────┘
                      │                       │                       │
                  TrayIcon                MainWindow             StatusIslandWindow
                                (chat / settings / onboarding)    (status pill + Stop)
                      └──────────────┬────────┴──────────────┬────────┘
                                     ▼                       ▼
                  ┌──────── CompanionManager (UI thread, ObservableObject) ────────┐
                  │ VoiceState · routes hotkeys · AI pipeline · owns overlays       │
                  └──┬──────────┬────────────┬─────────────┬────────────┬──────────┘
              HotkeyRouter  Dictation   ScreenCapture   ZaiClient    SpeechOutputEngine
             (LL keyboard  Manager     + ScreenText    (SSE, from   ├ LocalVoiceEngine (sherpa-onnx)
              + mouse hooks) │         Reader (OCR)     BB.Core)    ├ AzureTts (Dilara / Farid)
                             ▼                                       └ GaplessSpeechPlayer (NAudio)
                  WhisperEngineManager               CursorBuddyWindow · AnnotationOverlay
                  (whisper-server.exe child)         FocusRegionSelection
```

The design rules are the same as on the Mac:
- **One controller.** `CompanionManager` owns state; views bind to it (MVVM) and never call services directly.
- **UI thread for state.** Heavy work runs on `Task.Run` or dedicated threads, and results return via `Dispatcher`.
- **Lazy engines.** Whisper and the voices start on the first shortcut press and unload after 10 idle minutes.
- **No secrets in the app.** The user pastes every key.

### 4.2 The Talk pipeline (hold Ctrl + Win, speak, release)

Identical to Mac §4.2. Only the APIs differ:

1. **Key down.**
   - The `WH_KEYBOARD_LL` hook sees Ctrl + Win held with no other key, and `HotkeyRouter` calls `BeginVoiceSession`.
   - Any other key pressed while holding cancels it: the user was typing a shortcut, not talking.
   - `WhisperEngineManager.EnsureRunning()` and `LocalVoiceEngine.Preload()` start in the background.
   - `MouseHook` starts recording the gesture trail.
2. **Recording.** NAudio `WasapiCapture` on the default microphone is resampled to 16 kHz mono PCM16 (`WdlResamplingSampleProvider`). The audio level drives the waveform.
3. **Key up.**
   - BB sends the dummy key so Start doesn't open.
   - The screenshot starts at once.
   - The WAV is POSTed to `http://127.0.0.1:<port>/inference` with the **same parameters** as on the Mac (`audio_ctx = max(768, seconds×50+300)`, `beam_size 1`, language auto or locked).
4. **Screen understanding.**
   - `ScreenCapture` grabs every monitor, or only the focus rectangle, as JPEG.
   - `ScreenTextReader` returns text lines with positions on the **0–1000 grid** of each monitor, the same text format the Mac sends.
5. **AI.**
   - `ModelRace` streams `glm-4.5-flash` and `glm-4.6v-flash` in parallel; the first text wins and the other is cancelled.
   - Retry on 1305; fall back on 1113.
   - The system prompt is `PromptComposer.Compose(agent, basePrompt, isVoice)` from `shared/prompts/`, byte-for-byte the Mac prompt.
6. **Point and draw early.**
   - `TagParser` catches the first complete `[POINT:x,y:label:screenN]` while streaming.
   - `GridMapper` converts 0–1000 to that monitor's **physical pixels**, then to WPF DIPs using that monitor's DPI (see §7).
   - `CursorBuddyWindow` flies there; `AnnotationOverlay` draws the BOX and STEP tags.
7. **Speak while streaming.** The same `StreamingSentenceSplitter` (ported 1:1, unit-tested against the Mac's outputs) feeds `SpeechOutputEngine`. `GaplessSpeechPlayer` queues PCM into one `BufferedWaveProvider` on one `WasapiOut`, so there are no gaps.
8. **Save.** `ConversationStore` writes the same `conversations.json` format (debounced 0.8 s).
9. **Stop.** Esc, or Stop on the island or in the chat, cancels the AI (`CancellationTokenSource`), clears the audio queue and shows "Stopped".

### 4.2.1 Specialist buddies

- **Identical to Mac §4.2.1:** BB, Marketing Buddy, Engineer Buddy, Research Buddy, with the same names, greetings, colors, training, hand-off rule and few-shot examples.
- They load from `shared/prompts/agents.json`, so both apps always use the same text.
- Each chat stores `agentID`; a new chat uses `AgentForNewConversation` (remembered as `bbLastAgent` in settings). The voice shortcut talks to the open chat's buddy.
- Chat rendering is the same as the Mac:
  - inline **bold**, `code` and links;
  - fenced ```code``` in a dark monospaced box with a **Copy** button (`CodeBlockView`, background `#16161A`, text `#E6E6EA`).

### 4.3 The other modes

- **Dictate (hold Right Ctrl).** Transcript → `TextInsertionService`:
  1. Remember the foreground window (`GetForegroundWindow`).
  2. Save the clipboard text.
  3. Set the clipboard to the transcript.
  4. Send **Ctrl + V** with `SendInput`.
  5. Restore the clipboard after 150 ms.
  - If the foreground window changed meanwhile, the text is only copied, the same rule as the Mac.
  - **Gotcha (UIPI):** a normal-privilege app can't send input to an elevated (Run as administrator) window. BB detects this and shows "Copied — paste it with Ctrl+V".
- **Write (hold Alt + Win).** Transcript + OCR + skills → GLM → inserted at the cursor.
  - Skills match on the foreground process name (`chrome`, `msedge`, `outlook`, `slack`, `code`…) and, for browsers, the window title (gmail, etherscan…).
  - The Mac's skill `apps:` lists gain Windows process names; the matcher accepts both.
- **Focus area (Ctrl + Win + S).**
  - Registered with `RegisterHotKey`.
  - Opens a dimmed full-screen window on every monitor; the user drags a box (Esc cancels; clicks don't).
  - A dashed outline stays visible while it's on. Press again to clear.
- **Circle to ask.** The same `PointerGestureTracker` algorithm (loop or scribble → bounding box; otherwise the point under the cursor), with the same prompt text and the same close-up crop.

### 4.4 Overlays (system-wide drawing)

WPF layered windows (`AllowsTransparency=True`) render in software, so a full-screen transparent window redrawing at 60 Hz would burn CPU. BB therefore keeps overlays **small or short-lived**:

| Overlay | Window | Behaviour |
|---|---|---|
| `CursorBuddyWindow` | ~96×96 px window | Follows the mouse via `SetWindowPos` (throttled to 60 Hz, event-driven from `MouseHook`); flies to POINT targets with an eased animation; draws the triangle in the chosen cursor color plus the waveform / spinner |
| `AnnotationOverlay` | one window per monitor, only while annotations are visible | Boxes with a pulsing glow and numbered step markers; auto-clears like the Mac |
| `FocusRegionSelection` | one window per monitor while selecting; a thin outline window afterwards | Dashed outline in the cursor color |
| `StatusIslandWindow` | black pill at the top center of the active monitor, sized to its content | Appears only while busy; clickable Stop |

All overlay windows share `OverlayWindowBase`:
- **Extended styles:** `WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`, so clicks pass through, the window stays out of Alt+Tab and never takes focus. The island drops `WS_EX_TRANSPARENT` so its Stop button is clickable.
- `Topmost`, plus a re-assert on `WM_WINDOWPOSCHANGING` so full-screen apps don't cover it.
- **Per-Monitor-V2 DPI awareness** in `app.manifest`.
- Animations stop when hidden (`CompositionTarget.Rendering` is unsubscribed) to keep idle CPU near zero.

Cursor colors, exactly as on the Mac: Blue `#3380FF`, Red `#FF3B4E`, Green `#22C55E`, Purple `#A855F7`, Yellow `#F5B400` (label text `#1A1400`), Black `#111114`.

### 4.5 UI layer (pixel parity with the Mac)

- **Window.**
  - 1020×660 default, resizable.
  - Custom chrome (`WindowChrome`) with Windows caption buttons at top-right. On Windows 11, a Mica backdrop with the token color on top.
- **Sidebar:** 272 px wide with the same rows:
  - logo, BrainsBalance pill;
  - search, **+ menu with the buddies**;
  - conversation rows with the buddy avatar, relative time and preview;
  - Select area / Settings pills;
  - user row with the theme toggle.
- **Home hero:**
  - brain mascot, the mic pill "Hi, how can I help ^_^?", the time-of-day greeting;
  - the **buddy picker row**;
  - Talk / Dictate / Write chips showing the **Windows** keys;
  - status lines (speech engine, voice pack, Azure banner);
  - the composer.
- **Conversation view:**
  - header with the buddy avatar, name and title, and a Stop button;
  - greeting bubbles;
  - messages: user bubble right, assistant left with its avatar, Persian bubbles RTL.
- **Settings:** the same nine sections and cards as the Mac.
  - **Voice:** Bella/Michael, Dilara/Farid cards with ▶, the Azure key and region, and the ElevenLabs key.
  - **Cursor:** swatches.
  - **Shortcuts:** shows and remaps the Windows keys.
- **Onboarding:**
  1. Meet BB.
  2. Microphone. Windows has no Accessibility or Screen Recording prompts; if "Let desktop apps access your microphone" is off, BB links to `ms-settings:privacy-microphone`.
  3. Paste the Z.ai key.
  4. Learn the shortcuts.
- **Theme:**
  - `Light.xaml` / `Dark.xaml` built from `design-tokens.json`, following the Windows app theme (registry `AppsUseLightTheme`) or the user's choice.
  - Brand buttons: black on light, white on dark.
- **Fonts and Persian text:**
  - Latin text uses **Segoe UI Variable** (the closest match to SF Pro), and Persian uses **Vazirmatn**. A `Vazirmatn.CompositeFont` maps Unicode 0600–06FF, FB50–FDFF and FE70–FEFF to Vazirmatn and the rest to Segoe UI Variable, the same cascade as the Mac's `BBFonts`.
  - `ComposerTextBox` (RichTextBox) sets each paragraph's `FlowDirection` from its first strong character, so Persian lines run right-to-left and English left-to-right. Enter sends; Shift+Enter adds a new line.
  - Chat bubbles use `FlowDirection=RightToLeft` and `TextAlignment=Left` for Persian (in RTL, "Left" means the reading start, matching the Mac's `.leading`).
- **Mascot:** the brain glyph as an `OpacityMask` on a gradient, with breathing, rings, shimmer and bounce as storyboards that pause when the window is hidden.

Design tokens, the same values as `BuddyWindowPalette` (light / dark):

| Token | Light | Dark |
|---|---|---|
| windowBackground | `#F6F6F8` | `#0E0E10` |
| sidebarBackground | `#EDEDF1` | `#18181B` |
| cardBackground | `#FFFFFF` | `#1F1F23` |
| textPrimary | `#111114` | `#F2F2F5` |
| textSecondary | `#52525C` | `#A1A1AA` |
| textTertiary | `#8A8A96` | `#6B6B75` |
| pillTop → pillBottom | `#2A2A31` → `#0B0B0E` | `#FFFFFF` → `#DCDCE3` |
| buttonLabel | `#FFFFFF` | `#0B0B0E` |
| userBubble / userBubbleText | `#111114` / `#FFFFFF` | `#F2F2F5` / `#0B0B0E` |
| rowSelected / rowHover | black 7% / 4% | white 7% / 4% |
| hairline / subtleFill / subtleStroke | black 9% / 5% / 12% | white 7% / 6% / 14% |
| Buddy colors | BB `#6E7BFF`, Marketing `#FF7A59`, Engineer `#2FB879`, Research `#3D9BFF` | same |

### 4.6 Speech recognition

- **Server.**
  - `whisper-server.exe` from whisper.cpp, shipped in `vendor\whisper\`, in two builds: **Vulkan** (GPU on NVIDIA, AMD and Intel) and **CPU** (AVX2).
  - `WhisperEngineManager` tries Vulkan first and falls back to CPU if it fails to start or a device check fails.
  - The arguments are the same as on the Mac: `-m <model> --host 127.0.0.1 --port <free> -l auto -nt -t <4…8>`.
- **Model:** the same `ggml-large-v3-turbo-q5_0.bin`, from `%LOCALAPPDATA%\BB\models\`, or bundled in the full edition.
- **Lifecycle:**
  - Lazy start; idle shutdown after 10 minutes.
  - The child process is placed in a **Job Object** with `KILL_ON_JOB_CLOSE`, so it can never be orphaned, even if BB crashes.
- **Performance note:** on PCs without a usable GPU, large-v3-turbo on CPU takes about 1–3 s per clip. Settings › Microphone offers the smaller `ggml-small-q5_1` ("faster, slightly less accurate Persian") for low-end PCs.

### 4.7 Speech output

The same provider order as the Mac:
- **Persian:**
  1. Azure **Dilara / Farid**, if the user has a key (same REST, SSML and MP3 format).
  2. Otherwise the **Piper Gyro int8** backup voice on the PC.
- **English:**
  1. Azure Ava / Andrew, if there's a key.
  2. **Kokoro v0.19** on the PC (Bella sid 1, Michael sid 6).
  3. ElevenLabs.
  4. The Windows built-in voice (`System.Speech` / OneCore, English only).

The engine is the official **`org.k2fsa.sherpa.onnx`** NuGet package, which has the same `OfflineTts` API and ships native x64 and ARM64 DLLs. The rules carry over:
- one dedicated synthesis thread;
- 200-character chunks;
- keep 30 ms before and 90 ms after each clip;
- English speed 1.05;
- on quit, wait for the current sentence before disposing.

Models and URLs are the same as on the Mac (from `shared/voices.json`).

`GaplessSpeechPlayer`:
- One `WasapiOut` (shared mode, 50 ms latency) plays a `BufferedWaveProvider` at 24 kHz.
- Each sentence's PCM is resampled if needed (Piper is 22.05 kHz) and appended. MP3 from Azure is decoded with `MediaFoundationReader` and appended to the same buffer, so cloud and local audio both play gaplessly.
- The output device is released after playback goes idle.

### 4.8 AI clients (BB.Core)

- `ZaiClient`: `HttpClient` (HTTP/2, `SocketsHttpHandler` with pooled connections) POSTs to `https://api.z.ai/api/paas/v4/chat/completions` with `stream: true`. `SseReader` parses `data:` lines into `choices[0].delta.content`.
- `ClaudeClient`: the same shape, for the future switch to Claude.
- The coordinate system (0–1000), model race, retry and fallback rules are identical to the Mac.

### 4.9 Storage, privacy and security

| What | Mac | **Windows** |
|---|---|---|
| API keys | `keys.json` 0600 + Touch ID | `%APPDATA%\BB\keys.dat`, **DPAPI** (`ProtectedData`, CurrentUser) + **Windows Hello** (`UserConsentVerifier`) once per launch; falls back to the Windows PIN or password |
| Chat history | `conversations.json` | `%APPDATA%\BB\conversations.json` (**same format**) |
| Skills | `Skills/*.md` | `%APPDATA%\BB\Skills\*.md` |
| Speech model | `models/` | `%LOCALAPPDATA%\BB\models\` (large files don't roam) |
| Voices | `voices/` | `%LOCALAPPDATA%\BB\voices\` (the full edition reads `<install>\Voices` first) |
| Log | `~/Library/Logs/BB/BB.log` | `%LOCALAPPDATA%\BB\Logs\BB.log` (rotated at 2 MB, keys never logged) |
| Settings | `UserDefaults` | `%APPDATA%\BB\settings.json`, with the **same key names** (`bbAppearance`, `bbCursorColor`, `buddyVoiceGender`, `bbPersianVoice`, `buddyListeningLanguage`, `bbLastAgent`, …) |

The privacy rules are identical:
- Screenshots are taken only on a shortcut press, kept in memory only, and only OCR text is sent.
- Audio stays on the PC by default.
- Analytics are local and redacted.

**Permissions on Windows:** only the microphone privacy switch matters. Low-level hooks, DXGI capture and SendInput need no prompts. BB stays a normal-privilege app; it never asks for administrator rights.

---

## 5. Build it from zero: the developer path (Windows)

### 5.1 Prerequisites

1. Windows 11 (or 10 22H2) x64 dev PC; an ARM64 device for testing ARM.
2. **.NET 10 SDK**, and **Visual Studio 2022 17.14+** (or Rider) with the ".NET desktop development" workload.
3. **CMake 3.28+**, **Git**, the **Vulkan SDK** (to build whisper with GPU support), and the Visual Studio C++ tools.
4. **Inno Setup 6**, plus a code-signing setup (see 5.4).
5. About 6 GB of free disk space.

### 5.2 Native engines

**whisper.cpp:** two builds, Vulkan and CPU.

```powershell
git clone --depth 1 https://github.com/ggml-org/whisper.cpp vendor\whisper.cpp
cmake -S vendor\whisper.cpp -B vendor\whisper.cpp\build-vulkan -DGGML_VULKAN=ON -DBUILD_SHARED_LIBS=OFF -DCMAKE_BUILD_TYPE=Release
cmake --build vendor\whisper.cpp\build-vulkan --config Release --target whisper-server -j
cmake -S vendor\whisper.cpp -B vendor\whisper.cpp\build-cpu -DBUILD_SHARED_LIBS=OFF -DCMAKE_BUILD_TYPE=Release
cmake --build vendor\whisper.cpp\build-cpu --config Release --target whisper-server -j
```

Copy the two `whisper-server.exe` files to `vendor\whisper\vulkan\` and `vendor\whisper\cpu\`. For ARM64, add `-A ARM64` and build the CPU variant.

**sherpa-onnx:** no manual build; reference the NuGet package:

```xml
<PackageReference Include="org.k2fsa.sherpa.onnx" Version="1.13.8" />
```

**Tesseract** (Persian OCR): the `Tesseract` NuGet package (5.x) plus `fas.traineddata` and `eng.traineddata` from tessdata_fast (Apache-2.0) in `vendor\tesseract\tessdata\`.

### 5.3 Main NuGet packages

| Package | Use |
|---|---|
| CommunityToolkit.Mvvm | MVVM, ObservableObject, commands |
| H.NotifyIcon.Wpf | tray icon and menu |
| NAudio (2.x) | WASAPI capture and playback, resampling, MP3 decode |
| org.k2fsa.sherpa.onnx | Kokoro and Piper voices |
| Vortice.Direct3D11 / Vortice.DXGI | Desktop Duplication capture |
| Tesseract | Persian OCR |
| Microsoft.Windows.SDK.NET (via TFM `net10.0-windows10.0.22621`) | Windows.Media.Ocr, Windows Hello, WinRT |
| Markdig (optional) | richer chat markdown later |

### 5.4 Signing (avoid SmartScreen warnings)

- **Recommended:** **Azure Trusted Signing** (about $10/month). Sign with `signtool sign /dlib Azure.CodeSigning.Dlib.dll /dmdf metadata.json /fd SHA256 /tr http://timestamp.acs.microsoft.com /td SHA256 <files>`.
- **Alternative:** an OV/EV code-signing certificate from a CA.
- **What to sign:** `BB.exe`, every bundled `.exe` (whisper-server), and the installer.
- Unsigned builds work but show "Windows protected your PC" → More info → Run anyway, the Windows version of the Mac's "Open Anyway".

### 5.5 Build

```powershell
.\installer\build_installer.ps1
```

That command produces the web installer `BB-Setup.exe` (~70 MB).

```powershell
.\installer\build_installer.ps1 -Full
```

That command produces the full installer `BB-Full-Setup.exe` (~950 MB), with the model and voices inside.

What the script does:
1. `dotnet test src\BB.Tests`: the splitter, tag parser, grid mapper and prompt-composer tests must pass.
2. Publishes the app:
   ```
   dotnet publish src\BB.Windows -c Release -r win-x64 --self-contained -p:PublishReadyToRun=true
   ```
   It repeats for `win-arm64`.
3. Copies `vendor\whisper\*`, `vendor\tesseract\tessdata`, `shared\*` and the assets; with `-Full`, also the model and voices from `%LOCALAPPDATA%\BB\`.
4. Signs the binaries.
5. Runs Inno Setup (`BB.iss`):
   - per-user install to `%LOCALAPPDATA%\Programs\BB`, so no admin prompt;
   - Start-menu shortcut, an optional "Start with Windows" (HKCU `Run`), and an uninstaller.
   - One installer contains both architectures and picks the right one.
6. Signs the installer.

### 5.6 Run and debug

- From Visual Studio, F5 on `BB.Windows`.
- Logs: `Get-Content $env:LOCALAPPDATA\BB\Logs\BB.log -Wait`. It logs the same timings as the Mac.
- Quit: tray right-click → Quit.
- **Never point a test or preview at the real `%APPDATA%\BB` data.** Tests use a temp folder via `Paths.OverrideRoot`.

### 5.7 Release checklist

1. Bump the version in `Directory.Build.props`.
2. Build both editions, then install on a clean **Windows 10** VM and a **Windows 11** PC (x64), plus an **ARM64** device.
3. Smoke test (same list as the Mac):
   - Talk in English and Persian;
   - circle-to-ask;
   - Dictate into Notepad and a browser;
   - Write;
   - Focus area;
   - Esc / Stop;
   - each buddy's in-scope and out-of-scope answers;
   - the Dilara and Farid samples;
   - the Persian backup voice without a key;
   - light and dark themes;
   - **a Persian keyboard layout active the whole time** (the AltGr / Alt+Shift gotchas);
   - **a 150% + 100% DPI dual monitor** (pointer accuracy);
   - an elevated target window (UIPI message).
4. Publish `BB-Setup.exe` on the website next to `BB.dmg`.

---

## 6. Build order and timeline

| # | Milestone | Done when | With Claude + you testing | One Windows developer |
|---|---|---|---|---|
| 1 | **Skeleton + Core** | Tray app, main window shell with the Mac's design tokens in light and dark; BB.Core ported (store, splitter, tags, prompts, agents) with tests | 2–3 days | 1.5 weeks |
| 2 | **Brain + chat** | Typed chat with all four buddies, streaming, code blocks, history compatible with Mac files | 2 days | 1 week |
| 3 | **Ears** | Hold Ctrl+Win → whisper transcript in English and Persian; Vulkan/CPU fallback; Job Object | 2–3 days | 1.5 weeks |
| 4 | **Eyes + pointer** | DXGI capture, OCR grid, POINT flight accurate on mixed-DPI monitors, BOX/STEP annotations | 3–4 days | 2 weeks |
| 5 | **Voice** | Kokoro, Gyro backup, Azure Dilara/Farid, gapless playback, Stop | 2 days | 1 week |
| 6 | **Extras** | Dictate, Write + skills, Focus area, circle-to-ask, status island, settings, onboarding | 3 days | 1.5 weeks |
| 7 | **Ship** | Signing, installers (web + full, x64 + ARM64), performance pass (idle < 60 MB, ~0% CPU), checklist passed | 2 days | 1 week |
| | **Total** | Same features as the Mac | **about 3 weeks** | **about 10 weeks** |

"With Claude": I write the code on the Mac. `BB.Core` and its tests can be built and run there; the WPF project compiles there with `EnableWindowsTargeting`. You run each milestone build on a Windows PC and send me screenshots and logs.

---

## 7. Windows-specific lessons (read before changing things)

- **DPI is the #1 pointer bug.**
  - Map 0–1000 → the monitor's *physical* pixels (from the DXGI output description), then → DIPs with that monitor's DPI (`GetDpiForMonitor`).
  - Never use one DPI for all monitors. Test on 100% + 150% side by side.
- **Low-level hooks must return fast.** Windows silently removes a hook that takes longer than about 1 s (`LowLevelHooksTimeout`). Do no work inside the hook; post to a queue.
- **Release the Win key safely.** Send the dummy key (VK 0xE8) before the Win key-up, or Start opens after every Talk.
- **AltGr = Ctrl+Alt** and **Alt+Shift = switch language** on Persian setups. Never use these as BB shortcuts.
- **Transparent WPF windows render in software.** Keep overlays small (cursor window) or short-lived (annotations).
- **SendInput can't reach elevated windows (UIPI).** Detect it and copy instead.
- **Clipboard contention:** another app may hold the clipboard. Retry `OpenClipboard` up to 10× at 15 ms intervals.
- **Child processes:** put `whisper-server.exe` in a Job Object so it dies with BB.
- **Desktop Duplication fails on the secure desktop** (UAC, lock screen) and after display changes. Recreate the duplication on `DXGI_ERROR_ACCESS_LOST`, and fall back to GDI `BitBlt`.
- **Windows.Media.Ocr** only reads languages whose OCR pack is installed and handles Persian poorly. Use it for Latin text and Tesseract `fas` for Arabic-script regions; merge the results by position.
- Everything in the Mac's §7 still applies: the whisper settings, sentence grouping for Persian, voice chunking and safe disposal, and pausing animations when hidden.

---

## 8. Keeping Mac and Windows identical (`shared/`)

To make "exactly the same" stay true after both apps exist:
1. **Move every piece of product text and data out of code into `shared/`:**
   - the base prompt;
   - `agents.json` (names, greetings, colors, training, hand-off examples);
   - built-in skills;
   - `design-tokens.json`;
   - `voices.json`.
   Both apps load these files at startup. The Mac app reads them from `BB.app/Contents/Resources/shared`, Windows from `<install>\shared`.
2. **One change, both apps.** A prompt or buddy tweak is one edit in `shared/` that ships in both.
3. **Golden tests.** `BB.Tests` runs the splitter, tag parser and prompt composer on fixture inputs and compares against expected outputs produced by the Mac code, so behavior can't drift.
4. **Same data formats.** `conversations.json`, skills and settings keys are identical, so a user can move their chats between a Mac and a PC.

---

## 9. Third-party components (Windows additions)

| Component | Use | License |
|---|---|---|
| whisper.cpp (Vulkan / CPU) | speech recognition | MIT |
| sherpa-onnx .NET + ONNX Runtime | voices | Apache-2.0 / MIT |
| Kokoro-82M, Piper Gyro int8 | English voices, Persian backup voice | Apache-2.0, MIT |
| Microsoft Azure Speech | Dilara / Farid (user's key) | Azure terms |
| NAudio | audio capture and playback | MIT |
| CommunityToolkit.Mvvm | MVVM | MIT |
| H.NotifyIcon | tray icon | MIT |
| Vortice.Windows | DXGI / D3D11 interop | MIT |
| Tesseract + tessdata_fast | Persian OCR | Apache-2.0 |
| Vazirmatn | Persian font | SIL OFL 1.1 |
| Inno Setup | installer | Inno Setup license (free, commercial use allowed) |

© 2026 BrainsBalance
