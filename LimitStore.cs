using System;
using System.Collections.Generic;

namespace StockpilesAndCommands
{
    internal enum Resource { Msp, Fuel }

    /// <summary>
    /// Saved limits: &lt;Aurora&gt;\Patches\StockpilesAndCommands\limits.json, keyed by PopulationID (unique across every
    /// game in AuroraDB.db). It is per Aurora install, not per save file: if you swap in a different AuroraDB.db the ids
    /// refer to different colonies. MSP and fuel limits live side by side in the same file.
    /// </summary>
    public sealed class LimitFile
    {
        public Dictionary<int, decimal> Msp { get; set; } = new Dictionary<int, decimal>();
        public Dictionary<int, decimal> Fuel { get; set; } = new Dictionary<int, decimal>();
    }

    internal static class LimitStore
    {
        private const string FileName = "limits";
        private static readonly object Gate = new object();
        private static Dictionary<int, decimal> _msp = new Dictionary<int, decimal>();
        private static Dictionary<int, decimal> _fuel = new Dictionary<int, decimal>();

        internal static AuroraPatch.Patch Owner;

        public static void Load()
        {
            try
            {
                LimitFile file = Owner.Deserialize<LimitFile>(FileName);
                if (file == null) return;
                lock (Gate)
                {
                    if (file.Msp != null) _msp = new Dictionary<int, decimal>(file.Msp);
                    if (file.Fuel != null) _fuel = new Dictionary<int, decimal>(file.Fuel);
                }
            }
            catch (Exception)
            {
                // No file yet (first run) or unreadable: start with no limits.
            }
        }

        private static Dictionary<int, decimal> Table(Resource kind) { return kind == Resource.Msp ? _msp : _fuel; }

        /// <summary>0 = no limit.</summary>
        public static decimal Get(Resource kind, int populationId)
        {
            decimal value;
            lock (Gate) { return Table(kind).TryGetValue(populationId, out value) ? value : 0m; }
        }

        public static void Set(Resource kind, int populationId, decimal value)
        {
            LimitFile snapshot;
            lock (Gate)
            {
                Dictionary<int, decimal> table = Table(kind);
                if (value <= 0m) table.Remove(populationId);
                else table[populationId] = value;
                snapshot = new LimitFile
                {
                    Msp = new Dictionary<int, decimal>(_msp),
                    Fuel = new Dictionary<int, decimal>(_fuel)
                };
            }
            try { Owner.Serialize(FileName, snapshot); }
            catch (Exception e) { Owner.LogError("[StockpilesAndCommands] Could not save limits: " + e.Message); }
        }
    }
}
