# StockpilesAndCommands (AuroraPatch mod)

**Targets Aurora C# 3.3.1.** (One merged patch that replaces **MspStockpileLimitMod**, **FuelStockpileLimitMod**, and **StationUnloadOrdersMod** from 2.7.1. Uses structural IL verification in `Anchors.cs` and fails closed per feature if anything no longer matches.)

Adds **Fuel Limit** and **MSP Limit** drop-downs directly to each colony's **Industry** tab (stopping production at the limit so no Sorium, minerals, or wealth are wasted), along with **seven cloned fleet orders** for limit-aware transfers, reserve-keeping refuels, and waiting station unloads:

| Order | Behaviour |
|---|---|
| **Transfer Fuel to Colony (Up to Limit)** | Unloads what the colony has room for up to its Fuel Limit, then completes and moves on |
| **Transfer Fuel to Colony (Until Empty, Wait at Limit)** | Waits in orbit while the colony is at its Fuel Limit; completes once the ship is empty |
| **Transfer Maint Supplies to Colony (Up to Limit)** | Same, for MSP |
| **Transfer Maint Supplies to Colony (Until Empty, Wait at Limit)** | Same, for MSP |
| **Refuel from Colony Until Full (Keep Limit)** | Ships take fuel only from stockpile *above* the colony's Fuel Limit; waits until every ship is full |
| **Unload Fuel to Station (Wait until Minimum)** | Unloads to a stationary fleet and waits until your ships are down to their class minimum fuel |
| **Unload MSP to Station (Wait until Minimum)** | Same, for MSP |

Pick a preset or type any amount (`250m`, `1.5b`, `50k`, `500000`). Setting **No limit** keeps vanilla behaviour.

<img width="809" height="99" alt="Screenshot 2026-12-22 164054" src="https://github.com/user-attachments/assets/852799f3-2bf7-4820-abf6-07b83c8fac56" />

> [!CAUTION]
> **Do not report bugs on a modded save file.** Never submit bug reports to the Aurora developer using a save file created or played with this (or any other) mod installed.

## What problem it solves

In vanilla Aurora, fuel refineries and maintenance facilities run indefinitely until stopped manually, burning through Sorium, minerals, and wealth past what you want stockpiled. Likewise, unloading to a colony or station either dumps everything or ends immediately when the target fills up. This mod consolidates per-colony production caps, limit-aware colony orders, reserve-protecting refuels, and wait-until-minimum station unloads into a single AuroraPatch mod.

## Other Info
I have not yet tested Deep Space Populations and how this will interact with them.
The limits are stored in a .json file in the StockpilesAndCommands patch folder. 

## Install

1. **Remove old 2.7.1 folders** if present: delete `Patches\MspStockpileLimitMod`, `Patches\FuelStockpileLimitMod`, and `Patches\StationUnloadOrdersMod`.
2. Ensure **AuroraPatch** is already installed in your Aurora folder (providing `AuroraPatch.exe` and `0Harmony.dll`).
3. Download the release `.zip` and extract it into `<Aurora>\Patches\` so that `StockpilesAndCommands.dll` sits inside `<Aurora>\Patches\StockpilesAndCommands\`.
4. Launch Aurora via `AuroraPatch.exe` and check `AuroraPatch.log` for `[StockpilesAndCommands] Active.` confirming every feature is `Enabled`.

## Building from source

If you prefer to compile the mod yourself:

1. Ensure the **.NET Framework 4.8 targeting pack** and **.NET SDK** are installed.
2. Open a terminal in the project folder and run:
   ```powershell
   dotnet build -c Release -p:AuroraRoot="C:\Path\To\Aurora"
