# BB — UI/UX Design Specification

**This is the design source of truth for BB on every platform.** The Mac app (version 1.5) is the reference. The Windows app must match it screen for screen, pixel for pixel, word for word. Any difference has to be listed in §13, "Allowed platform differences".

Reference screenshots of every screen in light and dark are in `screens/`. Brand files (app icon, BB avatar, Vazirmatn font) are in `assets/`. All sizes are in **points / DIPs**, which equal pixels at 100% scaling (on Windows, WPF units are already DIPs).

---

## 1. Design principles

1. **Calm, smart, trustworthy.** Neutral greys, one ink color, generous space. No loud gradients except BB's brain and the buddy avatars.
2. **Brand ink.** Primary actions are **black on light** and **white on dark**. There is no blue "accent button": the brand is monochrome.
3. **Quiet until needed.** Overlays, the status pill and annotations appear only while BB is doing something, then disappear.
4. **Bilingual by design.** Every text surface supports Persian (right-to-left, Vazirmatn) and English (left-to-right) and mixed lines.
5. **Light on the machine.** Animations run only while visible.

---

## 2. Color system

### 2.1 Window palette (`BuddyWindowPalette`): light / dark

| Token | Light | Dark | Used for |
|---|---|---|---|
| `windowBackground` | `#F6F6F8` | `#0E0E10` | main window, settings content |
| `sidebarBackground` | `#EDEDF1` | `#18181B` | chat sidebar, settings sidebar |
| `cardBackground` | `#FFFFFF` | `#1F1F23` | cards, composer, assistant bubbles, mode chips |
| `textPrimary` | `#111114` | `#F2F2F5` | titles, body |
| `textSecondary` | `#52525C` | `#A1A1AA` | subtitles, secondary labels |
| `textTertiary` | `#8A8A96` | `#6B6B75` | hints, timestamps, placeholders, group labels |
| `pillTop` → `pillBottom` | `#2A2A31` → `#0B0B0E` | `#FFFFFF` → `#DCDCE3` | primary button gradient (top → bottom) |
| `buttonLabel` | `#FFFFFF` | `#0B0B0E` | text and icons on primary buttons |
| `accentText` | `#111114` | `#FFFFFF` | links, banner actions, selected icons |
| `userBubble` | `#111114` | `#F2F2F5` | user chat bubble |
| `userBubbleText` | `#FFFFFF` | `#0B0B0E` | user bubble text |
| `rowSelected` | black 7% | white 7% | selected sidebar row |
| `rowHover` | black 4% | white 4% | hovered row |
| `hairline` | black 9% | white 7% | 1 px dividers and borders |
| `subtleFill` | black 5% | white 6% | chips, key caps, search field, secondary buttons |
| `subtleFillStrong` | black 9% | white 10% | hovered pills, disabled send button |
| `subtleStroke` | black 12% | white 14% | pill outlines, hovered borders |
| `buttonGlow` | black 25% | white 25% | primary button glow (shadow) |

Window chrome backgrounds are the same values as `windowBackground`.

### 2.2 Status colors

| Token | Hex | Used for |
|---|---|---|
| success | `#34D399` | "Granted", "listening ready" (85% opacity) |
| warning | `#FFB224` | warning icons |
| warningText | `#F1A10D` | warning and error messages |
| destructive | `#E5484D` | destructive confirmations |

### 2.3 Buddy colors

| Buddy | Color | Badge icon |
|---|---|---|
| BB | `#6E7BFF` | none |
| Marketing Buddy | `#FF7A59` | megaphone |
| Engineer Buddy | `#2FB879` | `</>` |
| Research Buddy | `#3D9BFF` | magnifying glass |

### 2.4 Cursor colors (user choice, Settings › Cursor)

| Name | Color | Glow | Label text on it |
|---|---|---|---|
| Blue (default) | `#3380FF` | same as color | white |
| Red | `#FF3B4E` | same | white |
| Green | `#22C55E` | same | white |
| Purple | `#A855F7` | same | white |
| Yellow | `#F5B400` | same | `#1A1400` |
| Black | `#111114` | white 90% (so it shows on dark screens) | white |

The cursor color also colors the gesture trail, the annotation boxes and steps, and the focus-area outline.

### 2.5 Mascot palette (brain)

| Token | Light | Dark |
|---|---|---|
| avatarTop → avatarBottom (gradient) | `#26262E` → `#3A3A44` | `#FFFFFF` → `#E4E4EC` |
| brainGlow | `#8C8CB0` | `#7E8CFF` |
| Fixed accents | bodyTop `#B9A8FF`, bodyBottom `#4C8DFF`, glow `#7E8CFF` | same |

### 2.6 Code blocks (same in both themes)

Background `#16161A`, text `#E6E6EA`, the Copy label in white at 70%.

---

## 3. Typography

| Role | Mac font | Windows font | Size / weight |
|---|---|---|---|
| UI text (Latin) | SF Pro (system) | **Segoe UI Variable** | see scale |
| Persian text | **Vazirmatn** (bundled) | **Vazirmatn** (bundled) | same size as surrounding text |
| Keys and shortcut chips | SF Pro Rounded | Segoe UI Variable Semibold | 10–11 bold |
| Code | SF Mono | **Cascadia Mono** | 12 |

