using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Windows.Forms;
using HarmonyLib;

namespace StockpilesAndCommands
{
    /// <summary>
    /// Everything that depends on Aurora's obfuscated names lives here (and in the small per-feature
    /// "Verify" checks), so the next Aurora update only needs this file re-pointed.
    ///
    /// Names verified against Aurora C# 3.3.1 (2.7.1 name in brackets):
    ///
    ///   a3 [a0]   root game object            gj [f4]  fleet            ic [hu]  a queued fleet order
    ///   h6 [ho]   a move action (DIM_MoveAction row)                     fv [fj]  MoveActionID enum
    ///   i7 [h1]   colony (population)         a5 [a2]  ship             ak [ah]  ship class
    ///
    ///   h6.b  MoveActionID   h6.d DisplayOrder   h6.w SpecifyQuantity   h6.z Description   a3.b7 [b5] actions by id
    ///   ic.g  destination colony   ic.h  the order's action (h6)   ic.l  target fleet id   ic.t  quantity
    ///
    ///   i7.bc [a7] fuel stockpile     i7.de [c6] fuel production per year   i7.bo [bj] refinery switched on
    ///   i7.a5 [a3] MSP stockpile      i7.df [c7] MSP production per year    i7.bq [bl] MSP production on
    ///   i7.aw [au] PopulationID
    ///   a5.cc [ca] ship fuel          a5.b2 [b0] ship MSP          a5.aw [aw] ship's class (ak)
    ///   ak.bb [a9] class MinimumFuel  ak.bc [ba] class MinimumSupplies
    ///
    ///   a3.a7(decimal) [a0.a6]  fleet-order pass. Reads the action id (h6.b) 12 times. It dispatches to gj.* and the
    ///                           returned time is the UNUSED time: > 0 = order finished, 0 = keep it queued.
    ///   a3.k3()        [a0.kq]  loads DIM_MoveAction into a3.b7.
    ///   gj.cb [f4.b6]  ship -> colony FUEL transfer   (action 67)    surplus = a5.cc - ak.bb  is local 7
    ///   gj.cc [f4.b7]  ship -> colony MSP transfer    (action 129)   surplus = a5.b2 - ak.bc  is local 9
    ///   gj.b9 [f4.b4]  colony -> ship refuel          (action 7)
    ///   gj.w  [f4.u]   fleet -> stationary fleet FUEL (actions 210/230/233/234)
    ///   gj.b6 [f4.b1]  fleet -> stationary fleet MSP  (actions 224/231)
    ///   i7.k(decimal, i7)   [h1.k]   fuel refinery output for one increment
    ///   i7.ew(decimal, i7)  [h1.eg]  MSP production for one increment
    ///   i7.k(<20 controls>) [h1.k]   Industry-tab refresher; parameter 13 is cmdRefinery, 14 is cmdMaintenance
    /// </summary>
    internal static class Anchors
    {
        internal const BindingFlags AllDeclared = BindingFlags.Instance | BindingFlags.Static |
                                                  BindingFlags.Public | BindingFlags.NonPublic |
                                                  BindingFlags.DeclaredOnly;

        // Per-feature structural constants (all read from the 3.3.1 IL).
        internal const int ExpectedOrderPassIdReads = 12;   // a3.a7(decimal)
        internal const int ExpectedStationFuelIdReads = 6;  // gj.w
        internal const int ExpectedStationMspIdReads = 2;   // gj.b6
        internal const int FuelSurplusLocal = 7;            // gj.cb
        internal const int MspSurplusLocal = 9;             // gj.cc
        internal const int RefineryButtonParam = 13;        // i7.k(20 controls)
        internal const int MaintenanceButtonParam = 14;
        internal const string MoveActionTableMarker = "SELECT * FROM DIM_MoveAction";

        // ------------------------------------------------------------------ IL inspection

        /// <summary>
        /// Counts instructions in the method's ORIGINAL IL (reflection never sees other mods' patches) that use the
        /// given single-byte opcode with <paramref name="member"/>'s metadata token as operand.
        /// </summary>
        internal static int CountReferences(MethodBase method, OpCode opcode, MemberInfo member)
        {
            if (method == null || member == null) return 0;
            MethodBody body = method.GetMethodBody();
            if (body == null) return 0;
            byte[] il = body.GetILAsByteArray();
            if (il == null) return 0;

            byte op = (byte)opcode.Value;
            int token = member.MetadataToken;
            int count = 0;
            for (int idx = 0; idx + 4 < il.Length; idx++)
            {
                if (il[idx] == op && BitConverter.ToInt32(il, idx + 1) == token) count++;
            }
            return count;
        }

