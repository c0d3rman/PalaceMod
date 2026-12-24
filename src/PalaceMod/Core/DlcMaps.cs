using System;

namespace PalaceMod
{
    /// <summary>Keeps commands that load a map by name from opening a DLC map for a player who doesn't own the DLC. The
    /// commands are also reachable through the Agent bridge, i.e. outside dev launches.</summary>
    internal static class DlcMaps
    {
        /// <summary>Returns the scene; throws if it's a DLC map that isn't available. Dev launches may load any map (pool
        /// instances have no Steam session, so nothing is owned there).</summary>
        public static string Require(string scene)
        {
            if (Environment.GetEnvironmentVariable("PALACEMOD_DEV") == "1") return scene;
            bool craaghelm = DlcConfiguration.IsDlcMap(scene) || scene == SceneTransitionManager.instance?.levelSelectSceneCraaghelm;
            if (craaghelm && !DlcConfiguration.IsDlcAvailable(IDlcProvider.DlcId.CRAAGHELM))
                throw new InvalidOperationException($"the map \"{scene}\" needs the Craaghelm DLC, which isn't available here");
            return scene;
        }
    }
}