**Persian font rule (both platforms).** Any character in Unicode 0600–06FF, FB50–FDFF or FE70–FEFF renders in Vazirmatn; everything else uses the system font.
- Mac: a font cascade list.
- Windows: a `CompositeFont` with those ranges mapped to Vazirmatn.

Mixed lines such as "Ask BB anything… · هر سوالی داری بپرس" must show both scripts in their own font.

**Type scale (pt):**

| Use | Size | Weight |
|---|---|---|
| Onboarding hero title "Hi, I'm BB." | 30 | Bold |
| Home greeting "Afternoon, Alireza." | 24 | Bold |
| Onboarding step title | 24 | Bold |
| Settings section title | 22 | Bold |
| Settings sidebar "Settings" | 17 | Bold |
| Sidebar app name "BB" | 15 | Bold |
| Onboarding body | 15 | Regular |
| Chat message, composer, home subtitle | 14 | Regular |
| Mic pill, primary buttons, conversation header name | 14 | Semibold |
| Settings row title, sidebar row title, settings subtitle line | 13 | Semibold / Medium / Regular |
| Buddy picker label, mode chip label, banners, Back | 12–13 | Semibold |
| Sidebar preview text, chat greeting bubbles | 12–13 | Regular |
| Row subtitles, timestamps, hints | 11 | Regular |
| Group labels ("APPEARANCE", "BB", "WORK") | 10 | Semibold, **uppercase, letter-spacing 0.8** |

Line spacing in chat bubbles is +3 pt.

---

## 4. Shape, spacing and elevation

- **Corner radii:**
  - 18 (composer);
  - 16 (chat bubbles);
  - 14 (greeting bubbles, cursor swatches);
  - 12 (cards, onboarding rows);
  - 10 (sidebar rows, code blocks, annotation boxes, focus outline);
  - 9 (settings sidebar rows, icon tiles);
  - 8 (search field, small square buttons);
  - 6 (key caps);
  - 5 (keys inside mode chips);
  - **capsule** (pills, chips, buttons, buddy picker).
- **Spacing scale:** 4, 8, 12, 16, 20, 24, 32. Cards have 16 inner padding; settings rows 16 horizontal × 12 vertical; sections stack 18 apart.
- **Borders:** 1 px `hairline`. Selected states use a 1.5–2 px colored stroke.
- **Shadows:**
  - Primary pill: glow `buttonGlow`, radius 10, or 16 on hover.
  - Cursor triangle: glow in the cursor color, radius 8, rising to about 14 in flight.
  - No other drop shadows.
- **Hover:** row fill `rowHover`; pills switch to `subtleFillStrong`; the mic pill scales to 1.03 (0.15 s ease-out).
- **Pointer:** every clickable element shows the hand cursor (Windows: `Cursor="Hand"`).

---

## 5. Motion

| Animation | Spec |
|---|---|
| Standard transitions | ease-out 0.15 s (hover), 0.22 s (step changes) |
| Sidebar hide / show | slide from left, ease-out 0.18 s |
| Settings open / close | cross-fade 0.15 s |
| Onboarding page dots | spring (response 0.3); current dot 28×6, others 8×6 |
| Status pill content changes | spring (response 0.3, damping 0.8) |
| Cursor follow | spring (response 0.2, damping 0.6), offset **+35 x, +25 y** from the real mouse |
| Cursor flight to a target | quadratic Bézier arc (control point = midpoint raised by `min(distance×0.2, 80)`); duration `clamp(distance/800, 0.6, 1.4)` s; smoothstep easing `3t²−2t³`; the triangle rotates to face its direction of travel; scale pulses to 1.3× mid-flight |
| Pointing | the triangle holds on the target with its label bubble (typed in letter by letter) for 3 s, fades over 0.5 s, then flies back |
| Annotations | fade and scale in from 0.98 over 0.22 s; boxes pulse their glow (0.9 s ease-in-out, repeating) |
| Mascot idle | breathing scale ±3% (sin, about 3 s period), glow 45–60% |
| Mascot listening | 2 expanding rings (stroke = brainGlow at 70% fading out, width 0.9→1.45× the size, plus the mic level) |
| Mascot thinking | 3 dots blinking in sequence (6 Hz, staggered 0.9 rad) plus a moving shine |
| Mascot talking | bounce up to 6%, driven by the voice rhythm |
| Rule | **every animation stops when its view is hidden or the window is closed** |

---

## 6. App icon, menu bar and tray

### Brains character
The app is called **Brains** everywhere users see it (window, menus, Dock, installer, prompts; Persian «برینز»). The executable and data folders keep the internal name "BB" so existing chats, keys and settings carry over. Brains is shown as a friendly 3D professor: bald head with curly black hair at the sides, round tortoiseshell glasses, a big curled golden mustache held with both hands, light-blue shirt, red tie and navy suspenders (`assets/character-full.png`, cut out on transparency; original `assets/avatar-original.jpg`).
- **Home screen and welcome:** head and shoulders (`assets/character-bust.png`) at 1.42× the mascot size (home: mascot 140 in a 210×220 frame, raised so his hands and tie show above the mic button), with a soft shadow. He breathes when idle, grows slightly with your voice while listening, bounces while talking; listening rings and thinking dots appear around him.
- **Buddy avatars (BB, Marketing, Engineer, Research):** head to chest (`assets/character-avatar.png`, mustache and tie visible) on each buddy's color; specialists keep their white job badge.
- **Tiny sizes (chat avatar, status pill):** his face in a circle (`assets/character-face.png`).
- The app icon is the Brains wordmark. The **menu-bar / tray icon is a "B" badge**: a solid circle with the B cut out (B for Brains), black/white to follow the menu bar or taskbar.

