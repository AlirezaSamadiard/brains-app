# Brains — app (Mac + Windows)

**Brains** by Brains Balance — the AI that lives next to your cursor.

| Folder | Platform | Stack | Build |
|---|---|---|---|
| `mac/` | macOS 14.2+ | Swift, SwiftUI, AppKit, SceneKit | `mac/scripts/build_dmg.sh` (`FULL_EDITION=1` for the full edition) |
| `windows/` | Windows 10+ | C# / .NET 10, WPF | `windows/installer/build_installer.sh` (`FULL=1` for the full edition) |

Both apps share `windows/shared/` prompts and the 3D model library (`mac/BB/Resources/models.json`).

## Keys
No keys are stored in this repository. The built-in key file (`brains.bin`) is sealed at build time by
`mac/scripts/seal_keys.py` from your own local `keys.json`, and is ignored by git.

## Licenses
Parts of the app are based on MIT-licensed projects — see `mac/LICENSE-clicky-MIT.txt` and `mac/LICENSE-glide-MIT.txt`.
