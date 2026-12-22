using System;
using System.Collections.Generic;
using System.Reflection;
using AuroraPatch;
using HarmonyLib;

namespace StockpilesAndCommands
{
    /// <summary>
    /// Supply Logistics: everything about moving and stockpiling MSP and fuel, in one patch (Aurora C# 3.3.1).
    /// Replaces MspStockpileLimitMod, FuelStockpileLimitMod and StationUnloadOrdersMod.
    ///
    ///  Colony stockpile limits (drop-downs on the Industry tab: "Fuel Limit" and "MSP Limit")
    ///    - a colony at its limit stops producing (no Sorium / minerals / wealth used)
    ///    - Transfer Fuel to Colony (Up to Limit) / (Until Empty, Wait at Limit)
    ///    - Transfer Maint Supplies to Colony (Up to Limit) / (Until Empty, Wait at Limit)
    ///    - Refuel from Colony Until Full (Keep Limit)
    ///  Station orders
    ///    - Unload Fuel to Station (Wait until Minimum)
    ///    - Unload MSP to Station (Wait until Minimum)
    ///
    /// All seven orders are clones of vanilla orders and share one action-id remap in the fleet-order pass.
    /// Compatible with RefuelUntilFull (both transpile a3.a7; load order does not matter).
    /// </summary>
    public class StockpilesAndCommands : AuroraPatch.Patch
    {
        public override string Description =>
            "MSP and fuel logistics: per-colony stockpile limits (Industry tab drop-downs) that cap production and " +
            "limit unloading/refuelling orders, plus orders that unload fuel / MSP to a station and wait until the " +
            "ship is down to its minimum.";

        public override IEnumerable<string> Dependencies => new List<string>();

        private MethodInfo _orderPass;
        private MethodInfo _orderPassTranspiler;

