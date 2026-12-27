# Vibe Attack 2.0

Local, low-latency voice macro runner for games (Helldivers 2 stratagems out of the box), built with .NET 8, Avalonia 11, sherpa-onnx streaming Zipformer, and SoundFlow. Everything runs offline inside a single portable folder on Windows and Linux.

## Download

Grab the latest portable Windows (`vibe-attack-*-win-x64.zip`) or Linux (`vibe-attack-*-linux-x64.tar.gz`) bundle from [GitHub Releases](https://github.com/chaleyeah/vibe-attack/releases/latest), extract it anywhere, and launch `VibeAttack.exe` / `./VibeAttack`.

## Portable Folder Layout

Extract the release archive anywhere you like—no installer or global config files required:

```text
vibe-attack-<rid>/
├── VibeAttack.exe (Windows) / VibeAttack (Linux)
├── config.yaml            # Created after first run / saving settings
├── profiles/
│   └── hd2.yaml           # All 125 Helldivers 2 stratagems (10 categories)
└── models/
    └── sherpa-onnx-streaming-zipformer-en-2023-06-26/
```

The first-run wizard downloads the quantized int8 Zipformer model (~73 MB after cleanup, SHA-256 verified) directly into `./models/`.

## First-Run Wizard

On first launch (or whenever you click **Run Wizard**), Vibe Attack walks through four steps:

1. **Microphone** — Pick your input device and confirm the live level bar responds.
2. **Voice Model** — Automatically detects `./models/`; downloads and verifies the streaming Zipformer model if missing.
3. **Game & System Setup** — Configure wake phrases, stratagem opener key/mode (`Tap`, `Hold`, or `None`), key timing delays, and check OS input injection readiness.
4. **Live Voice Test** — Recognition-only mode (no keys are sent) so you can test saying `"Calling machine gun"` or `"Requesting resupply"` before saving.

## Voice Wake Prefixes

Commands only fire when an utterance **starts with** a configured wake prefix (default: `calling`, `requesting`), so casual chat is ignored. Spoken variants like `380mm` / `three eighty`, `120mm` / `one twenty`, `500kg` / `five hundred`, `e m s`, and `anti materiel` are normalized automatically.

## Windows Usage

1. Extract `vibe-attack-win-x64` and run `VibeAttack.exe`.
2. **Tip for Helldivers 2 (GameGuard):** Run `VibeAttack.exe` as **Administrator** if your game ignores synthesized `SendInput` scancodes. Vibe Attack detects elevation and shows a non-blocking warning banner when running unelevated.
3. Headless self-check:
   ```powershell
   .\VibeAttack.exe --check
   ```

## Linux Usage (CachyOS & Kubuntu)

Linux key injection uses `/dev/uinput` with a persistent virtual keyboard (`Vibe Attack Virtual Keyboard`), working on both Wayland and X11.

1. Grant your user access to `/dev/uinput`:
   ```bash
   sudo usermod -aG input "$USER"
   echo 'KERNEL=="uinput", MODE="0660", GROUP="input", OPTIONS+="static_node=uinput"' | sudo tee /etc/udev/rules.d/99-vibe-attack-uinput.rules
   sudo udevadm control --reload-rules
   sudo udevadm trigger /dev/uinput
   ```
   Log out and back in so the `input` group takes effect.
2. Run `./VibeAttack` (or headless check `./VibeAttack --check`).

## Building from Source

Requires the **.NET 8 SDK**:

```bash
dotnet restore
dotnet build -c Release
dotnet test -c Release
```

Publish self-contained portable bundles:

```bash
# Windows x64
dotnet publish src/VibeAttack.App -c Release -r win-x64 --self-contained true -o dist/vibe-attack-win-x64

# Linux x64
dotnet publish src/VibeAttack.App -c Release -r linux-x64 --self-contained true -o dist/vibe-attack-linux-x64
```

Set `VIBE_ATTACK_TEST_MODEL_DIR` (or place the model under `./models/sherpa-onnx-streaming-zipformer-en-2023-06-26`) to run the `SherpaIntegrationTests` speech recognition tests; otherwise they skip cleanly.