### BB avatar
BB's character is a soft, smiling white blob with two little hands and three "hello" lines (`assets/avatar-original.png`). In the app it's used as a shape (`assets/brain-glyph.png`, alpha = shape, face cut out): filled white → `#E4E4EC` in dark mode and ink `#26262E` → `#3A3A44` in light mode, so it reads in both themes.


- **App icon:** `assets/app-icon-1024.png`, a white rounded square with the black "Brains" wordmark. Windows needs an `.ico` with 16, 24, 32, 48, 64 and 256 px sizes.
- **Mac menu-bar icon:** a "B" badge (circle with the B cut out) as a template image (auto light/dark), 18 pt.
- **Windows tray icon:** the same "B" badge as a white (dark taskbar) or black (light taskbar) 16×16 / 32×32 icon, switched when the Windows theme changes.
- **Click:** opens or closes the main window.
- **Right-click menu, in this order:**
  1. Open BB
  2. Select an Area to Focus On (shortcut shown)
  3. Look at the Whole Screen Again (only when an area is active)
  4. Settings…
  5. separator
  6. a disabled line: "Talk ⌃⌥ · Dictate fn · Write ⌥⌘ · Stop Esc" (Windows: "Talk Ctrl+Win · Dictate Right Ctrl · Write Alt+Win · Stop Esc")
  7. separator
  8. Quit BB

---

## 7. Main window

Screenshots: `screens/01-home-*.png`, `screens/02-home-engineer-selected-*.png`.

### 7.1 Frame

- Default **1020 × 660**, minimum **780 × 520**; the size and position are remembered.
- The content runs under the title bar.
- **Mac:** traffic lights at the top-left; no visible title; drag the window by its background.
- **Windows:** no system title bar. The caption buttons (– □ ✕) sit in the top-right corner, 46 px wide each, and the top 36 px of the window drag it. Mica on Windows 11 with `windowBackground` on top, so the colors stay exact.

### 7.2 Sidebar (272 wide, `sidebarBackground`, 1 px `hairline` on the right edge)

From top to bottom:

1. **Logo row.**
   - Top padding 40 on the Mac (below the traffic lights); 16 on Windows.
   - Horizontal padding 16.
   - Content: the app icon at 30×30, then "BB" (15 bold), a spacer, and the **BrainsBalance pill**.
   - The pill: sparkles icon plus "BrainsBalance" (11 bold, `buttonLabel`), height 24, padding 10, capsule. Fill is the `pillTop → pillBottom` gradient with a `buttonGlow` shadow (radius 6) and a 1 px `subtleStroke` outline.
2. **Search row.**
   - Padding 12 horizontal, 14 top, 10 bottom; items 8 apart.
   - The hide-sidebar button: `sidebar.left` icon, 30×30.
   - The search field: height 30, radius 8, `subtleFill`, a magnifying glass (12), and "Search" (13).
   - The **+** button: 30×30, radius 8, `subtleFill`. Clicking it opens a menu: "New chat with BB / Marketing Buddy / Engineer Buddy / Research Buddy", each with its icon.
3. **Conversation list.** Scrolls; 8 side padding; rows 2 apart.
   - Each row: padding 8. Left is the **buddy avatar** (36). Then the title (13 semibold, 1 line) with the relative time on the right (11 tertiary), and the preview (12 secondary, 1 line).
   - Selected rows use `rowSelected`, hovered rows `rowHover`, both radius 10.
   - Right-click → "Delete chat".
   - Empty state: "No chats yet.\nHold Control + Option to start talking." (12 tertiary, centered, 30 from the top).
4. **Tool pills.** "Select area" (viewfinder icon; reads "Area on" when active) and "Settings" (sliders icon). Height 30, padding 12, capsule, `subtleFill`, `subtleFillStrong` on hover, 11–12 semibold secondary.
5. A **1 px hairline**.
6. **User row** (padding 16 × 12):
   - avatar: a 30 circle with the mascot gradient (`#B9A8FF` → `#4C8DFF`) and white initials (12 bold);
   - name (13 semibold) above the model name "GLM-4.5 Flash · free" (11 tertiary);
   - the **theme toggle** (Auto ◐ → Light ☀ → Dark ☾, 26×26) and the gear (14).

### 7.3 Home hero (no chat open)

Vertically centered, with the composer pinned to the bottom:

1. **Mascot**: the brain at 120, in a 180×170 frame, raised 26 so it overlaps the mic pill.
2. **Mic pill**, centered under the mascot:
   - height 44, padding 22, capsule, the `pillTop → pillBottom` gradient, a `buttonGlow` glow (10, or 16 on hover) and a 1.5 `subtleStroke` outline;
   - content: a mic icon (13) and the text (14 semibold, `buttonLabel`);
   - text by state: idle "Hi, how can I help ^_^?", listening "Listening… click to send", thinking "Thinking…", talking "Talking — click to stop".