        internal static bool ILHasInt32Constant(MethodBase method, int value)
        {
            MethodBody body = method.GetMethodBody();
            if (body == null) return false;
            byte[] il = body.GetILAsByteArray();
            if (il == null) return false;
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] == (byte)OpCodes.Ldc_I4.Value && BitConverter.ToInt32(il, i + 1) == value) return true;
            }
            return false;
        }

        internal static bool ILLoadsString(MethodBase method, string marker)
        {
            MethodBody body = method.GetMethodBody();
            if (body == null) return false;
            byte[] il = body.GetILAsByteArray();
            if (il == null) return false;
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x72 || il[i + 4] != 0x70) continue; // ldstr <string token>
                try
                {
                    if (method.Module.ResolveString(BitConverter.ToInt32(il, i + 1)) == marker) return true;
                }
                catch (Exception) { /* operand bytes of some other instruction */ }
            }
            return false;
        }

        internal static FieldInfo ActionIdField { get { return AccessTools.Field(typeof(global::h6), "b"); } }

        // ------------------------------------------------------------------ Finders (each returns null if not found exactly once)

        /// <summary>a3.a7(decimal): the fleet-order pass.</summary>
        internal static MethodInfo FindOrderPass()
        {
            MethodInfo m = AccessTools.Method(typeof(global::a3), "a7", new[] { typeof(decimal) });
            return m != null && CountReferences(m, OpCodes.Ldfld, ActionIdField) == ExpectedOrderPassIdReads ? m : null;
        }

        /// <summary>a3.k3(): the method that loads DIM_MoveAction (found by its SQL string, not by name).</summary>
        internal static MethodInfo FindActionLoader()
        {
            MethodInfo found = null;
            foreach (MethodInfo m in typeof(global::a3).GetMethods(AllDeclared))
            {
                if (m.IsStatic || m.GetParameters().Length != 0 || m.ReturnType != typeof(void)) continue;
                if (!ILLoadsString(m, MoveActionTableMarker)) continue;
                if (found != null) return null; // ambiguous
                found = m;
            }
            return found;
        }

        /// <summary>First (decimal, ic) -> decimal method of gj that satisfies <paramref name="shape"/>; null unless exactly one.</summary>
        internal static MethodInfo FindFleetMethod(Func<MethodInfo, bool> shape)
        {
            MethodInfo found = null;
            foreach (MethodInfo m in typeof(global::gj).GetMethods(AllDeclared))
            {
                if (m.IsStatic || m.ReturnType != typeof(decimal)) continue;
                ParameterInfo[] ps = m.GetParameters();
                if (ps.Length != 2 || ps[0].ParameterType != typeof(decimal) || ps[1].ParameterType != typeof(global::ic)) continue;
                if (!shape(m)) continue;
                if (found != null) return null; // ambiguous
                found = m;
            }
            return found;
        }

        private static bool LocalsOk(MethodInfo m, int surplusLocal)
        {
            MethodBody body = m.GetMethodBody();
            if (body == null || body.LocalVariables.Count <= surplusLocal) return false;
            return body.LocalVariables[0].LocalType == typeof(global::i7)
                && body.LocalVariables[surplusLocal].LocalType == typeof(decimal);
        }

        /// <summary>gj.cb: ship -> colony fuel transfer. Reads the class minimum fuel exactly once.</summary>
        internal static bool IsFuelUnload(MethodInfo m)
        {
            return CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::ak), "bb")) == 1
                && CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::a5), "cc")) >= 1
                && CountReferences(m, OpCodes.Stfld, AccessTools.Field(typeof(global::i7), "bc")) >= 1
                && LocalsOk(m, FuelSurplusLocal);
        }

        /// <summary>gj.cc: ship -> colony MSP transfer. Reads the class minimum supplies exactly once.</summary>
        internal static bool IsMspUnload(MethodInfo m)
        {
            return CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::ak), "bc")) == 1
                && CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::a5), "b2")) >= 1
                && CountReferences(m, OpCodes.Stfld, AccessTools.Field(typeof(global::i7), "a5")) >= 1
                && LocalsOk(m, MspSurplusLocal);
        }

        /// <summary>gj.b9: colony -> ship refuel. Stores both stockpile and ship fuel twice and never reads a class reserve.</summary>
        internal static bool IsColonyRefuel(MethodInfo m)
        {
            return CountReferences(m, OpCodes.Stfld, AccessTools.Field(typeof(global::i7), "bc")) == 2
                && CountReferences(m, OpCodes.Stfld, AccessTools.Field(typeof(global::a5), "cc")) == 2
                && CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::i7), "bc")) >= 3
                && CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::ic), "g")) >= 1
                && CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::ak), "bb")) == 0;
        }

        /// <summary>gj.w: fleet -> stationary fleet fuel transfer (actions 210/230/233/234).</summary>
        internal static bool IsStationFuel(MethodInfo m)
        {
            return CountReferences(m, OpCodes.Ldfld, ActionIdField) == ExpectedStationFuelIdReads
                && ILHasInt32Constant(m, 210) && ILHasInt32Constant(m, 230)
                && ILHasInt32Constant(m, 233) && ILHasInt32Constant(m, 234);
        }

        /// <summary>gj.b6: fleet -> stationary fleet MSP transfer (actions 224/231).</summary>
        internal static bool IsStationMsp(MethodInfo m)
        {
            return CountReferences(m, OpCodes.Ldfld, ActionIdField) == ExpectedStationMspIdReads
                && ILHasInt32Constant(m, 224) && ILHasInt32Constant(m, 231);
        }

        /// <summary>i7.k(decimal, i7): fuel refinery output for one increment.</summary>
        internal static MethodInfo FindFuelProduction()
        {
            MethodInfo m = AccessTools.Method(typeof(global::i7), "k", new[] { typeof(decimal), typeof(global::i7) });
            if (m == null || m.ReturnType != typeof(void)) return null;
            bool ok = CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::i7), "de")) == 1
                   && CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::i7), "bo")) >= 1
                   && CountReferences(m, OpCodes.Stfld, AccessTools.Field(typeof(global::i7), "bc")) == 1;
            return ok ? m : null;
        }

        /// <summary>i7.ew(decimal, i7): MSP production for one increment.</summary>
        internal static MethodInfo FindMspProduction()
        {
            MethodInfo m = AccessTools.Method(typeof(global::i7), "ew", new[] { typeof(decimal), typeof(global::i7) });
            if (m == null || m.ReturnType != typeof(void)) return null;
            bool ok = CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::i7), "df")) >= 1
                   && CountReferences(m, OpCodes.Ldfld, AccessTools.Field(typeof(global::i7), "bq")) >= 1
                   && CountReferences(m, OpCodes.Stfld, AccessTools.Field(typeof(global::i7), "a5")) == 1;
            return ok ? m : null;
        }

        /// <summary>i7.k(...): the Industry-tab refresher, found by shape (20 parameters; #13 and #14 are Buttons).</summary>
        internal static MethodInfo FindIndustryRefresh()
        {
            MethodInfo found = null;
            foreach (MethodInfo c in typeof(global::i7).GetMethods(AllDeclared))
            {
                if (c.Name != "k" || c.ReturnType != typeof(void)) continue;
                ParameterInfo[] ps = c.GetParameters();
                if (ps.Length != 20) continue;
                if (ps[RefineryButtonParam].ParameterType != typeof(Button) || ps[MaintenanceButtonParam].ParameterType != typeof(Button)) continue;
                if (ps[0].ParameterType != typeof(ListView) || ps[3].ParameterType != typeof(System.Windows.Forms.Label)) continue;
                if (found != null) return null; // ambiguous
                found = c;
            }
            return found;
        }

        // ------------------------------------------------------------------ Shared transpiler helpers

        /// <summary>For a stloc instruction returns the matching ldloc, otherwise null.</summary>
        internal static CodeInstruction LoadMatchingStore(CodeInstruction store)
        {
            OpCode op = store.opcode;
            if (op == OpCodes.Stloc_0) return new CodeInstruction(OpCodes.Ldloc_0);
            if (op == OpCodes.Stloc_1) return new CodeInstruction(OpCodes.Ldloc_1);
            if (op == OpCodes.Stloc_2) return new CodeInstruction(OpCodes.Ldloc_2);
            if (op == OpCodes.Stloc_3) return new CodeInstruction(OpCodes.Ldloc_3);
            if (op == OpCodes.Stloc_S) return new CodeInstruction(OpCodes.Ldloc_S, store.operand);
            if (op == OpCodes.Stloc) return new CodeInstruction(OpCodes.Ldloc, store.operand);
            return null;
        }
    }
}
