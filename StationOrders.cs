using System;
using System.Collections.Generic;
using System.Reflection;

namespace StockpilesAndCommands
{
    /// <summary>
    /// Two fleet orders that unload to a STATION (a stationary fleet) and WAIT there:
    ///
    ///   "Unload Fuel to Station (Wait until Minimum)"   id 5320, clone of 230 "Refuel Stationary Fleet"
    ///   "Unload MSP to Station (Wait until Minimum)"    id 5321, clone of 231 "Resupply Stationary Fleet"
    ///
    /// They move fuel / maintenance supplies from the ships of your fleet into the target fleet's ships, up to the target's own
    /// capacity, exactly like the vanilla stationary orders. The difference: the order does NOT finish when the station is
    /// full. It stays queued and keeps unloading until your ships are down to their own class minimum (the fuel / MSP a class
    /// keeps on board), then it finishes and the fleet moves on.
    ///
    /// How it works: gj.w (fuel) and gj.b6 (MSP) are vanilla's fleet-to-fleet transfers. They re-read the action id, so
    /// they get the same Remap transpiler as the order pass (our ids read as 230 / 231). A postfix on each then, for our id
    /// only, turns "finished" (time left over) back into "still busy" while any giver ship is above its class minimum.
    ///
    /// Because it waits, the order never finishes by itself while a station is full and nothing is using fuel / MSP. Cancel or
    /// skip the order if you want the fleet to leave with fuel still on board.
    /// </summary>
    internal static class StationOrders
    {
        // gj.w is BOTH a private field (the game state, a3) and a method name, which C# cannot address directly: reflection.
        private static FieldInfo _fleetGame;

        internal static bool Resolve()
        {
            _fleetGame = typeof(global::gj).GetField("w", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            return _fleetGame != null && _fleetGame.FieldType == typeof(global::a3);
        }

        /// <summary>gj.w(decimal, ic): fuel. Keeps our fuel order queued while a tanker is above its minimum fuel.</summary>
        public static void FuelPostfix(global::gj __instance, global::ic __1, ref decimal __result)
        {
            HoldUntilMinimum(__instance, __1, ref __result, Orders.StationFuel,
                f => f.cz(), s => s.cc, c => c.bb);
        }

        /// <summary>gj.b6(decimal, ic): MSP. Keeps our MSP order queued while a supply ship is above its minimum MSP.</summary>
        public static void MspPostfix(global::gj __instance, global::ic __1, ref decimal __result)
        {
            HoldUntilMinimum(__instance, __1, ref __result, Orders.StationMsp,
                f => f.c2(), s => s.b2, c => c.bc);
        }

        /// <summary>
        /// Vanilla returns the UNUSED time; &gt; 0 means "order finished". For our orders: if vanilla says finished but a giver
        /// still holds more than its class minimum, return 0 instead (time fully used, order stays queued).
        /// </summary>
        private static void HoldUntilMinimum(global::gj fleet, global::ic order, ref decimal result, OrderDef mine,
            Func<global::gj, List<global::a5>> givers, Func<global::a5, decimal> stock, Func<global::ak, int> classMinimum)
        {
            try
            {
                if (result <= 0m || fleet == null || order == null || order.h == null) return;
                if ((int)order.h.b != mine.Id) return;

                // Same guards as vanilla: the target fleet must exist (otherwise there is nothing to wait for).
                global::a3 game = _fleetGame.GetValue(fleet) as global::a3;
                if (game == null || game.bo == null) return;

                global::gj target;
                if (!game.bo.TryGetValue(order.l, out target) || target == null) return;
                if (target.am == game.g1) return;

                List<global::a5> list = givers(fleet);
                if (list == null) return;

                foreach (global::a5 ship in list)
                {
                    if (ship == null || ship.aw == null) continue;
                    if (stock(ship) > classMinimum(ship.aw))
                    {
                        result = 0m; // still above minimum: keep unloading / waiting
                        return;
                    }
                }
            }
            catch (Exception e)
            {
                Log.Once("Station HoldUntilMinimum error: " + e);
            }
        }
    }
}
