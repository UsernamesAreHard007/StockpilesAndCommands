using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace StockpilesAndCommands
{
    /// <summary>
    /// Per-colony MSP and fuel stockpile limits, and the fleet orders that respect them. MSP and fuel are the same
    /// feature with different fields, so the logic is written once and parameterised by <see cref="Resource"/>.
    ///
    ///   Production cap      i7.ew(decimal,i7) (MSP) / i7.k(decimal,i7) (fuel)   prefix
    ///   Unload clamp        gj.cc (MSP) / gj.cb (fuel)   transpiler: clamps each ship's unloadable surplus to the room left
    ///   Wait at limit       same methods   prefix/postfix: keeps the "Until Empty" order queued while the colony is full
    ///   Keep-limit refuel   gj.b9   prefix/postfix/finalizer: ships take fuel only from the part above the colony's limit
    ///
    /// A colony with no limit set is treated as unlimited, so on those colonies every order behaves like its vanilla twin.
    /// </summary>
    internal static class StockpileLimits
    {
        internal static bool MspProductionCapEnabled;
        internal static bool FuelProductionCapEnabled;
        internal static bool KeepLimitRefuelEnabled;

        internal static int MspClampCount;
        internal static int FuelClampCount;

        private static bool _mspClamped;
        private static bool _fuelClamped;

        // ------------------------------------------------------------------ resource accessors

        private static decimal Stock(Resource kind, global::i7 colony) { return kind == Resource.Msp ? colony.a5 : colony.bc; }
        private static decimal Rate(Resource kind, global::i7 colony) { return kind == Resource.Msp ? colony.df : colony.de; }
        private static bool ProductionOn(Resource kind, global::i7 colony) { return kind == Resource.Msp ? colony.bq : colony.bo; }

        // ------------------------------------------------------------------ production cap

        /// <summary>
        /// Vanilla produces rate * fraction and spends minerals / Sorium (and wealth) in proportion to what it made, so:
        /// at or above the limit skip the whole routine (nothing is made, nothing is spent); otherwise shorten the time
        /// slice so the stockpile ends exactly on the limit.
        /// </summary>
        private static bool CapProduction(Resource kind, global::i7 colony, ref decimal fraction)
        {
            try
            {
                if (colony == null || !ProductionOn(kind, colony)) return true;

                decimal limit = LimitStore.Get(kind, colony.aw);
                if (limit <= 0m) return true;

                decimal room = limit - Stock(kind, colony);
                if (room <= 0m) return false;

                decimal rate = Rate(kind, colony);
                if (rate > 0m && rate * fraction > room) fraction = room / rate;
            }
            catch (Exception e)
            {
                Log.Once("CapProduction(" + kind + ") error: " + e);
            }
            return true;
        }

        /// <summary>Prefix on i7.ew(decimal fractionOfYear, i7 other) - MSP production.</summary>
        public static bool CapMspProductionPrefix(global::i7 __instance, ref decimal __0)
        {
            return CapProduction(Resource.Msp, __instance, ref __0);
        }

        /// <summary>Prefix on i7.k(decimal fractionOfYear, i7 other) - fuel refinery output.</summary>
        public static bool CapFuelProductionPrefix(global::i7 __instance, ref decimal __0)
        {
            return CapProduction(Resource.Fuel, __instance, ref __0);
        }

        // ------------------------------------------------------------------ unload clamp (transpilers)

        /// <summary>
        /// gj.cc / gj.cb: right after the per-ship surplus is stored (the local that follows the read of the class
        /// minimum), run it through the clamp method. Everything after that is vanilla: a smaller surplus simply means the
        /// ship "finishes" sooner, so vanilla returns spare time and the order completes. The stack is empty there.
        /// </summary>
        private static IEnumerable<CodeInstruction> BuildUnloadTranspiler(IEnumerable<CodeInstruction> instructions,
            string classMinimumField, string clampMethodName, out int clamps)
        {
            MethodInfo clamp = AccessTools.Method(typeof(StockpileLimits), clampMethodName);
            FieldInfo minimum = AccessTools.Field(typeof(global::ak), classMinimumField);
            List<CodeInstruction> result = new List<CodeInstruction>();
            int count = 0;
            bool sawMinimum = false;

            foreach (CodeInstruction ins in instructions)
            {
                result.Add(ins);

                if (ins.opcode == OpCodes.Ldfld && ins.operand as FieldInfo == minimum)
                {
                    sawMinimum = true;
                    continue;
                }

                if (!sawMinimum) continue;

                CodeInstruction load = Anchors.LoadMatchingStore(ins);
                if (load == null) continue; // not the store yet (op_Implicit / op_Subtraction in between)

                sawMinimum = false;
                result.Add(new CodeInstruction(OpCodes.Ldloc_0));   // colony (i7)
                result.Add(new CodeInstruction(OpCodes.Ldarg_2));   // order (ic)
                result.Add(load);                                   // surplus
                result.Add(new CodeInstruction(OpCodes.Call, clamp));
                result.Add(new CodeInstruction(ins.opcode, ins.operand)); // surplus = Clamp(...)
                count++;
            }

            clamps = count;
            return result;
        }

        public static IEnumerable<CodeInstruction> MspUnloadTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            int n;
            IEnumerable<CodeInstruction> result = BuildUnloadTranspiler(instructions, "bc", nameof(ClampMspSurplus), out n);
            MspClampCount = n;
            return result;
        }

        public static IEnumerable<CodeInstruction> FuelUnloadTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            int n;
            IEnumerable<CodeInstruction> result = BuildUnloadTranspiler(instructions, "bb", nameof(ClampFuelSurplus), out n);
            FuelClampCount = n;
            return result;
        }

        /// <summary>How much of a ship's surplus may go to this colony. Only our two orders, only on colonies with a limit.</summary>
        private static decimal Clamp(Resource kind, global::i7 colony, global::ic order, decimal surplus, OrderDef upTo, OrderDef untilEmpty)
        {
            try
            {
                if (colony == null || order == null || order.h == null) return surplus;

                int actionId = (int)order.h.b;
                if (actionId != upTo.Id && actionId != untilEmpty.Id) return surplus;

                decimal limit = LimitStore.Get(kind, colony.aw);
                if (limit <= 0m) return surplus; // no limit set: vanilla behaviour

                decimal room = limit - Stock(kind, colony);
                if (room < 0m) room = 0m;

                if (surplus > room)
                {
                    if (kind == Resource.Msp) _mspClamped = true; else _fuelClamped = true; // ship will still hold some
                    return room;
                }
                return surplus;
            }
            catch (Exception e)
            {
                Log.Once("Clamp(" + kind + ") error: " + e);
                return surplus;
            }
        }

        public static decimal ClampMspSurplus(global::i7 colony, global::ic order, decimal surplus)
        {
            return Clamp(Resource.Msp, colony, order, surplus, Orders.MspUpToLimit, Orders.MspUntilEmpty);
        }

        public static decimal ClampFuelSurplus(global::i7 colony, global::ic order, decimal surplus)
        {
            return Clamp(Resource.Fuel, colony, order, surplus, Orders.FuelUpToLimit, Orders.FuelUntilEmpty);
        }

        // ------------------------------------------------------------------ "Until Empty, Wait at Limit"

        public static void MspUnloadPrefix() { _mspClamped = false; }
        public static void FuelUnloadPrefix() { _fuelClamped = false; }

        /// <summary>
        /// "Until Empty" orders only. If a ship was held back by the limit, vanilla thinks that ship is done and returns
        /// spare time (= order finished). Report the whole slice as used instead, so the order stays queued and the ship
        /// waits in orbit; it unloads again as soon as the colony drops below its limit. If no ship was held back the
        /// ships really are empty and vanilla's completion stands.
        /// </summary>
        private static void WaitAtLimit(bool clamped, global::ic order, OrderDef untilEmpty, ref decimal result, string what)
        {
            try
            {
                if (!clamped || result <= 0m) return;
                if (order == null || order.h == null || (int)order.h.b != untilEmpty.Id) return;
                result = 0m;
            }
            catch (Exception e)
            {
                Log.Once(what + " wait-at-limit error: " + e);
            }
        }

        public static void MspUnloadPostfix(global::ic __1, ref decimal __result)
        {
            bool clamped = _mspClamped;
            _mspClamped = false;
            WaitAtLimit(clamped, __1, Orders.MspUntilEmpty, ref __result, "MSP");
        }

        public static void FuelUnloadPostfix(global::ic __1, ref decimal __result)
        {
            bool clamped = _fuelClamped;
            _fuelClamped = false;
            WaitAtLimit(clamped, __1, Orders.FuelUntilEmpty, ref __result, "Fuel");
        }

        // ------------------------------------------------------------------ Refuel from colony, keeping the limit (gj.b9)

        /// <summary>
        /// Prefix on gj.b9(decimal, ic), our order only. Vanilla refuels from the whole stockpile (i7.bc). To keep the limit
        /// on the planet, hide it: lower i7.bc by the reserve (the colony's Fuel Limit, or the whole stock if that is
        /// smaller) for the duration of the call. Vanilla then only ever sees - and can only take - the part above the limit,
        /// including its own "colony is empty" exits. <see cref="KeepLimitFinalizer"/> puts the reserve back.
        /// A colony with no limit set hides nothing.
        /// </summary>
        public static void KeepLimitPrefix(global::ic __1, out decimal __state)
        {
            __state = 0m;
            try
            {
                if (!KeepLimitRefuelEnabled || __1 == null || __1.h == null || (int)__1.h.b != Orders.FuelKeepLimit.Id) return;

                global::i7 colony = __1.g;
                if (colony == null) return;

                decimal limit = LimitStore.Get(Resource.Fuel, colony.aw);
                if (limit <= 0m) return; // no limit set: vanilla behaviour

                decimal stock = colony.bc;
                if (stock <= 0m) return;

                decimal reserve = stock < limit ? stock : limit;
                colony.bc = stock - reserve;
                __state = reserve;
            }
            catch (Exception e)
            {
                Log.Once("KeepLimitPrefix error: " + e);
            }
        }

        /// <summary>
        /// Postfix on gj.b9, our order only. Vanilla returns the unused part of the time slice and the order pass ends the
        /// order whenever that is greater than 0 - which also happens when the colony simply has nothing (above the reserve)
        /// to give. If ships still need fuel and the colony is able to refuel, report the whole slice as used so the order
        /// stays queued and tries again next increment ("Until Full"). If everyone is full, vanilla's completion stands.
        /// A colony with no refuelling capability ends the order, as in vanilla, rather than waiting forever.
        /// </summary>
        public static void KeepLimitPostfix(global::gj __instance, global::ic __1, ref decimal __result)
        {
            try
            {
                if (!KeepLimitRefuelEnabled || __instance == null || __1 == null || __1.h == null) return;
                if ((int)__1.h.b != Orders.FuelKeepLimit.Id) return;

                // Vanilla used the whole slice: still refuelling this increment.
                if (__result <= 0m) return;

                global::i7 colony = __1.g;
                if (colony == null) return;
                if (colony.k(global::Aurora.AuroraProductionCategory.RefuellingPoint) <= 0m) return;

                if (!AnyShipNeedsFuel(__instance, __1)) return;

                __result = 0m;
            }
            catch (Exception e)
            {
                Log.Once("KeepLimitPostfix error: " + e);
            }
        }

        /// <summary>Finalizer on gj.b9: always gives the hidden reserve back (also if vanilla threw), and passes any exception on.</summary>
        public static Exception KeepLimitFinalizer(global::ic __1, decimal __state, Exception __exception)
        {
            try
            {
                if (__state > 0m && __1 != null && __1.g != null) __1.g.bc += __state;
            }
            catch (Exception e)
            {
                Log.Once("KeepLimitFinalizer error: " + e);
            }
            return __exception;
        }

        /// <summary>True if any ship in the fleet is below its fuel target. Same capacity call and optional per-order
        /// quantity as vanilla gj.b9, so "full" means what vanilla means by it.</summary>
        private static bool AnyShipNeedsFuel(global::gj fleet, global::ic order)
        {
            List<global::a5> ships = fleet.dx();
            if (ships == null) return false;

            foreach (global::a5 ship in ships)
            {
                if (ship == null) continue;

                decimal capacity = ship.bf(global::Aurora.AuroraComponentType.FuelStorage, false);
                decimal target = capacity;
                if (order.t > 0m && order.t < capacity) target = order.t;
                if (target - ship.cc > 0m) return true;
            }
            return false;
        }
    }
}
