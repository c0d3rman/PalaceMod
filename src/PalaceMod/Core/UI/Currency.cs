/*
    Currency text for the realm being played. Craaghelm maps show mithril where the base game shows gold (the same
    balance under another name and icon), and some building steps there cost energy cores, a second currency, instead.
*/
namespace PalaceMod
{
    internal static class Currency
    {
        /// <summary>Whether the current level is a Craaghelm map (always false without the DLC).</summary>
        internal static bool InCraaghelm => DlcConfiguration.IsScenePartOfDlc(IDlcProvider.DlcId.CRAAGHELM);

        /// <summary>"gold" or "mithril".</summary>
        internal static string Name => InCraaghelm ? "mithril" : "gold";

        /// <summary>"Gold" or "Mithril".</summary>
        internal static string Title => InCraaghelm ? "Mithril" : "Gold";

        internal static string Icon => InCraaghelm ? CraaghelmSprite(CraaghelmStaticResources.CraaghelmMithrilIconName) : "<sprite name=\"coin\">";

        internal static string CoreIcon => CraaghelmSprite(CraaghelmStaticResources.CraaghelmEnergyCoreIconName);

        internal static string Money(int amount) => amount + Icon;

        internal static string Cores(int amount) => amount + CoreIcon;

        /// <summary>A building step's price. The game charges energy cores alone when a step has a core cost.</summary>
        internal static string Cost(int money, int cores) => cores > 0 ? Cores(cores) : Money(money);

        private static string CraaghelmSprite(string name)
        {
            // Reading the asset registers it with TextMeshPro, which otherwise can't find the DLC's sprites.
            _ = CraaghelmStaticResources.TMPTextIcons;
            return $"<sprite name=\"{name}\">";
        }
    }
}