3. **Greeting**, 26 below: "{Morning | Afternoon | Evening | Late night}, {first name}." (24 bold). The periods are 5–12, 12–17, 17–22, then late night.
4. **Subtitle**, 8 below (14 secondary, centered):
   - with BB selected: "Hold Control + Option and tell me what to take off your plate.";
   - with a specialist: "{Buddy} is ready — {tagline in lowercase}. Type below or hold Control + Option."
5. **Buddy picker**, 18 below: four capsules 10 apart. Each is height 36, left padding 6, right padding 12, a 26 avatar and the name (12 semibold).
   - Selected: fill is the buddy color at 18% with a 1.5 stroke in the buddy color.
   - Otherwise `subtleFill`, or `subtleFillStrong` on hover. A tooltip shows the tagline.
6. **Mode chips**, 22 below: Talk / Dictate / Write, 10 apart.
   - Each chip: height 32, padding 12, capsule, `cardBackground` with a 1 px hairline.
   - Content: an icon (11, `accentText`), the title (12 semibold), then a key cap (11 bold rounded, tertiary, `subtleFill`, radius 5, height 20).
7. **Status lines**, 16 / 8 / 8 below; each is an icon and 12 semibold `accentText` text, clickable:
   - speech engine: "Enable Persian listening · 574 MB one-time download" / "English + فارسی listening ready (on-device)" (success color) / a progress bar (160 wide) with "Downloading speech engine… 42%";
   - voice pack: "Give BB a natural voice · 370 MB one-time download", hidden once installed;
   - Azure: "Unlock Dilara / Farid, BB's best Persian voices · add a free Azure key", hidden once a key is saved;
   - locked: "BB is locked — click to unlock with Touch ID" (Windows: "with Windows Hello").
8. **Composer**: maximum width 620, 28 side padding, 24 from the bottom.

### 7.4 Composer

- A container with radius 18, `cardBackground` and a 1 px hairline; padding 16 left, 8 right, 8 vertical.
- **Text area:** 14 regular, grows from 22 to 120 high, then scrolls.
  - Placeholder: "Ask {buddy} anything… · هر سوالی داری بپرس" (14 tertiary).
  - Each paragraph picks its own direction (Persian lines right-to-left).
  - **Enter** sends; **Shift+Enter** adds a new line.
- **Send button:** a 30 circle with an "↑" (13 bold, `buttonLabel`). The fill is `pillBottom` when there is text, otherwise `subtleFillStrong` and disabled.
- **Focus chip** (only when an area is active), above the container: viewfinder icon, "Looking at your selected area" and an ✕ (11 semibold, `accentText`). Height 24, capsule, `pillTop` at 12%.

### 7.5 Conversation view

- **Header** (padding 24, 36 top, 12 bottom):
  - the buddy avatar (30), with the buddy name (14 semibold) above the chat title (11 tertiary);
  - on the right while busy, a **Stop** pill (stop icon and "Stop", 12 semibold, height 26, `subtleFill`);
  - then a 1 px hairline.
- **Messages** (padding 24, 14 apart):
  - **Greeting** at the top of every chat, not saved: the buddy avatar (28) and its greeting lines as bubbles (13 secondary, padding 12×8, radius 14, `cardBackground`, 6 apart).
  - **Assistant message:**
    - Left side: BB's mascot (18 in a 28 frame) or the buddy's avatar (28). A specialist's avatar does not animate.
    - Bubble: `cardBackground`, radius 16, padding 14×10, text 14 with line spacing 3, selectable, at least 80 from the right edge.
    - While waiting: italic "thinking…" in tertiary.
  - **User message:** right-aligned, at least 80 from the left edge, `userBubble` / `userBubbleText`.
  - **Voice label:** voice messages show a small "〰 voice" label (10 tertiary) under the bubble.
  - **Persian messages:** the whole bubble is right-to-left with text starting at the right.
  - **Formatting:** **bold**, `code` and links render inline. Fenced code shows as a **code block**: radius 10, `#16161A`, monospaced 12 `#E6E6EA`, horizontal scroll, and a "Copy" / "✓ Copied" button at the top-right (10 semibold, white 70%). Code blocks are always left-to-right.
- The view **auto-scrolls** to the newest message while text streams in.
- The **composer** is pinned at the bottom (24 side padding, 20 bottom).

---

## 8. Settings

Screenshots: `screens/10-…` to `screens/18-settings-*-{light,dark}.png`.

- **Layout:** replaces the main window content.
- **Sidebar:** 230 wide, `sidebarBackground`, hairline on the right.
  - Top (padding 40 top on the Mac, 14 sides, 16 bottom): a **Back** pill (chevron and "Back", 13 medium, height 28, `subtleFill`; Esc also goes back) and "Settings" (17 bold).
  - Groups:
    - no label: **General**, **AI**;
    - "BB": **Voice**, **Microphone**, **Shortcuts**, **Cursor**, **Screen**;
    - "WORK": **Skills**, **Privacy**.
  - Group labels: 10 semibold uppercase, letter-spacing 0.8, tertiary, padding 18 / 14 top / 4 bottom.
  - Rows: height 34, radius 9, 8 outer padding, 12 inner padding; an icon (12, 18 wide) and the title (13 medium). Selected rows use `rowSelected` with primary text; others are secondary, with `rowHover` on hover.
  - At the bottom: "BB 1.5.0 · BrainsBalance" (11 tertiary).
