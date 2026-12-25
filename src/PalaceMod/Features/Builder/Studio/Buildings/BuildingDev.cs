using System;
using System.Linq;
using Newtonsoft.Json;
using PalaceMod.Builder;
using PalaceMod.Builder.Studio;
using PalaceMod.Builder.Studio.Buildings;
using PalaceMod.Builder.Studio.Enemies;
using PalaceMod.Builder.Studio.Entities;
using UnityEngine;

/*
    Hooks the building editor into the Level Studio's context menu, and its dev command `builder-building`, which drives
    it the way the mouse does (press, type and rows are the Entity Studio's).
*/
namespace PalaceMod
{
    public class BuildingStudioManager : BaseManager
    {
        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            Studio.AddContextItems(BuildingSlots.ContextItems);
            DevCommands.Register("builder-building", BuildingDev.Usage, BuildingDev.Run);
        }
    }
}

namespace PalaceMod.Builder.Studio.Buildings
{
    internal static class BuildingDev
    {
        internal const string Usage =
            "builder-building open [id] | library [id] | new <building|clearing|trap|tunnel|workshop> | select <id> | show <empty|built|levels[n]...> | step <levels[n]...> | tab <palette> [panel] | " +
            "press <text> | type <text> | rows | json | state | arm <id> | place <id> <x> <z> [yaw] | undo | redo | save | back   the building editor (slot templates)";

        private static void Require()
        {
            if (!BuildingStudio.On || !EnemyStudio.Active) throw new InvalidOperationException("the building editor isn't open (builder-building open|library)");
        }

        public static string Run(string[] args)
        {
            string sub = args.FirstOrDefault()?.ToLowerInvariant();
            string rest = args.Length > 1 ? string.Join(" ", args.Skip(1)) : null;
            switch (sub)
            {
                case "open":
                    if (!Studio.Running || Studio.Draft == null) throw new InvalidOperationException("no Level Studio is open (builder-building library opens it on its own)");
                    if (!BuildingStudio.Open(Studio.Draft, rest, _ => { }, out string e)) throw new InvalidOperationException(e);
                    return BuildingStudio.Describe();
                case "library":
                    var draft = DesignLibrary.OpenEnemies() ?? throw new InvalidOperationException("the library isn't available");
                    if (!BuildingStudio.Open(draft, rest, _ => { }, out string e2)) throw new InvalidOperationException(e2);
                    return EnemyStudio.Active ? "opened" : "opening the arena";
                case "new": Require(); BuildingStudio.New(rest); return BuildingStudio.Describe();
                case "select": if (!EnemyStudio.Active) throw new InvalidOperationException("no studio is open"); BuildingStudio.Enter(rest); return BuildingStudio.Describe();
                case "show": Require(); BuildingStudio.Show(rest); return BuildingStudio.Describe();
                case "step": Require(); BuildingStudio.SelectStep(rest); return BuildingStudio.Describe();
                case "json": Require(); return JsonConvert.SerializeObject(BuildingStudio.Building, Formatting.None, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
                case "state": return EnemyStudio.Describe();
                case "arm": if (!StudioShell.Editing) throw new InvalidOperationException("no Level Studio is open"); BuildingSlots.Arm(rest); return StudioShell.Describe();
                case "place":
                    if (!StudioShell.Editing) throw new InvalidOperationException("no Level Studio is open");
                    float F(int i, float or) => args.Length > i ? float.Parse(args[i], System.Globalization.CultureInfo.InvariantCulture) : or;
                    return BuildingSlots.Place(args[1], StudioScene.Ground(new Vector3(F(2, 0f), 0f, F(3, 0f))), F(4, 180f)) ?? throw new InvalidOperationException($"no building \"{args[1]}\"");
                case "tab": case "press": case "type": case "rows": case "undo": case "redo": case "back": return EntityDev.Run(args);
                case "save": Require(); EnemyStudio.Save(); return EnemyStudio.Draft?.Dirty == false ? "saved" : "not saved";
                default: throw new ArgumentException(Usage);
            }
        }
    }
}
