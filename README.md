# Meitou Planet (experimental developer build)

Explore the world beyond Kenshi on a globe. The new continents are cropped from **real Mars elevation data**
collected by NASA’s Mars Orbiter Laser Altimeter. You can travel from the Hub to the ridges of Tharsis and the island of Elysium.

<img width="1280" height="720" alt="Screenshot From 2026-12-27 16-05-47" src="https://github.com/user-attachments/assets/24b42f11-7558-49c2-93f1-c4fb6e5a0b2e" />

**Start Planet mode with the shell script below.** The Meitou Launcher in the original README installs the standard client.

On Linux, install the .NET 11 SDK, Git, Bash, curl, sha256sum and unzip. Replace the example path with your Kenshi installation.

```bash
git clone https://github.com/shi-yan/meitou-planet.git
cd meitou-planet
export KENSHI_PATH="/path/to/Kenshi"
./planet.sh --zeppelin --wildlife
```

The first run downloads and verifies about 874 MiB of [Planet assets](https://github.com/shi-yan/meitou-planet/releases/tag/planet-assets-v1),
builds the Release client and starts the game. Later launches reuse the downloaded assets.

On the globe, drag to rotate, **right-drag horizontally to roll**, scroll to zoom and right-click to move.

Run `./planet.sh` for a Wanderer without the optional mods. See [Planet setup](docs/planet.md#local-planetary-client)
for custom terrain, saves and local mod builds.

---

<p align="center">
  <img src="assets/branding/header.png" alt="MeitouClient" width="100%">
</p>

[![Support me on Ko-fi](https://ko-fi.com/img/githubbutton_sm.svg)](https://ko-fi.com/martinvlcek)

C#/.NET 11 reimplementation of [Kenshi](https://lofigames.com/), aiming to run original content,
mods and saves unchanged. **No game assets are shipped; an installed legal copy is required.**
Architecture/research: [docs index](docs/README.md). Website: [meitou.martinvlcek.sk](https://meitou.martinvlcek.sk/).

[![Contributors](assets/branding/contributors.png?v=5dc93bfe)](https://github.com/VlcekM/MeitouClient/graphs/contributors)

## Modding

MeitouClient should be fully compatible with Forgotten Construction Set Kenshi mods.

We also have a C# modding API, do check out our [Wiki](https://github.com/VlcekM/MeitouClient/wiki/Writing-code-mods) for documentation!

## Download and requirements

The easiest way to get the game is the [Meitou Launcher](https://github.com/VlcekM/MeitouClient/releases/latest): it installs and
updates the game and manages mods. Download the newest one for

[Windows](https://github.com/VlcekM/MeitouClient/releases/latest/download/MeitouLauncher-win-x64-Setup.exe) (Setup.exe),

[Linux](https://github.com/VlcekM/MeitouClient/releases/latest/download/MeitouLauncher-linux-x64.AppImage) (AppImage),

[macOS Apple silicon](https://github.com/VlcekM/MeitouClient/releases/latest/download/MeitouLauncher-osx-arm64-Setup.pkg) or

[macOS Intel](https://github.com/VlcekM/MeitouClient/releases/latest/download/MeitouLauncher-osx-x64-Setup.pkg) (unsigned, Gatekeeper warns).

For macOS 13 Ventura, use the .NET 10 legacy launcher:
[Intel](https://github.com/VlcekM/MeitouClient/releases/latest/download/MeitouLauncherLegacy-osx-x64-legacy-Setup.pkg) or
[Apple silicon](https://github.com/VlcekM/MeitouClient/releases/latest/download/MeitouLauncherLegacy-osx-arm64-legacy-Setup.pkg).
It installs the matching legacy game builds; standard builds use .NET 11 and require macOS 14 or later.

By hand: [releases](https://github.com/VlcekM/MeitouClient/releases) for Windows, Linux and macOS, unzip and run

Steam installs, and GOG installs made by GOG Galaxy, Heroic, Lutris or Bottles, are located automatically; otherwise select the Kenshi folder when prompted,
set KENSHI_PATH, or create git-ignored meitou.local.json in the repo/working/executable directory (on Linux and macOS also `~/.config/meitou/config.json`, the place the prompt saves to when the executable's folder is read-only):

```json
{ "kenshiPath": "<your Kenshi install directory>" }
```

RX 9000 Vulkan frame generation, included in Windows releases: [FSR 4](docs/render-post.md#fsr-4-frame-generation).

## Build and run

Building requires the [.NET 11 SDK](https://dotnet.microsoft.com/download).

```text
dotnet build -c Release
dotnet test -c Release --filter "Category!=Slow&Category!=Bench"
dotnet run -c Release --project src/Meitou.Game
```

Run the full suite before committing. Slow tests require assets/GPU/long runs; Bench tests assert
timing and need a quiet machine. Game/viewer share the rendering and data libraries. Use
--help / viewer --world --help for options. Tab opens settings, F10 lists current keys, F11/F12
show statistics/profiler. Game F5 saves/F9 loads; F2..F4 select1/2/5 speed, Space pauses,
F6 cinematic camera, F7 hides UI. [Viewer guide](docs/viewer.md), [simulation](docs/simulation.md),
[UI compatibility](docs/faithful-ui-parity.md).

## Releases and license

GPL-3.0-or-later, with [license exception](LICENSE-EXCEPTION.md). Readers and game logic use
interoperability facts; proprietary SDKs/original content/decompiled code are not distributed.
Contribution rules: [AGENTS.md](AGENTS.md); current choices: [DECISIONS.md](DECISIONS.md).
