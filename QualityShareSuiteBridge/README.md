# Quality ShareSuite Bridge

A Risk of Rain 2 BepInEx plugin that makes **ItemQualities** (Goorakh's Quality mod) and **ShareSuite** work together.
[![Thunderstore](https://img.shields.io/badge/Thunderstore-Download-blue)](https://thunderstore.io/c/riskofrain2/p/YourTeamName/QualityShareSuiteBridge/)

## What it fixes
- **Quality items are always shared.** Quality items are now shared only if their base item would be shared (respects the ShareSuite blacklist).
- **Quality printers eat the item and give nothing / the wrong item.** Quality's custom printer cost types are registered with ShareSuite, and the printed item is upgraded to the correct quality.
- **Chat note for blocked items.** When a quality item is not shared, a note is appended to ShareSuite's pickup message.

## Config
`BepInEx/config/com.camdenbratz.qualitysharesuitebridge.cfg`
- `Chat > AnnounceBlockedItems` (default `true`): append the note to ShareSuite's pickup message.
- `Chat > FallbackStandaloneMessage` (default `true`): send the note as its own message if ShareSuite sends none.

## Building
1. Install the [.NET SDK](https://dotnet.microsoft.com/download) (6.0 or newer).
2. Run the game once through your mod manager so BepInEx generates MMHOOK.
3. Copy these DLLs into `libs/`:
   - From `Risk of Rain 2_Data/Managed/`: `Assembly-CSharp.dll`, `RoR2.dll`, `UnityEngine.dll`, `UnityEngine.CoreModule.dll`, `com.unity.multiplayer-hlapi.Runtime.dll`, `Unity.Addressables.dll`, `Unity.ResourceManager.dll`
   - From your profile's `BepInEx/core/`: `BepInEx.dll`, `0Harmony.dll`, `MonoMod.RuntimeDetour.dll`, `MonoMod.Utils.dll`
   - From `BepInEx/plugins/MMHOOK/`: `MMHOOK_RoR2.dll`
   - From the installed mods: `ShareSuite.dll`, `ItemQualities.dll`
4. `dotnet build -c Release`
5. Output: `bin/Release/netstandard2.1/QualityShareSuiteBridge.dll`

## Packaging for Thunderstore
Zip these four files together at the zip root: `QualityShareSuiteBridge.dll`, `manifest.json`, `README.md`, `icon.png` (the last three are in `thunderstore/`).

## Tested against
ItemQualities 0.8.8, ShareSuite 2.12.0.

## Credits
- [ShareSuite](https://thunderstore.io/c/riskofrain2/p/FunkFrog-and-Sipondo/ShareSuite/) by FunkFrog and Sipondo
- [Quality](https://thunderstore.io/c/riskofrain2/p/Goorakh/Quality/) by Goorakh
