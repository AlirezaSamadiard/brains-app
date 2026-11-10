# BB — Architecture & Developer Guide (macOS)

**BB, the BrainsBalance buddy** is a menu-bar AI assistant for the Mac. It hears you, sees your screen when you ask, answers out loud in English or Persian, flies a pointer to what you need, draws guidance on screen, and writes for you in any app.

This document explains the whole app: how it is built, how the parts fit together, and the exact steps a developer follows to rebuild it from nothing. It covers version **1.5.0**: about 12,700 lines of Swift in 41 files.

---

> **Design:** every screen, color, size, font and animation is specified in `BB-Design/BB-Design.md` (with light/dark screenshots in `BB-Design/screens/`).

## 1. At a glance

| | |
|---|---|
| Platform | macOS 14.2+ (Sonoma and later). Universal binary (Apple Silicon + Intel) |
| Language / UI | Swift 5 · SwiftUI for views · AppKit for windows, overlays, the menu bar, text editing |
| App type | Dock + menu-bar app (`LSUIElement` = false) with one main window |
| Build | `swiftc` from the Command Line Tools + one shell script. **No Xcode project** |
| AI brain | Z.ai GLM (`glm-4.5-flash`, raced with `glm-4.6v-flash`), OpenAI-compatible streaming API, user's own key |
| Speech → text | whisper.cpp server (Metal GPU), `large-v3-turbo-q5_0` model, on-device |
| Text → speech | English: Kokoro on-device (sherpa-onnx). Persian: Microsoft Dilara / Farid via Azure Speech (user's free key), with an on-device backup voice (Piper Gyro int8) when there's no key. Optional ElevenLabs |
| Screen | ScreenCaptureKit screenshots + Apple Vision OCR (on-device) |
| Storage | Plain files in `~/Library/Application Support/BB/` |
| Distribution | Signed `.dmg` (drag to Applications). Two editions: web (~25 MB) and full (~900 MB, all models inside) |

---

## 2. What the user can do (feature → code map)

| Feature | Shortcut | Main code |
|---|---|---|
| **Talk**: ask about the screen, BB answers out loud and points | hold ⌃⌥ | `CompanionManager`, `ZaiAPI`, `SpeechOutputEngine`, `OverlayWindow` |
| **Circle to ask**: draw around something while holding ⌃⌥ | ⌃⌥ + mouse | `PointerGestureTracker` |
| **Dictate**: speech typed at the cursor in any app | hold fn 🌐 | `BuddyDictationManager`, `TextInsertionService` |
| **Write with screen**: "reply that I'll join Friday" | hold ⌥⌘ | `ScreenWriter`, `SkillStore` |
| **Focus area**: BB only looks at a box you draw | ⌥⇧S | `FocusRegionSelection` |
| **Stop** talking any time | Esc / Stop button | `CompanionManager.stopCurrentResponse` |
| Highlight boxes and numbered steps on screen | (from the AI) | `AnnotationOverlay` |
| Chat window with history and typing | menu-bar click | `BuddyMainWindow`, `ConversationStore`, `BBComposerTextEditor` |
| Status pill at the notch | automatic | `NotchIslandController` |
| Settings (9 sections) | in window | `BBSettingsView` |
| Specialist buddies (Marketing, Engineer, Research) | + menu / home picker | `BBAgent`, `ConversationStore.agentForNewConversation` |
| Skills (per-app writing rules) | Settings › Skills | `SkillStore` |

---

## 3. Repository layout

```
BB/                              ← project root
├── BB/                          ← all Swift sources (compiled as one module "BB")
│   ├── App/        BBApp.swift              app entry, AppDelegate, wiring
│   ├── Core/       APIKeyStore, BBHotkeyRouter, BBLog, ZaiAPI, ClaudeAPI,
│   │               CompanionScreenCaptureUtility, ScreenTextReader,
│   │               ConversationStore, WindowPositionManager, ClickyAnalytics,
│   │               AppBundleConfiguration
│   ├── Talk/       CompanionManager (the central brain), PointerGestureTracker,
│   │               BBAgent (specialist buddies + their prompts)
│   ├── Voice/      WhisperTranscriptionProvider, BuddyDictationManager,
│   │               SpeechOutputEngine, LocalVoiceEngine, PersianVoice,
│   │               GaplessSpeechPlayer, transcription providers, audio helpers
│   ├── Overlay/    OverlayWindow (cursor buddy), AnnotationOverlay,
│   │               FocusRegionSelection
│   ├── UI/         BuddyMainWindow, BBSettingsView, OnboardingView,
│   │               NotchIslandController, StatusItemController, BuddyMascotView,
│   │               BBComposerTextEditor, BBTheme, DesignSystem, BBNotifications
│   ├── Writing/    ScreenWriter, SkillStore, TextInsertionService
│   └── Resources/  brain.png, AppIconSource.png, Fonts/Vazirmatn.ttf (+ OFL)
├── vendor/
│   ├── whisper.cpp/            cloned + built by the build script
│   └── sherpa-onnx/            include/c-api.h + lib/*.dylib (universal2)
├── signing/                    self-signed code-signing identity (local only)
├── scripts/
│   ├── build_dmg.sh            the whole build → sign → DMG pipeline
│   └── dmg-background*.png     DMG window art
├── LICENSE-clicky-MIT.txt      credits for borrowed ideas/code (MIT)
└── LICENSE-glide-MIT.txt
```

---

## 4. Architecture

### 4.1 Big picture

```
                ┌──────────────────────── AppDelegate (BBApp.swift) ─────────────────────────┐
                │ creates & owns everything, applies theme, registers fonts, starts engines │
                └───────────────┬───────────────────────┬─────────────────────┬─────────────┘
                                │                       │                     │
                     StatusItemController     BuddyMainWindowManager   NotchIslandController
                       (menu-bar icon)        (chat / settings /        (status pill + Stop)
                                               onboarding window)
                                │                       │                     │
                                └──────────┬────────────┴──────────┬──────────┘
                                           ▼                       ▼
                               ┌──────── CompanionManager (@MainActor, ObservableObject) ───────┐
                               │ voiceState: idle → listening → thinking → speaking            │
                               │ routes hotkeys · runs the AI pipeline · owns overlays         │
                               └──┬─────────┬───────────┬────────────┬───────────┬────────────┘
                                  │         │           │            │           │
                      BBHotkeyRouter  Dictation  ScreenCapture   ZaiAPI     SpeechOutputEngine
                      (CGEvent tap)   Manager    + ScreenText   (SSE)      ├ LocalVoiceEngine (sherpa-onnx)
                                      │          Reader (OCR)              ├ Azure / ElevenLabs
                                      ▼                                     └ GaplessSpeechPlayer
                              WhisperEngineManager                OverlayWindow · AnnotationOverlay
                              (whisper-server child process)      FocusRegionSelection
```

Design rules used everywhere:
- **One central controller.** `CompanionManager` owns state and the pipelines. Views observe it and never call services directly.
- **@MainActor for UI and state.** Heavy work (speech synthesis, OCR, network) runs on background queues or detached tasks.
- **Lazy engines.** Whisper and the voices load only when a shortcut is pressed, and unload after 10 idle minutes. Idle BB uses about 30 MB and almost no CPU.
- **Nothing secret in the app.** Every API key is typed in by the user and stored on their Mac.

### 4.2 The Talk pipeline (hold ⌃⌥, speak, release)

1. **Key down.** `BBHotkeyRouter` (a listen-only `CGEvent` tap on `flagsChanged`) sees ⌃⌥ held and calls `beginVoiceSession`.
   - `WhisperEngineManager.ensureServerRunning()` starts the speech server if it is asleep.
   - `LocalVoiceEngine.preloadVoices()` loads the English voice in the background while the user is still talking.
   - `PointerGestureTracker` starts recording mouse movement for circle-to-ask.
   - The overlay shows a waveform and the notch pill says "Listening".
2. **Recording.** `BuddyDictationManager` captures the microphone with `AVAudioEngine` and converts it to 16 kHz mono PCM.
3. **Key up.**
   - The screenshot starts at once (`startScreenCaptureInBackground`) so it is ready when the transcript is.
   - The audio is POSTed as WAV to the local whisper server (`/inference`, `audio_ctx = max(768, seconds×50+300)`, `beam_size 1`, language auto or locked).
4. **Screen understanding.**
   - `CompanionScreenCaptureUtility` (ScreenCaptureKit) captures every screen as JPEG, or only the focus region (`sourceRect`).
   - `ScreenTextReader` runs Apple Vision OCR and returns each text line with its position on a **0–1000 grid**. The brain model is text-only, so the screen is sent as this text.
   - A circle gesture, if one was drawn, is described as "the user circled the area x1,y1–x2,y2".
5. **AI.** `analyzeWithFallback` races `glm-4.5-flash` and `glm-4.6v-flash`; the first stream to produce text wins and the other is cancelled.
   - Error 1305 (overloaded) is retried.
   - Error 1113 (no balance) falls back to the other model.
   - The system prompt (`companionVoiceResponseSystemPrompt`) makes BB talk like a friend, answer in the user's language and use casual Persian. It also tells BB to put **`[POINT:x,y:label:screenN]` first**, followed by optional `[BOX:x1,y1,x2,y2:label]` and `[STEP:n:x,y:label]` tags.
6. **Point and draw early.** As soon as the POINT tag arrives in the stream, its 0–1000 coordinates are mapped to screen points. The blue triangle flies there before any speech starts, and `AnnotationOverlay` draws the boxes and steps.
7. **Speak while streaming.**
   - `StreamingSentenceSplitter` strips the tags and emits finished sentences.
   - English is cut at sentence ends and at long commas.
   - Persian is never cut at commas: the first sentence (≥20 characters) is emitted at once, then sentences are grouped into ≥100-character pieces so the intonation flows.
   - Each piece is synthesized in parallel with playback, and `GaplessSpeechPlayer` (`AVAudioEngine` + `AVAudioPlayerNode`) queues the PCM buffers back to back with no gaps.
8. **Save.** The turn is stored as text in `ConversationStore`, and the window chat updates live.
9. **Stop.** Esc or the Stop button cancels the AI task, clears the speech queue and shows "Stopped".

### 4.2.1 Specialist buddies (`BBAgent.swift`)

Each chat belongs to one buddy: `BuddyConversation.agentID` (optional, so older chats load as BB). A new chat uses `ConversationStore.agentForNewConversation`, chosen from the home-screen picker or the sidebar + menu and remembered as `bbLastAgent`. The voice shortcut talks to the open chat's buddy (`ConversationStore.activeAgent`).

`BBAgent.composedSystemPrompt(basePrompt:isVoice:)` builds each specialist's prompt:
1. **Scope header first**, so it overrides BB's general "help with anything": identity, the one job, and a strict hand-off rule. Outside that job the buddy names the right buddy in under 40 words and stops. A few-shot example is included.
2. **BB's base prompt**: voice style and the POINT / BOX / STEP tags.
3. **Role training**: tasks, stacks and working style, plus BrainsBalance company and brand context.
4. **Formatting**: spoken turns stay short; typed turns may use headings, lists and fenced code, which the chat renders with `ChatMessageTextView` / `CodeBlockView` (Copy button).
5. **Closing reminder** of the scope.

Tested against `glm-4.5-flash`: in-scope requests are answered, and out-of-scope ones (code to Marketing, posts to Engineer or Research, Persian included) get a clean hand-off.

### 4.3 The other modes

- **Dictate (fn).** Whisper transcript → `TextInsertionService`. It saves the clipboard, puts the text on it, sends ⌘V via `CGEvent`, then restores the clipboard. If the user switched apps meanwhile, the text is only copied.
- **Write (⌥⌘).** Transcript + screenshot OCR + matching skills (`SkillStore`, matched by front-app name) → GLM writes the finished text → inserted at the cursor.
- **Focus area (⌥⇧S).**
  - Registered with Carbon `RegisterEventHotKey`.
  - The user drags a box on a full-screen selection window (Esc cancels; clicks don't).
  - A dashed outline stays visible, and later captures use only that rectangle.
  - Press ⌥⇧S again to clear it.
- **Circle to ask.** `PointerGestureTracker` records mouse points while ⌃⌥ is held. A loop or scribble gives a bounding box (BB explains that area); otherwise the point under the cursor is "this". If the user says nothing, BB still explains what was circled.

### 4.4 Overlays (system-wide drawing)

- One borderless, transparent, click-through `NSWindow` per screen at `.screenSaver` level, with `canJoinAllSpaces` and `fullScreenAuxiliary`.
- `OverlayWindow`:
  - Draws the triangle cursor in the chosen `BBCursorColor` (blue, red, green, purple, yellow, black) next to the real mouse.
  - Mouse tracking is event-driven and throttled to 60 Hz.
  - Animations pause whenever nothing is visible.
  - It also draws the gesture trail and the listening waveform / thinking spinner.
- `AnnotationOverlay` draws the highlight boxes and numbered steps from the AI tags.
- `NotchIslandController` draws a black pill wrapping the notch. It appears only while BB is busy, contains a clickable Stop button, and its window is sized to the pill so it never blocks the menu bar.

### 4.5 UI layer

- **`BuddyMainWindow`** contains:
  - a sidebar with conversations, search and the theme toggle;
  - a hero view (brain mascot, greeting, mode chips, voice-pack status);
  - the chat view, with RTL-aware bubbles and the Vazirmatn font for Persian;
  - the composer.
- **`BBComposerTextEditor`**: an `NSTextView` with natural writing direction per paragraph, so mixed Persian/English text works. Enter sends; Shift+Enter adds a new line.
- **`BBSettingsView`**: a two-column panel with nine sections: General, AI, Voice, Microphone, Shortcuts, Cursor, Screen, Skills and Privacy. It uses the `SettingsCard`, `SettingsRow` and `SettingsPillButton` components. The Voice section has the English picker (Bella/Michael), the Persian picker (Dilara/Farid cards with ▶ sample) and the Azure key fields.
- **`OnboardingView`**: meet BB → permissions (Accessibility, Screen Recording, Microphone) → paste the Z.ai key → learn the shortcuts.
- **`BBTheme`**:
  - `BBAppearance` (System/Light/Dark);
  - adaptive color tokens in `BuddyWindowPalette`;
  - brand buttons (black on light, white on dark);
  - `BBFonts` (a Vazirmatn cascade, so Persian letters use Vazirmatn and Latin ones the system font).
- **`BuddyMascotView`**: the brain glyph used as a template mask, with mood animations (breathing, rings, shimmer, bounce) that run in Core Animation and pause when idle or hidden.

### 4.6 Speech recognition: `WhisperTranscriptionProvider.swift`

- **Server.** `whisper-server` (built from whisper.cpp with Metal) ships inside `Contents/Resources`. `WhisperEngineManager` starts it on a free localhost port:
  ```
  -m <model> --host 127.0.0.1 --port <free> -l auto -nt -t <4…8 threads>
  ```
- **Model.** `ggml-large-v3-turbo-q5_0.bin` (~550 MB, MIT). It is loaded from `Resources/Models` (full edition), otherwise downloaded once from `huggingface.co/ggerganov/whisper.cpp`.
- **Lifecycle.** The server starts on the first shortcut press and shuts down after 10 idle minutes. Orphan servers are killed at launch, and SIGTERM / quit stop it cleanly.
- **Fallbacks.** Apple Speech (English only; macOS has no Persian) and AssemblyAI streaming if the user adds a key.

### 4.7 Speech output: `SpeechOutputEngine`, `LocalVoiceEngine`, `PersianVoice`

Persian: **only** Microsoft's neural **Dilara** (female) or **Farid** (male), via Azure Speech REST (`https://<region>.tts.speech.microsoft.com/cognitiveservices/v1`, SSML, `audio-24khz-48kbitrate-mono-mp3`) with the user's own free F0 key (500,000 characters a month). The choice is stored as `bbPersianVoice` (see `PersianVoice.swift`). Without a key, Persian is spoken by a small on-device **backup voice**: Piper `vits-piper-fa_IR-gyro-medium-int8` (MIT, ~19 MB download, ~38 MB unpacked, `length_scale` 1.0). It downloads with the voice pack, and older installs fetch it automatically at launch. The home screen shows a banner that opens Settings › Voice so the user can unlock Dilara and Farid.

English, per sentence:
1. **Azure Speech** (Ava / Andrew Multilingual), if a key exists.
2. **On-device Kokoro-82M v0.19** (Apache-2.0, 353 MB): Bella = sid 1, Michael = sid 6. It runs through the sherpa-onnx C API, called from Swift via `-import-objc-header c-api.h`. It is downloaded from `github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/kokoro-en-v0_19.tar.bz2`, or bundled in the full edition.
3. **ElevenLabs**, if a key exists.
4. **macOS system voice**.

On-device engine details:
- **Threading.** All synthesis runs on one serial queue, because the engine is not thread-safe.
- **Input safety.** Text is cut into chunks of 200 characters or fewer, because over-long input makes the model abort in C++.
- **Edge silence.** Each clip keeps 30 ms of lead and 90 ms of tail, so sentences join naturally.
- **Speed.** Plays at 1.05×.
- **Quit safety.** On quit, `shutDownForTermination()` waits for the current sentence before freeing the engine.
- Earlier versions also shipped on-device Persian voices (Matcha Khadijah/Musa, Piper Gyro/Amir/Ganji, Haaniye). They were removed in 1.4 to keep the app small; 1.4.1 added back only the tiny Gyro int8 as the no-key backup.

### 4.8 AI clients

- **`ZaiAPI`**: POST `https://api.z.ai/api/paas/v4/chat/completions` with `stream: true` (SSE). It parses `choices[0].delta.content` and reports the time to first token. GLM coordinates are on a 0–1000 grid (`usesNormalizedThousandCoordinates`).
- **`ClaudeAPI`**: the same call shape, kept so the brain can switch to Claude later. Replace the model list in `CompanionManager.racedFreeModelIDs` and the client type.

### 4.9 Storage, privacy and security

| What | Where |
|---|---|
| API keys | `~/Library/Application Support/BB/keys.json`, mode **0600**, unlocked once per launch with **Touch ID** (`LocalAuthentication`) |
| Chat history (text only) | `…/BB/conversations.json`. Can be turned off or wiped |
| Skills | `…/BB/Skills/*.md` (front-matter: `name`, `apps`) |
| Speech model | `…/BB/models/` |
| English voice | `…/BB/voices/` (the full edition reads `BB.app/Contents/Resources/Voices` first) |
| Log | `~/Library/Logs/BB/BB.log` (every `print`, rotated at 2 MB, keys never printed) |
| Settings | `UserDefaults` (`bbAppearance`, `bbCursorColor`, `buddyVoiceGender`, `bbPersianVoice`, `buddyListeningLanguage`, …) |

Privacy rules:
- Screenshots are taken **only** on a shortcut press, never stored, and only the OCR text leaves the Mac.
- Audio never leaves the Mac in the default setup.
- Analytics are local and redacted.

**Permissions:** Accessibility (event tap, ⌘V insertion, window resizing), Screen Recording (ScreenCaptureKit), Microphone. They are polled every 10 s until granted, and the UI gives each one a recovery path.

---

## 5. Build it from zero: the developer path

### 5.1 Prerequisites

1. A Mac with macOS 14.2+ (Apple Silicon recommended).
2. Command Line Tools: `xcode-select --install`. Full Xcode is optional.
   - **Gotcha:** the macOS 27 SDK's SwiftUI needs a macro plugin that ships only with full Xcode, so the build script picks `MacOSX26.5.sdk` (or 26 / 15.2) from the Command Line Tools.
3. `cmake` (`brew install cmake`) and `git`.
4. About 3 GB of free disk space.

### 5.2 Get the native engines

**whisper.cpp** (the build script does this automatically):

```bash
git clone --depth 1 https://github.com/ggml-org/whisper.cpp.git vendor/whisper.cpp
cmake -S vendor/whisper.cpp -B vendor/whisper.cpp/build -DCMAKE_BUILD_TYPE=Release -DGGML_METAL=ON -DGGML_METAL_EMBED_LIBRARY=ON -DBUILD_SHARED_LIBS=OFF -DCMAKE_OSX_ARCHITECTURES=arm64
cmake --build vendor/whisper.cpp/build --config Release -j 8 --target whisper-server
```

**sherpa-onnx v1.13.8.** Download `sherpa-onnx-v1.13.8-osx-universal2-shared-lib.tar.bz2` from the sherpa-onnx GitHub releases, then copy:
- `include/sherpa-onnx/c-api/c-api.h` → `vendor/sherpa-onnx/include/c-api.h`
- `lib/libsherpa-onnx-c-api.dylib` and `lib/libonnxruntime.dylib` → `vendor/sherpa-onnx/lib/`

### 5.3 Create a stable signing identity (once)

macOS ties permissions (Accessibility, Screen Recording, Microphone) to the app's code signature. With ad-hoc signing, every update looks like a new app and users must grant everything again. A self-signed certificate with a fixed name keeps the permissions across updates. For public distribution without Gatekeeper warnings, use a paid **Apple Developer ID** and notarize instead (see 5.6).

```bash
cd signing
openssl req -x509 -newkey rsa:2048 -nodes -days 3650 -config cert.cnf -keyout key.pem -out cert.pem
openssl pkcs12 -export -inkey key.pem -in cert.pem -out bb-signing.p12 -passout pass:<choose>
security create-keychain -p <keychain-password> bb-signing.keychain-db
security import bb-signing.p12 -k bb-signing.keychain-db -P <choose> -T /usr/bin/codesign
security set-key-partition-list -S apple-tool:,apple: -s -k <keychain-password> bb-signing.keychain-db
```

`cert.cnf` sets `CN = BB Local Code Signing`, `keyUsage = digitalSignature` and `extendedKeyUsage = codeSigning`. The build script unlocks this keychain and signs with it, and falls back to ad-hoc if it is missing.

### 5.4 Build

```bash
./scripts/build_dmg.sh
```

That command produces `build/BB.dmg`, the web edition. Its first run downloads the models.

```bash
FULL_EDITION=1 ./scripts/build_dmg.sh
```

That command produces `build/BB-Full.dmg`, with the Whisper model and every voice inside. They must already be in `~/Library/Application Support/BB/`, so run the app once and download them first.

What the script does:
1. Compiles every `BB/*/*.swift` file twice, for arm64 and x86_64:
   ```
   swiftc -O -target <arch>-apple-macos14.2 -sdk <SDK> -parse-as-library -swift-version 5 -module-name BB -import-objc-header vendor/sherpa-onnx/include/c-api.h -L vendor/sherpa-onnx/lib -lsherpa-onnx-c-api -Xlinker -rpath -Xlinker @executable_path/../Frameworks BB/*/*.swift
   ```
   Then `lipo` joins them into one universal binary.
2. Builds the `.app` bundle:
   - `Contents/MacOS/BB`
   - `Resources/` (whisper-server, AppIcon.icns made with `iconutil` from `AppIconSource.png`, brain.png, Vazirmatn)
   - `Frameworks/` (the two dylibs)
   - `Info.plist`: `LSUIElement`, `LSMinimumSystemVersion 14.2`, the microphone, screen-capture and speech usage strings, and the bundle ID `com.brainsbalance.bb`
3. Signs with the hardened runtime: the dylibs, the whisper-server, then the app. The entitlements are `device.audio-input`, `network.client` and `cs.disable-library-validation` (needed for the bundled dylibs).
4. Builds the DMG:
   - stage the app next to an `/Applications` link;
   - add the Retina background;
   - lay out the window with Finder AppleScript;
   - compress to UDZO with `hdiutil`.

### 5.5 Run and debug

- Install: `ditto build/app.noindex/BB.app /Applications/BB.app && open /Applications/BB.app`.
- Logs: `tail -f ~/Library/Logs/BB/BB.log`. Every stage logs its timing: transcription, time to first token, voice synthesis.
- Quit: menu-bar right-click → Quit, or `pkill -x BB`.
- Type-check fast without building: run the same `swiftc` line with `-typecheck`.
- To render views without the app, compile the sources with a small `@main` harness that hosts views in an `NSHostingView` and writes PNGs. **Never point a harness at the real `Application Support/BB` data.**

### 5.6 Release checklist

1. Bump `APP_VERSION` in `scripts/build_dmg.sh`.
2. Build both editions and install the full one locally.
3. Smoke test:
   - ⌃⌥ question in English and in Persian;
   - circle-to-ask;
   - fn dictation into Notes;
   - ⌥⌘ write;
   - ⌥⇧S focus;
   - Esc / Stop;
   - the Dilara and Farid samples (needs an Azure key);
   - light and dark themes.
4. Publish `BB.dmg` on the website. Users who see "can't verify" go to System Settings › Privacy & Security › Open Anyway.
5. Optional, recommended: an Apple Developer ID ($99/yr) with `codesign --options runtime --timestamp`, then `xcrun notarytool submit … --wait` and `xcrun stapler staple BB.dmg`. This removes the warning.

---

## 6. Rebuilding BB step by step (suggested order for a new team)

1. **Skeleton:** a menu-bar app (`NSStatusItem`), `LSUIElement`, the main SwiftUI window, theme tokens, the build script.
2. **Keys and onboarding:** `APIKeyStore` (0600 file + Touch ID), the permissions flow.
3. **Brain:** `ZaiAPI` streaming plus a chat window with `ConversationStore`. Typed questions work end to end.
4. **Ears:** build whisper-server, `WhisperEngineManager`, `BuddyDictationManager`, the `BBHotkeyRouter` event tap. Hold ⌃⌥ → transcript.
5. **Eyes:** ScreenCaptureKit capture + Vision OCR → text grid for the model.
6. **Pointer:** overlay windows, the triangle cursor, POINT-tag parsing, coordinate mapping (0–1000 → points, multi-screen), the fly animation.
7. **Voice:** sherpa-onnx + Kokoro for English, Azure Dilara/Farid for Persian, the sentence splitter, the gapless player, Stop.
8. **Extras:** dictation insertion, write mode + skills, focus area, circle-to-ask, BOX/STEP annotations, the notch island, settings.
9. **Polish:**
   - performance (pause hidden animations, throttle mouse tracking, lazy engines, idle unload);
   - RTL text editor;
   - the DMG.

---

## 7. Hard-won lessons (read before changing things)

- **Whisper:**
  - Never send `temperature=0.0` to the whisper server; it made results worse.
  - Keep `audio_ctx` at 768 or more; lower values garble the text.
- **Model choice:** the free `glm-4.5-flash` is text-only, so the screen goes in as OCR text with coordinates.
- **Persian speech:**
  - Splitting at commas destroys the intonation, so group whole sentences.
  - Grouping whole sentences also keeps Azure's Persian prosody natural.
- **Voice engine safety:**
  - Over-long input crashes the voice engines: keep the 200-character chunks.
  - Free the engines only on their own queue, after the current sentence.
- **Signing:** ad-hoc signing resets the macOS permissions on every update. Keep the stable identity.
- **Battery and CPU:** SwiftUI `repeatForever` animations, 60 Hz timers and needless `@Published` reassignments burned 10%+ CPU while idle. Animate with Core Animation and pause anything that isn't visible.
- **RTL bubbles:** in a right-to-left layout, a Persian bubble needs `.multilineTextAlignment(.leading)` to sit on the right.

---

## 8. Third-party components and licenses

| Component | Use | License |
|---|---|---|
| whisper.cpp + large-v3-turbo | speech recognition | MIT |
| sherpa-onnx, ONNX Runtime | voice engine | Apache-2.0 / MIT |
| Kokoro-82M | English voices | Apache-2.0 |
| Microsoft Azure Speech (Dilara / Farid) | Persian voices (user's own key) | Azure terms |
| Piper fa_IR Gyro (int8) | Persian backup voice | MIT |
| Vazirmatn | Persian font | SIL OFL 1.1 |
| Clicky, Glide | ideas / snippets (notch shape, overlay) | MIT (licenses in repo root) |
| HeyClicky | product inspiration only (no code) | — |

---

## 9. Porting to Windows (summary)

Most of BB's "smart" parts are already cross-platform C/C++: whisper.cpp, sherpa-onnx and the voice models, and the Z.ai HTTP API. What has to be rewritten is the Mac-specific shell around them.

| macOS piece | Windows equivalent |
|---|---|
| Swift + SwiftUI/AppKit | C# .NET 8 + WPF (or WinUI 3) |
| Menu-bar `NSStatusItem` | System-tray `NotifyIcon` |
| `CGEvent` tap hotkeys (⌃⌥, fn, ⌥⌘) | `SetWindowsHookEx(WH_KEYBOARD_LL)`. The fn key isn't visible on Windows, so use another key such as Right-Alt or Ctrl+Win |
| Carbon hotkey ⌥⇧S | `RegisterHotKey` |
| ScreenCaptureKit | Windows.Graphics.Capture / DXGI Desktop Duplication |
| Apple Vision OCR | Windows.Media.Ocr (check Persian support) or Tesseract `fas` |
| Click-through overlay windows | Layered topmost windows (`WS_EX_LAYERED \| WS_EX_TRANSPARENT \| WS_EX_TOOLWINDOW`), one per monitor, DPI-aware |
| Notch island | Top-center pill window |
| whisper-server + Metal | whisper-server.exe + CUDA / Vulkan / CPU |
| sherpa-onnx dylibs | sherpa-onnx .dll (official Windows builds) |
| AVAudioEngine mic and gapless player | NAudio (WASAPI) |
| ⌘V text insertion | Clipboard + `SendInput` Ctrl+V |
| Touch ID + 0600 file | Windows Hello + DPAPI-encrypted file in `%APPDATA%\BB` |
| NSTextView RTL editor | WPF `TextBox`/`RichTextBox` with `FlowDirection` per paragraph |
| DMG + self-signed | MSIX or Inno Setup installer + Authenticode signing (Azure Trusted Signing or an OV/EV certificate) to avoid SmartScreen warnings |

The prompts, model choices, coordinate math, sentence splitter, skills format and storage layout carry over unchanged.

© 2026 BrainsBalance
