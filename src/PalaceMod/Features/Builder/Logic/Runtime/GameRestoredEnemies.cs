using System.Collections.Generic;
using UnityEngine;

/*
    Enemies the game makes (a wave, spawnGroup) and savestates. The game's side of a savestate puts them back as fresh
    copies, so without this their entity (vars, statuses, rule state, phase, a leap) was lost with the old world and its
    rules never ran again. The enemy's entity id is saved with it (EnemyData.logicId); the restored copy is registered
    under it when the new world starts, before the saved behaviour state is applied by id.
    (Entities rules spawned are saved and respawned by LogicWorld.Capture/Restore instead.)
*/
namespace PalaceMod.Builder.Logic
{
    internal static class RestoredEnemies
    {
        private static readonly List<(GameObject go, string id)> waiting = [];

        /// <summary>The id to save for a live enemy, or null when it has no entity (or one the behaviour state respawns).</summary>
        public static string IdOf(GameObject root) =>
            LogicGameWorld.Known(LogicWorld.Current, root) is { Spawned: false, Destroyed: false } e ? e.Id : null;

        public static void Clear() => waiting.Clear();

        public static void Add(GameObject go, string id)
        {
            if (go != null && !string.IsNullOrEmpty(id)) waiting.Add((go, id));
        }

        /// <summary>Register them in the world that is starting. Returns how many.</summary>
        public static int Adopt(LogicWorld world)
        {
            int n = 0;
            foreach (var (go, id) in waiting)
            {
                if (go == null || world.Find(id) != null) continue;
                var be = go.GetComponentInChildren<BuilderEntity>(true);
                if (be != null && be.Entity != null) continue;
                if (be != null && !string.IsNullOrEmpty(be.TemplateId)) be.Adopt(world, id);
                else if (id.StartsWith("vanilla:")) LogicGameWorld.EntityOf(world, go, id);
                else continue;
                n++;
            }
            waiting.Clear();
            return n;
        }
    }
}