        protected override void Loaded(Harmony harmony)
        {
            Log.Owner = this;
            LimitStore.Owner = this;
            LimitStore.Load();

            if (!string.IsNullOrEmpty(AuroraChecksum))
            {
                LogInfo("[StockpilesAndCommands] Aurora checksum " + AuroraChecksum + ". Written against Aurora C# 3.3.1; every " +
                        "patch target is re-verified structurally below, so a different build simply disables what no longer fits.");
            }

            // Everything is looked up and verified first. A feature whose targets don't look exactly like the build this
            // was written for is simply not enabled, so the game is never left half-patched.
            MethodInfo mspProduction = Anchors.FindMspProduction();
            MethodInfo fuelProduction = Anchors.FindFuelProduction();
            MethodInfo mspUnload = Anchors.FindFleetMethod(Anchors.IsMspUnload);
            MethodInfo fuelUnload = Anchors.FindFleetMethod(Anchors.IsFuelUnload);
            MethodInfo colonyRefuel = Anchors.FindFleetMethod(Anchors.IsColonyRefuel);
            MethodInfo stationFuel = Anchors.FindFleetMethod(Anchors.IsStationFuel);
            MethodInfo stationMsp = Anchors.FindFleetMethod(Anchors.IsStationMsp);
            MethodInfo ui = Anchors.FindIndustryRefresh();
            _orderPass = Anchors.FindOrderPass();
            MethodInfo actionLoader = Anchors.FindActionLoader();

            // ---------------------------------------------------------------- Production caps (independent of the orders)
            if (mspProduction != null)
            {
                harmony.Patch(mspProduction, new HarmonyMethod(Method(nameof(StockpileLimits.CapMspProductionPrefix))), null, null, null);
                StockpileLimits.MspProductionCapEnabled = true;
            }
            else LogError("[StockpilesAndCommands] MSP production cap NOT enabled: i7.ew(decimal, i7) not found or not the expected routine.");

            if (fuelProduction != null)
            {
                harmony.Patch(fuelProduction, new HarmonyMethod(Method(nameof(StockpileLimits.CapFuelProductionPrefix))), null, null, null);
                StockpileLimits.FuelProductionCapEnabled = true;
            }
            else LogError("[StockpilesAndCommands] Fuel production cap NOT enabled: i7.k(decimal, i7) not found or not the expected routine.");

            // ---------------------------------------------------------------- Orders
            // Every order needs a3.k3 (to register the clone) and the a3.a7 id remap (so the fleet-order pass reads our ids
            // as the vanilla action each was cloned from).
            if (actionLoader != null && _orderPass != null)
            {
                _orderPassTranspiler = EnableIdRemap(harmony, _orderPass, Anchors.ExpectedOrderPassIdReads, "a3.a7(decimal)");
            }
            else
            {
                LogError(string.Format(
                    "[StockpilesAndCommands] Fleet orders NOT enabled (DIM_MoveAction loader found={0}, a3.a7(decimal) found and reads the action id {1} times={2}). " +
                    "Aurora.exe probably changed (obfuscated names move between versions).",
                    actionLoader != null, Anchors.ExpectedOrderPassIdReads, _orderPass != null));
            }

            if (_orderPassTranspiler != null)
            {
                EnableUnloadOrder(harmony, "MSP unload orders", mspUnload,
                    nameof(StockpileLimits.MspUnloadTranspiler), nameof(StockpileLimits.MspUnloadPrefix), nameof(StockpileLimits.MspUnloadPostfix),
                    () => StockpileLimits.MspClampCount, Orders.MspUpToLimit, Orders.MspUntilEmpty);

                EnableUnloadOrder(harmony, "Fuel unload orders", fuelUnload,
                    nameof(StockpileLimits.FuelUnloadTranspiler), nameof(StockpileLimits.FuelUnloadPrefix), nameof(StockpileLimits.FuelUnloadPostfix),
                    () => StockpileLimits.FuelClampCount, Orders.FuelUpToLimit, Orders.FuelUntilEmpty);

                EnableKeepLimitRefuel(harmony, colonyRefuel);

                bool stationResolved = StationOrders.Resolve();
                EnableStationOrder(harmony, "Fuel station order", stationResolved ? stationFuel : null, Anchors.ExpectedStationFuelIdReads,
                    nameof(StationOrders.FuelPostfix), Orders.StationFuel);
                EnableStationOrder(harmony, "MSP station order", stationResolved ? stationMsp : null, Anchors.ExpectedStationMspIdReads,
                    nameof(StationOrders.MspPostfix), Orders.StationMsp);

                if (Orders.AnyEnabled)
                {
                    // Register the actions (a3.k3 runs before saved orders are loaded).
                    harmony.Patch(actionLoader, null, new HarmonyMethod(typeof(Orders).GetMethod(
                        nameof(Orders.RegisterActionsPostfix), BindingFlags.Static | BindingFlags.Public)), null, null);
                }
                else
                {
                    TryUnpatch(harmony, _orderPass, _orderPassTranspiler);
                }
            }

            // ---------------------------------------------------------------- UI
            if (ui != null)
            {
                harmony.Patch(ui, null, new HarmonyMethod(typeof(IndustryUi).GetMethod(
                    nameof(IndustryUi.RefreshPostfix), BindingFlags.Static | BindingFlags.Public)), null, null);
                IndustryUi.Enabled = true;
            }
            else
            {
                LogError("[StockpilesAndCommands] Drop-downs NOT added: the Industry-tab refresh method (i7.k with 20 controls) was not found. " +
                         "Limits already saved in limits.json are still honoured, but cannot be edited.");
            }

            LogInfo(string.Format(
                "[StockpilesAndCommands] Active. Production caps: MSP {0}, Fuel {1} | Industry-tab drop-downs: {2} | Orders: {3}",
                OnOff(StockpileLimits.MspProductionCapEnabled), OnOff(StockpileLimits.FuelProductionCapEnabled), OnOff(IndustryUi.Enabled),
                DescribeOrders()));
        }

        // ------------------------------------------------------------------ feature enablers

