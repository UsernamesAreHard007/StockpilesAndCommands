using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace StockpilesAndCommands
{
    /// <summary>
    /// One definition per custom fleet order. Every order is a CLONE of a vanilla DIM_MoveAction row: the clone has the
    /// same requirement and destination flags, so Aurora's own order-list builder offers it for exactly the same fleets
    /// and targets, with no extra UI code. Inside the fleet-order pass the clone's id is read as the vanilla id
    /// (see <see cref="Orders.Remap"/>), so vanilla code routes it to the vanilla routine; the feature patches then add
    /// the new behaviour for the clone's own id only.
    ///
    /// The ids are stored in saved games (FCT_MoveOrders.MoveActionID): don't change them once fleets have these queued.
    /// Aurora uses 1..237, RefuelUntilFullMod uses 5100/5101.
    /// </summary>
    internal sealed class OrderDef
    {
        public int Id;
        public int VanillaId;
        public string Name;
        public int DisplayOrder;
        public bool Enabled; // set by the feature that implements it, only once that feature verified OK
    }

    internal static class Orders
    {
        // ---- MSP stockpile limit orders (clones of 129 "Transfer Maint Supplies to Colony"; vanilla display order 930)
        public static readonly OrderDef MspUpToLimit = new OrderDef { Id = 5300, VanillaId = 129, DisplayOrder = 931, Name = "Transfer Maint Supplies to Colony (Up to Limit)" };
        public static readonly OrderDef MspUntilEmpty = new OrderDef { Id = 5301, VanillaId = 129, DisplayOrder = 932, Name = "Transfer Maint Supplies to Colony (Until Empty, Wait at Limit)" };

        // ---- Fuel stockpile limit orders (clones of 67 "Transfer Fuel to Colony"; vanilla display order 701)
        public static readonly OrderDef FuelUpToLimit = new OrderDef { Id = 5310, VanillaId = 67, DisplayOrder = 702, Name = "Transfer Fuel to Colony (Up to Limit)" };
        public static readonly OrderDef FuelUntilEmpty = new OrderDef { Id = 5311, VanillaId = 67, DisplayOrder = 703, Name = "Transfer Fuel to Colony (Until Empty, Wait at Limit)" };

        // ---- Refuel from a colony but keep its Fuel Limit as a reserve (clone of 7 "Refuel from Colony"; vanilla 550,
        //      Refuel Stationary Fleet = 552..555, RefuelUntilFullMod = 551/556)
        public static readonly OrderDef FuelKeepLimit = new OrderDef { Id = 5312, VanillaId = 7, DisplayOrder = 557, Name = "Refuel from Colony Until Full (Keep Limit)" };

        // ---- Station orders (clones of 230 "Refuel Stationary Fleet" / 231 "Resupply Stationary Fleet")
        public static readonly OrderDef StationFuel = new OrderDef { Id = 5320, VanillaId = 230, DisplayOrder = 558, Name = "Unload Fuel to Station (Wait until Minimum)" };
        public static readonly OrderDef StationMsp = new OrderDef { Id = 5321, VanillaId = 231, DisplayOrder = 564, Name = "Unload MSP to Station (Wait until Minimum)" };

        public static readonly OrderDef[] All =
        {
            MspUpToLimit, MspUntilEmpty, FuelUpToLimit, FuelUntilEmpty, FuelKeepLimit, StationFuel, StationMsp
        };

        public static bool AnyEnabled
        {
            get { foreach (OrderDef d in All) if (d.Enabled) return true; return false; }
        }

        /// <summary>Per patched method: how many action-id reads the remap transpiler followed with a Remap call (last run).</summary>
        internal static readonly Dictionary<MethodBase, int> RemapCounts = new Dictionary<MethodBase, int>();

        // ------------------------------------------------------------------ id remapping

        /// <summary>
        /// Transpiler for a3.a7 (fleet-order pass) and for gj.w / gj.b6 (which re-read the id themselves): after every
        /// action-id read, pass the id through <see cref="Remap"/>. The read is either vanilla "ldfld h6::b" or a call
        /// to RefuelUntilFullMod's "MapActionId(h6)" (if that mod patched first). Adding a call AFTER the read, rather
        /// than replacing it, is what lets several mods transpile the same method in any load order.
        /// </summary>
        public static IEnumerable<CodeInstruction> RemapTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            MethodInfo remap = AccessTools.Method(typeof(Orders), nameof(Remap));
            List<CodeInstruction> result = new List<CodeInstruction>();
            int inserted = 0;

            foreach (CodeInstruction ins in instructions)
            {
                result.Add(ins);
                if (IsActionIdRead(ins))
                {
                    result.Add(new CodeInstruction(OpCodes.Call, remap));
                    inserted++;
                }
            }

            // Harmony re-runs transpilers whenever another mod patches the same method: "last run", not a total.
            RemapCounts[original] = inserted;
            return result;
        }

        private static bool IsActionIdRead(CodeInstruction ins)
        {
            if (ins.opcode == OpCodes.Ldfld)
            {
                FieldInfo field = ins.operand as FieldInfo;
                return field != null && field.DeclaringType == typeof(global::h6) && field.Name == "b";
            }
            if (ins.opcode == OpCodes.Call)
            {
                MethodInfo method = ins.operand as MethodInfo;
                if (method == null || !method.IsStatic || method.Name != "MapActionId" || method.ReturnType != typeof(int)) return false;
                ParameterInfo[] ps = method.GetParameters();
                return ps.Length == 1 && ps[0].ParameterType == typeof(global::h6);
            }
            return false;
        }

        /// <summary>int32 -> int32 (the action id already on the stack). Our ids read as the vanilla action they were cloned from.</summary>
        public static int Remap(int actionId)
        {
            if (actionId < 5300 || actionId > 5321) return actionId; // fast path: nearly every id is vanilla
            foreach (OrderDef d in All)
            {
                if (d.Id == actionId) return d.VanillaId;
            }
            return actionId;
        }

        // ------------------------------------------------------------------ registration (a3.k3 postfix)

        /// <summary>
        /// Postfix on a3.k3() (loads DIM_MoveAction into a3.b7, before saved orders are loaded): adds a clone of the
        /// vanilla action under each enabled order's id.
        /// </summary>
        public static void RegisterActionsPostfix(global::a3 __instance)
        {
            try
            {
                if (__instance == null || __instance.b7 == null) return;
                foreach (OrderDef def in All)
                {
                    if (def.Enabled) RegisterClone(__instance, def);
                }
            }
            catch (Exception e)
            {
                Log.Once("RegisterActionsPostfix error: " + e);
            }
        }

        private static void RegisterClone(global::a3 game, OrderDef def)
        {
            global::fv key = (global::fv)def.Id;
            if (game.b7.ContainsKey(key)) return;

            global::h6 vanilla;
            if (!game.b7.TryGetValue((global::fv)def.VanillaId, out vanilla) || vanilla == null)
            {
                Log.Once("DIM_MoveAction " + def.VanillaId + " not found; \"" + def.Name + "\" not registered.");
                return;
            }

            global::h6 action = new global::h6();
            foreach (FieldInfo field in typeof(global::h6).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                field.SetValue(action, field.GetValue(vanilla));
            }

            action.b = key;                  // MoveActionID
            action.d = def.DisplayOrder;     // DisplayOrder
            action.w = false;                // SpecifyQuantity off: these orders always move what they can
            action.z = def.Name;             // Description

            game.b7.Add(key, action);
        }
    }

    internal static class Log
    {
        internal static AuroraPatch.Patch Owner;
        private static bool _loggedError;

        /// <summary>Logs only the first runtime error, so a bug in a per-increment hook can't flood the log.</summary>
        internal static void Once(string message)
        {
            if (_loggedError || Owner == null) return;
            _loggedError = true;
            Owner.LogError("[StockpilesAndCommands] " + message);
        }
    }
}