- **Content:** scrolls; padding 32 sides, 44 top, 32 bottom; maximum width 680, left-aligned. Starts with the title (22 bold) and subtitle (13 tertiary), then groups 18 apart.
- **Building blocks:**
  - `SettingsGroupLabel`: 10 semibold uppercase, letter-spacing 0.8, tertiary, 4 left padding.
  - `SettingsCard`: radius 12, `cardBackground`, a 1 px hairline.
  - `SettingsRow`: title (13 semibold) and optional subtitle (11 tertiary, wraps) on the left, the control on the right, padding 16×12. A hairline divider sits below, inset 16 from the left; the last row has none.
  - `SettingsPillButton`: height 28, padding 14, capsule, 12 semibold. Normal uses `subtleFill` with a hairline stroke and primary text; prominent uses the `pillBottom` fill with `buttonLabel` text.
  - Controls: switches, segmented pickers (220 wide; 160 for two options), key caps (11 semibold rounded, height 24, padding 7, radius 6, `subtleFill`, hairline).

| Section | Subtitle | Content |
|---|---|---|
| General | Theme, startup and app info. | **Appearance**: Theme (Auto / Light / Dark). **App**: Open BB when I log in (switch); Version; Replay the welcome tour [Replay]; Diagnostics log [Show]. A separate card: Quit BB [Quit] |
| AI | The AI model BB thinks with. | **Model**: Brain, with "GLM Flash · free". **API key**: Z.ai key field, then "Need one? It's free: Get a Z.ai API key →" |
| Voice | How BB sounds when it talks back. | **Built-in voice**: English voice (Bella / Michael); Voice pack status. **Persian voice · صدای فارسی**: two side-by-side cards for Dilara and Farid (§8.1); a card with the explanation, the Azure key and region fields and "Create an Azure Speech key →". **Premium English voice (optional)**: ElevenLabs key |
| Microphone | How BB listens to you. | **Input**: Microphone name [Sound Settings]; Permission ✓ / !. **Language**: I speak (Auto / English / فارسی); Speech engine status |
| Shortcuts | Hold the keys, speak, let go. | Talk to BB; Circle to ask; Dictate; Write with screen; Focus on an area; Stop BB, each with key caps. A card with "Use fn for dictation" (switch) |
| Cursor | The BB pointer that lives on your screen. | **Color**: a 3-column grid of swatches (§8.2). **Visibility**: Hide floating cursor (switch) |
| Screen | What BB can see, and where it looks. | **Screen reading**: Test screen reading [Run test] (prominent), with the result text; Screen Recording permission [Open Settings]. **Focus area**: Whole screen / Focused on a selected area, with [Clear] and [Select area] |
| Skills | Teach BB how to write in different apps. | A card listing each skill with its name, apps ("All apps" if none) and a switch; then [Open Skills Folder] and [Reload] |
| Privacy | Your keys, your history, your control. | **Keys**: Unlock BB with Touch ID (switch). **History**: Keep chat history on this Mac (switch); Delete all chats [Delete…], which asks for confirmation |

### 8.1 Persian voice cards

- Two equal cards, 14 apart. Each has padding 14×12 and radius 12.
- The background is `subtleFill` when selected, otherwise `cardBackground`. The stroke is `accentText` at 60% when selected, otherwise a hairline.
- Content: a radio (`checkmark.circle.fill` / `circle`, 16), then the name ("Dilara · دلارا", 13 semibold) above the summary ("Female · warm and natural", 11 tertiary), and a ▶ (`play.circle`, 18) on the right that becomes a spinner while the sample loads.
- Click the card to select it.
- Error text (11, `warningText`) appears below the cards.

### 8.2 Cursor swatches

- Each tile is 96 high, radius 14, fill `#202024` in both themes.
- Content: the triangle (22, rotated −35°, glowing radius 7 in its color) and the name (11 medium, secondary) 8 below.
- The stroke is a 2 px glow when selected, `subtleStroke` on hover, otherwise a hairline. Selected tiles also show a check badge at the top-right (white on `#3380FF`, 15).

---

## 9. Onboarding (first run, inside the main window)

Screenshot: `screens/30-onboarding-welcome-*.png`.

- **Progress dots** at the top, 44 down: the current dot is 28×6 and filled `pillTop`; the others are 8×6. Done dots use `pillTop`; the rest use `subtleFillStrong`.
- **Content:** maximum width 520, centered.
- **Primary button:** height 40, padding 22, 14 semibold, capsule, gradient, glow 10.
- **Secondary "Back":** plain text in secondary color.