        /// <summary>Patches the order pass so our ids read as vanilla ids. Returns the transpiler (to unpatch it later) or null if it did not fit.</summary>
        private MethodInfo EnableIdRemap(Harmony harmony, MethodInfo target, int expectedReads, string label)
        {
            MethodInfo transpiler = typeof(Orders).GetMethod(nameof(Orders.RemapTranspiler), BindingFlags.Static | BindingFlags.Public);
            harmony.Patch(target, null, null, new HarmonyMethod(transpiler), null);

            int found;
            Orders.RemapCounts.TryGetValue(target, out found);
            if (found != expectedReads)
            {
                TryUnpatch(harmony, target, transpiler);
                LogError(string.Format("[StockpilesAndCommands] Fleet orders NOT enabled: expected {0} action-id reads in {1} but patched {2}.",
                    expectedReads, label, found));
                return null;
            }
            return transpiler;
        }

        private void EnableUnloadOrder(Harmony harmony, string label, MethodInfo target, string transpilerName, string prefixName,
                                       string postfixName, Func<int> clampCount, OrderDef upTo, OrderDef untilEmpty)
        {
            if (target == null)
            {
                LogError("[StockpilesAndCommands] " + label + " NOT enabled: the ship -> colony transfer method was not found exactly once " +
                         "(obfuscated names move between versions).");
                return;
            }

            // Transpiler alone first, so we can back out cleanly.
            MethodInfo transpiler = Method(transpilerName);
            harmony.Patch(target, null, null, new HarmonyMethod(transpiler), null);
            if (clampCount() != 1)
            {
                int found = clampCount();
                TryUnpatch(harmony, target, transpiler);
                LogError(string.Format("[StockpilesAndCommands] {0} NOT enabled: expected 1 surplus calculation in {1} but patched {2}.", label, target.Name, found));
                return;
            }

            // The "wait at limit" bookkeeping around the transfer method.
            harmony.Patch(target, new HarmonyMethod(Method(prefixName)), new HarmonyMethod(Method(postfixName)), null, null);

            upTo.Enabled = true;
            untilEmpty.Enabled = true;
        }

        private void EnableKeepLimitRefuel(Harmony harmony, MethodInfo target)
        {
            if (target == null)
            {
                LogError("[StockpilesAndCommands] \"" + Orders.FuelKeepLimit.Name + "\" NOT enabled: the colony -> ship refuel method (gj.b9) was not found exactly once.");
                return;
            }

            harmony.Patch(target,
                new HarmonyMethod(Method(nameof(StockpileLimits.KeepLimitPrefix))),
                new HarmonyMethod(Method(nameof(StockpileLimits.KeepLimitPostfix))),
                null,
                new HarmonyMethod(Method(nameof(StockpileLimits.KeepLimitFinalizer))));

            StockpileLimits.KeepLimitRefuelEnabled = true;
            Orders.FuelKeepLimit.Enabled = true;
        }

        private void EnableStationOrder(Harmony harmony, string label, MethodInfo target, int expectedReads, string postfixName, OrderDef order)
        {
            if (target == null)
            {
                LogError("[StockpilesAndCommands] " + label + " NOT enabled: the fleet -> station transfer method was not found exactly once.");
                return;
            }

            // These methods re-read the action id themselves, so they get the same remap as the order pass.
            MethodInfo transpiler = EnableIdRemap(harmony, target, expectedReads, "gj." + target.Name);
            if (transpiler == null) return;

            harmony.Patch(target, null, new HarmonyMethod(typeof(StationOrders).GetMethod(postfixName, BindingFlags.Static | BindingFlags.Public)), null, null);
            order.Enabled = true;
        }

        // ------------------------------------------------------------------ helpers

        private static MethodInfo Method(string name)
        {
            return typeof(StockpileLimits).GetMethod(name, BindingFlags.Static | BindingFlags.Public);
        }

        private void TryUnpatch(Harmony harmony, MethodInfo original, MethodInfo patch)
        {
            try { harmony.Unpatch(original, patch); }
            catch (Exception e) { LogError("[StockpilesAndCommands] Could not remove patch from " + original.Name + ": " + e.Message); }
        }

        private static string OnOff(bool on) { return on ? "Enabled" : "DISABLED"; }

        private static string DescribeOrders()
        {
            List<string> parts = new List<string>();
            foreach (OrderDef d in Orders.All)
            {
                parts.Add(string.Format("\"{0}\" (id {1}): {2}", d.Name, d.Id, OnOff(d.Enabled)));
            }
            return string.Join("; ", parts.ToArray());
        }
    }
}
