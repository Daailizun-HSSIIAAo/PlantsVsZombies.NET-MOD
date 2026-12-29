# PlantsVsZombies.NET — MOD Edition

> **MOD Edition v2.0.1** · An independently maintained fork of [Mewnojs/PlantsVsZombies.NET](https://github.com/Mewnojs/PlantsVsZombies.NET)
> Maintainer: [@HSSIIAAo](https://github.com/HSSIIAAo) · Repository: [Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD](https://github.com/Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD)

A C# / MonoGame remake of *Plants vs. Zombies* for Windows PC and Android. Built on the upstream codebase, this fork focuses on an **out-of-tree modding framework, developer API, in-game MOD menu, Android support, and gameplay/UI fixes**, packaged as a standalone **MOD Edition**.

> 中文文档见 [README.md](README.md)。

## Highlights

- **External mod loader** for PC (`Mods/<modId>/`) and Android (`/sdcard/Android/data/net.mnjs.pvzcsharp.mod/files/Mods/<modId>/`).
- **Event mods and patch mods**: public `ModEvents` subscriptions for cross-platform/event-driven mods; Harmony on PC and build-time Cecil prepatching on Android for patch mods.
- **Hot reload**, owner-scoped cleanup, mod configuration, searchable/paginated **MOD menu** usable via touch screen.
- **Runtime hooks**: fixed `ModHooks` plus generated `ModDynamicHooks` catalog; DX/GL PC builds automatically inject `LAWN.dll` through `tools/ModHooksGen/DotNETPvZ.ModHooksGen.targets`, and the Android build pipeline likewise runs `ModHooksGen`.
- **Host lifecycle events**: `ModSaveEvents` (Board saving/saved/loading/loaded) and `ModProfileEvents` (profile manager/load/save/create/rename/delete/active switch), see [docs/MOD_HOST_EVENTS.md](docs/MOD_HOST_EVENTS.md).
- **`add_all` public API v2.2.0** and **`add_all_kit`** tooling: handles, builds, behavior recipes, logging, config, storage, validation and JSON content packs.
- **Content extensions**: custom plants/projectiles/zombie archetypes/elite points, plant forms, status effects, splash/pierce/lifetime projectiles, zombie transformation, custom almanac entries and custom level entries.
- **Data-driven content packs** (`schemaVersion` 1/2; v2 adds `art`/`particles`/`sounds` on top of v1) with validation, dry-run and rollback on failure.
- **Audio, custom art, particles, reanimation and expanded UI APIs** are implemented via `ModAudioApi`, `ModArtRegistry`, `ModParticleApi`, `ModReanimRegistry` and the retained `ModPanel` UI framework (see [docs/ART_FX_AUDIO_API.md](docs/ART_FX_AUDIO_API.md), [docs/UI_API.md](docs/UI_API.md), [docs/FONT_XNB_API.md](docs/FONT_XNB_API.md)).
- **Display settings & scaling**: `DisplayManager` / `DisplaySettings` with Fit / Stretch / Crop / Integer scale modes, in-game display settings dialog and public `ModDisplayApi`.

## MOD Edition identity

| Item | Value |
|---|---|
| Display name | 植物大战僵尸MOD版 |
| Android package | `net.mnjs.pvzcsharp.mod` |
| Android versionName / versionCode | `2.0.1` / `20001` |
| PC version | `2.0.1` |

The new package ID can coexist with the original `net.mnjs.pvzcsharp` app and keeps separate saves and mod directories.

## Build

Requirements: Windows, .NET SDK 10 (the Android project targets `net10.0-android`, and the `ModPrepatch` / `ModHooksGen` tools target `net10.0`), PowerShell 7; for Android also `dotnet workload install android` and Android SDK. Prepare `DotNETPvZ_Android/Assets/` from `Assets.zip` first.

```powershell
# PC
dotnet build DotNETPvZ_DX_PC\DotNETPvZ_DX_PC.csproj -c Release

# Build and deploy mods
pwsh -NoProfile -File tools\build_mod_samples.ps1

# Verify PC mod loading/hot reload
.\LAWN.exe --mod-verify

# Full Android build with mod prepatching and dynamic-hook generation
pwsh -NoProfile -File tools\build_android_patched.ps1 -Device <adb-serial>
```

Android APK output: `DotNETPvZ_Android\bin\Release\net10.0-android\net.mnjs.pvzcsharp.mod-Signed.apk`.

Deploy only mods to Android:

```powershell
pwsh -NoProfile -File tools\deploy_mods_android.ps1 -Device <adb-serial>
```

Create a new mod project:

```powershell
pwsh -NoProfile -File tools\New-Mod.ps1 -Id my_mod -Name "My Mod" -Depends add_all -WithKit
```

## Modding documentation

- [MOD system documentation (Chinese)](Mods/README.md)
- [AddAll API introduction](docs/ADD_ALL_API.md)
- [Elite Waves guide (Chinese)](docs/ELITE_WAVES.md)
- [Mod custom save data API guide (Chinese)](docs/MOD_SAVE_API.md)
- [Host events: Board save/load and Profile lifecycle (Chinese)](docs/MOD_HOST_EVENTS.md)
- [Optional dependencies & optional API calls (Chinese)](docs/OPTIONAL_DEPENDENCIES.md)
- [Engine service contracts (Chinese)](docs/SERVICE_CONTRACTS.md)
- [Art / FX / audio / reanimation API (Chinese)](docs/ART_FX_AUDIO_API.md)
- [Extended UI API (Chinese)](docs/UI_API.md)
- [Fonts & native XNB reanimation API (Chinese)](docs/FONT_XNB_API.md)
- [Plant status API (Chinese)](docs/PLANT_STATUS_API.md)
- [Animation track API (Chinese)](docs/ANIM_TRACK_API.md)
- [Level spawn API (Chinese)](docs/LEVEL_SPAWN_API.md)
- [Resource pack API (Chinese)](docs/RESOURCE_PACK_API.md)
- [Plant multi-form switching (Chinese)](docs/PLANT_FORM_SWITCHING.md)

Official mods live under `Mods/Official` (`modMenu`, `addAll`, `addAllKit`, `extraLevels`, `elite_waves`, `headTuner`, `cheatDebug`). Samples under `Mods/Samples` include `AddAllDemo`, `EliteFormsDemo`, `ContentPackDemo`, `ArtFxDemo`, `AnimTrackDemo`, `ArmorDemo`, `PlantZombiePlus`, `OptionalApiDemo`, `SpellUIDemo`, `SunflowerBoost`, hook examples and the 108-check `AddAllP0SelfTest`.

## Repository layout

```text
DotNETPvZ_DX_PC/       WindowsDX desktop project
DotNETPvZ_GL_PC/       DesktopGL desktop project
DotNETPvZ_Android/     .NET 10 Android project
DotNETPvZ_Shared/      Shared Lawn game logic / Sexy / Sexy.TodLib / Modding
Mods/                  Official mods, samples, docs
tools/                 Build, prepatch, hook generator, deploy and scaffolding scripts
Assets.zip             Game assets (subject to original rights holders; not MIT-licensed)
LICENSE                MIT License
```

## Notable fixes in this fork

- Android 16/API 36 startup crash: use `RECEIVER_NOT_EXPORTED` when registering the IME debug receiver on API 33+.
- Sunflower production boost on Android: event-driven `PlantProducedSun`, no runtime Harmony dependency.
- Duplicate vanilla projectile from modded plant forms: form-driven plants only finish presentation animation and never run vanilla `UpdateShooting` firing logic.
- Seed slot paging button hit-testing and footer overlap fixed; page capacity adapts to screen height (7 cards/page).
- Seed chooser selected-bank layout now matches in-game slots, supports cyclic page switching, and leaves dark placeholders for picked custom plants.
- Conveyor-belt levels never show paging controls and keep the original staggered conveyor positions.
- Adventure crash after the one-click completion cheat fixed (skip QuickPlay entries in `Challenge.Init` and use normal adventure templates).

## Verification

- PC `LAWN.exe --mod-verify`: **PASS**, 6 official runtime mods loaded by default (`modmenu`, `add_all`, `elite_waves`, `head_tuner`, `cheat_debug`, `extra_levels`), hot reload **5/5** (shared `add_all` is not hot-reloadable by design). Sample sources under `Mods/Samples` remain on GitHub and are deployed only for development with `-IncludeSamples`.
- `p0_selftest`: **PASS (108 checks)**.
- The Android MOD pipeline was verified on a MuMu emulator and an Android 16 physical phone (full prepatched pipeline); the current MOD Edition release version is 2.0.1.

## Contributing

1. Fork [Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD](https://github.com/Daailizun-HSSIIAAo/PlantsVsZombies.NET-MOD) for MOD Edition changes (fork [Mewnojs/PlantsVsZombies.NET](https://github.com/Mewnojs/PlantsVsZombies.NET) for upstream-only changes).
2. Create a feature/fix branch.
3. Prefer public hooks/APIs; only modify engine source for generic extension seams.
4. Run `tools\build_mod_samples.ps1` and `LAWN.exe --mod-verify`; for Android run the full patched pipeline.
5. Open a Pull Request with purpose, test steps and logs.

## Credits & License

- Upstream: [Mewnojs/PlantsVsZombies.NET](https://github.com/Mewnojs/PlantsVsZombies.NET), original port author **MnJS / 2508** and all upstream contributors.
- MOD Edition authors: Daailizun and [@HSSIIAAo](https://github.com/HSSIIAAo).
- Code is licensed under the [MIT License](LICENSE) (Copyright © 2021 MnJS). Keep the original copyright notice.
- Game art, audio, trademarks and other original assets belong to their respective rights holders and are **not** covered by the MIT license. Do not redistribute them without authorization.