**Steps:**
1. **Welcome.**
   - Mascot (170×160), then "Hi, I'm BB." (30 bold).
   - Body (15): "Your BrainsBalance buddy. I live next to your cursor, see your screen when you ask, talk back in English or فارسی, point at things, and write for you."
   - Note (12 tertiary): "I only look at your screen when you press a shortcut. Screenshots are never stored."
   - Button: [Let's set up].
2. **A few permissions.** Rows (padding 12, radius 12, card): a 34×34 icon tile (radius 9, `subtleFill`; the icon turns success-green when granted), the title (14 semibold) and detail (12 tertiary), and on the right "✓ Granted" (success) or [Grant].
   - Mac rows: Microphone, Accessibility, Screen Recording, Screen Content.
   - **Windows:** only Microphone, with the detail "so you can talk to BB". [Grant] opens `ms-settings:privacy-microphone` if access is blocked.
3. **Connect BB's brain.**
   - Secure field (height 38, radius 10, card): placeholder "Z.ai API key", or "Saved ✓ — paste to replace".
   - "Don't have one? It's free: Get a Z.ai API key →"
   - "Sign in at z.ai, click "Create API Key", copy it and paste it above."
   - The Persian listening offer line.
   - [Continue] stays disabled until a key is saved.
4. **Three ways to use BB.**
   - Rows: key caps on the left (170 wide), then the title (14 semibold) and detail (12 secondary): Talk, Dictate, Write, Stop.
   - Button: [Meet BB], which starts the cursor's welcome greeting.

---

## 10. System overlays

### 10.1 Cursor buddy

- A **filled equilateral triangle**, 16×16, in the cursor color. At rest it is rotated **−35°** with its tip up-left, like a mouse pointer.
- It sits at **+35, +25** from the mouse and follows it with a spring.
- **Glow:** cursor glow color, radius 8.
- **States:**
  - idle: visible; can be hidden in Settings, but always shows while helping;
  - listening: replaced by a small waveform (5 bars, gradient `#F3FBFF` → `#8FD2FF`, glow `#AEE3FF`);
  - thinking: a spinner;
  - talking: the triangle.
- **Pointing:** the flight in §5. On arrival, a **label bubble** appears next to the tip:
  - the label typed in letter by letter;
  - 11 medium in the label color, padding 8×4, radius 6, filled with the cursor color and a glow (radius 6, 50%);
  - it pops in at 0.5× and springs to 1.0×.
- **Gesture trail** (circle to ask): a 4 px round-capped line, a gradient from the cursor color at 55% to 100%, with a glow (radius 6, 80%).
- **Welcome bubble** (first launch): the same style as the label bubble.

### 10.2 Annotations (from BOX / STEP)

- **Highlight box:** the target rectangle plus 6 on every side, radius 10.
  - Fill: cursor color at 10%. Stroke: 3 px in the cursor color, with a glow pulsing between radius 5 and 12.
  - Optional label capsule above the top-left corner: 11 semibold, white on the cursor color.
- **Step marker:** a 26 circle (gradient from 75% to 100% of the cursor color, glow 6, a 2 px white ring) with the number (13 heavy, rounded, white).
  - Optional label to the right: 12 semibold white on black at 75%, capsule.
- Click-through; appears with a 0.22 s fade and scale; clears automatically after the answer.

### 10.3 Focus area

- **Selecting:** the screen dims, and the user drags a rectangle. Esc cancels; clicks don't.
- **While active:**
  - a dashed outline (2 px, dash 7 / gap 5, radius 10, cursor color, glow 6 at 70%);
  - a tag "BB is looking here" (10 semibold) on the outline.

### 10.4 Status pill ("island")

- **Mac:** a black shape wrapping the notch, growing downward, with the content in a 34-high band below the notch.
- **Windows:** a **black capsule, 34 high, centered at the top of the active monitor, 8 below the top edge**.
- **Width:** 300; status messages grow from 240 to 460.
- **Content row** (padding 16, items 10 apart): the mascot (16 in 24), the label (12 semibold, white), and a trailing item.

| State | Label | Trailing item |
|---|---|---|
| Listening (Talk) | "Listening" + live waveform | key hint "⌃⌥" (Windows "Ctrl+Win"), 10 bold, white 55% |
| Listening (Dictate) | "Dictating" + waveform | "fn" (Windows "R-Ctrl") |
| Listening (Write) | "What should I write?" + waveform | "⌥⌘" (Windows "Alt+Win") |
| Thinking | "Thinking…" (Dictate: "Typing…"), white 90% | **Stop** button |
| Speaking | "Speaking", white 90% | **Stop** button |
| Status | a short message ("Typed into Notes", "Stopped", "Focus area cleared") | — |
| Idle | hidden | — |

- **Stop button:** a stop icon (8 bold) and "Stop" (11 semibold), height 22, padding 9, capsule, white at 18% (30% on hover). It is clickable without focusing the pill.
- Content changes animate with a spring (0.3 / 0.8).

---

### 10.5 Notch quick peek (1.7)
- Hover the notch (Mac: invisible 200×menu-bar strip over the notch; Windows: a black 132×7 tab, bottom radius 6, at the top center of the main monitor). Open delay 180 ms, close 350 ms after the pointer leaves. Clicking the strip or tab opens the main window.
- Panel: black, 420 wide, notch-shaped (bottom radius 16 on Mac, 22 on Windows). Padding 22 sides.
  - Header (34 high): mascot 18 in a 28 frame; "{Morning|Afternoon|Evening|Late night}, {first name}" 13 bold white; hint "Hold ⌃⌥ to talk · say “BB agent, …” for a job" 10.5, white 55%; a gear button (28 circle, white 10%).
  - Three equal buttons (32 high, radius 10, white 13%, hover 22%): Talk (mic), Chat, New job (wand).
  - Up to 3 recent jobs (34 high, radius 10, white 7%): status dot 8, title 12 (bold when unread), right "working" or relative time 10.5 at white 45%.
- Island states added: **Job** (420×44: mascot thinking, title 12 semibold plus `+N`, current step 10.5 at white 60%, spinner; tap opens the job) and **Caption** (520 wide, 1–2 lines at 13 medium, RTL for Persian, Stop button).
- Job status dot colors: queued/stopped `textTertiary`, running `#FFB224` (pulses), done `#34D399`, failed `#E5484D`.

### 10.6 Agent tab (1.7)
- Replaces "Agent is coming soon". Top padding 44 (below the Chat | Agent switch). The switch badge shows the running-job count or "N new".
- Left column 280: "New job" button (36 high, radius 12, `pillBottom`), ROUTINES and JOBS section labels (10 bold, tracking 0.6, `textTertiary`), rows with a 26 avatar, title 13, subtitle 11 (current step / files · time), and a status dot; "Clear finished jobs" at the bottom.
- New job view: mascot 90, "Give BB a job" 26 bold, explainer 13 `textSecondary` (max 480), composer (radius 18, `cardBackground`, hairline) with a paperclip, "Describe the job… · کاری که باید انجام بشه رو بنویس", and a Start capsule (wand + "Start"); voice tip 11; four example rows (radius 12, `subtleFill`).
- Job detail: header (avatar 30, title 15 semibold, status line, Stop / Retry / Copy / Delete capsules) → prompt bubble (`userBubble`, right) → "What BB did" card (radius 14, `subtleFill`, step icons: search, reading, save, weather, brain, repeat; thoughts in italics) → result as Markdown (headings 19/16/14 bold, bullets, numbered lists, tables as real grids with a header row, code blocks) → Files card (icon, name, Open, Show in Finder/folder) → follow-up composer.
- Settings › Voice adds **Speed** (slider 0.5–1.5, value "1.0×") and **Captions**. New section **Agent & memory** (wand icon, in the WORK group): job files folder, done banners, quick peek, the memory switch, the remembered facts list with ✕, and Edit / Refresh / Forget everything.

### 10.7 Real-time graphics (2.0)
- **Whiteboard card:** 480 wide, starts at 260 high and grows downward as rows arrive (shrinks its drawing if taller than the screen). It opens on the side of the screen away from the cursor, is draggable, and has a red close dot. Title bar 26 high `#EFEBDD` with the topic in handwriting at 13, gray `#8A8578`; paper `#FBF8EF` with an 18 pt grid in `#ECE7DA`; corner radius 10.
- **Type:** Patrick Hand (SIL OFL, bundled): title 26, subtitle 16 gray, labels 15–21; Persian text uses Vazirmatn at 82% size, right-aligned.
- **Ink:** text `#2B2B2B`. Each color has a stroke and a fill: blue `#3D73C8`/`#CFE0F5`, red `#E06A55`/`#F7D3CC`, green `#4E9A4E`/`#D5EDD0`, yellow `#D9A300`/`#FCEFC0`, purple `#8A6CD8`/`#E3DAF5`, orange `#E58A2F`/`#FBE0C8`, gray `#8E8A80`/`#E2E0DA`. Takeaway rows get a yellow `#FCEFC0` highlighter swipe.
- **Rows** (laid out by the app, 14 pt apart): diagram (270), pair (46), chain (46), boxes (42), flow (34), steps (32 each, numbered circles), cycle (190), layers (34 each), bars (30 each), split (two columns), parts, heading (30), note (24, gray), big (40), sketch (200, graphs only). For Persian, pairs, chains, flows, steps and columns run right to left.
- **Diagram library:** `shared/diagrams.json` (generated by `shared/tools/make_diagrams.py`, 47 diagrams). Each part has an exact anchor and English and Persian names.
- **Margin labels:** the middle 54% holds the drawing; labels sit in the two 23% margins in vertical order, at least 24 pt apart, with a 1 pt leader line (ink at 55%) ending in a 5 pt dot on the part.
- **Hand-drawn look:** 1.8 pt round strokes with a slight, stable wobble. Each row draws in 0.4–2.4 s with a yellow pen (`#E8B923`, a 13 pt triangle) at the stroke tip. Finished rows are a still picture; only the row being drawn redraws, at 25 fps.
- **On-screen marks:** `[CIRCLE]` is a yellow `#E8B923` 3.2 pt hand-drawn ring that draws itself in 0.55 s. `[LABEL]` is a 10 pt yellow dot with a white 2 pt leader line to a cream label card (Patrick Hand 16, 1 pt border, radius 4). Labels flip left near the screen edge and step apart so they don't overlap.
- **Captions:** the notch or island shows the sentence being heard, changing when its audio starts. Long sentences page through in parts timed to the audio (about 96 characters per part).

### 10.8 3D models and pictures (2.1)
Two new whiteboard rows. `picture`: one real thing, drawn as a line icon on a soft yellow circle (`icons.json`, Lucide, ISC license) with a dotted legend of its parts; with no icon, a real photo. `model`: a 330 pt tall live 3D view inside a faint dashed frame, with margin labels on leader lines (faded to 40% when the part is on the far side), and Explode, Reset and a hint centered at the bottom. Drag rotates (turntable), click selects a part (label turns #C24E3A), Explode moves parts 0.34 units outward over 0.6 s, arrival is one 1 s turn with a fade. Rendering happens only while something moves. Models are `models.json`; meshes are generated by the same code in `WhiteboardMesh` (Mac) and `ModelMesh` (Windows). Chain and box rows may carry an icon above their text (row height 84 / 80).

### 10.9 Models from real pictures (2.2)
A `model` row whose spec comes from a picture is one solid object (no Explode, no labels, hint reads "drag to rotate"), starting at yaw −16°, pitch 6°. The object is cut out of the picture (plain-background flood fill; Mac uses the system's on-device object finder for photos, Windows cuts by color and is weaker), and the picture is its skin. Graphics with few colors get a flat 0.075 wall, a bevel and stamped detail; everything else gets a rounded body. While building, a dashed "building…" box. A `picture` row with a real photo shows it with 8 pt rounded corners and fades in; waiting shows "finding a photo…". With no photo and no icon, the row shows the thing's name in a plain box. The AI never draws: its SVG drawings and block models are gone.

### 10.10 Exam answer sheet (2.3)
A4 pages, 15–16 mm margins, system font 11.5 pt. A header with the exam's name (18 pt) and "Complete answer sheet with every step — Brains", then a 2 pt rule. Each question is a section kept on one page where it fits: a dark number badge (white text), its points in gray ("8 pts"), the question in 10 pt gray, the working, then the final answer in a 2 pt rounded box. Questions not double-checked carry one red line (#B3261E): "Solved once, not double-checked", "Two solutions disagreed; check this one again" or "Not solved yet; try again". Math is typeset with KaTeX (bundled, MIT). Persian sections run right to left.

## 11. Buddy avatars

Screenshot: `screens/40-buddy-avatars-*.png`.

- A circle with a diagonal gradient (top-left → bottom-right) from the buddy color at 75% to 100%, with the **BB avatar in white** at 56% of the size, centered.
- Specialists have a **white badge circle** (42% of the size) at the bottom-right, offset +6% / +6%, holding their icon (20% of the size, bold, in the buddy color).
- Sizes used: 26 (picker), 28 (chat), 30 (header), 36 (sidebar), 64 (marketing).

---

## 12. Copy and tone

- **UI copy:** short, friendly, plain English. Sentence case, except the uppercase group labels. Uses "BB", never "the assistant".
- **Persian surfaces:**
  - Persian voice section title: «صدای فارسی»;
  - composer hint: «هر سوالی داری بپرس»;
  - voice cards: دلارا / فرید.
- **Buddy greetings** (shown at the top of each chat, word for word):
  - **BB:** "Hey, I'm BB, your BrainsBalance buddy." / "Ask me anything about your screen — type below or hold Control + Option to talk."
  - **Marketing Buddy:** "Hey, I'm Marketing Buddy, BrainsBalance's marketer." / "I write campaigns, posts, landing-page copy and launch plans that sound like BrainsBalance. That's what I'm here for." / "Type below whenever you're ready, or hold Control + Option to talk."
  - **Engineer Buddy:** "Hey, I'm Engineer Buddy, BrainsBalance's main engineer." / "I write and review code, fix bugs, and design how things should be built. Show me the code on your screen and I'll dig in." / (same last line)
  - **Research Buddy:** "Hey, I'm Research Buddy, your researcher." / "I dig into products, markets, competitors and users, and hand you a tidy, sourced brief. That's what I'm here for." / (same last line)
  - On Windows, "Control + Option" becomes "Ctrl + Win" everywhere.

---

## 13. Allowed platform differences (Windows)

Only these may differ; everything else must match the screenshots.

| Area | Mac | Windows |
|---|---|---|
| Window controls | traffic lights, top-left | caption buttons, top-right; sidebar logo row padding 16 instead of 40 |
| Fonts | SF Pro, SF Mono | Segoe UI Variable, Cascadia Mono (Vazirmatn unchanged) |
| Shortcut labels | ⌃⌥, fn, ⌥⌘, ⌥⇧S | Ctrl+Win, Right Ctrl, Alt+Win, Ctrl+Win+S |
| Menu bar icon | top menu bar | system tray (§6) |
| Status pill | wraps the notch | top-center capsule (§10.4) |
| Permissions step | 4 macOS permissions | microphone only |
| Unlock wording | Touch ID | Windows Hello |
| "on this Mac" in copy | "on this Mac" | "on this PC" |

---

## 14. Windows implementation notes

- **Theme and tokens:**
  - Build `Theme/Light.xaml` and `Theme/Dark.xaml` from §2 as `SolidColorBrush` / `LinearGradientBrush` resources with the **same token names**.
  - Percent tokens become ARGB: black 7% = `#12000000`, white 7% = `#12FFFFFF`, black 5% = `#0D000000`, white 6% = `#0FFFFFFF`, and so on.
- **Shared styles:** one `Style` per building block (`SettingsCard`, `SettingsRow`, `PillButton`, `ModeChip`, `KeyCap`, `AgentPickerCard`, `AgentAvatar`), so every screen stays consistent.
- **Text rendering:**
  - Set `TextOptions.TextFormattingMode="Display"` for UI text at 11–13 px, and `UseLayoutRounding="True"`, so text is as crisp as on the Mac.
  - Persian: `FlowDirection="RightToLeft"` per bubble and per paragraph, `TextAlignment="Left"` (the reading start in RTL), and the `CompositeFont` from §3.
- **Pixel check:**
  - Every screen must be compared against `screens/*.png` at 100% and 200% scaling (an overlay diff in Figma or with a pixel-compare tool) before release.
  - Allowed deviation: about 2 px of position or line height, from font metrics only.

© 2026 BrainsBalance
