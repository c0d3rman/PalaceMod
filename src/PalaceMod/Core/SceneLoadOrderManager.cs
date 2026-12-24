using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

/*
    A level reloaded from inside itself unloads the old scene before it loads the new one.

    The game's SceneTransitionManager.SceneTransitionAnimation starts UnloadSceneAsync for every open scene (except _UI)
    and LoadSceneAsync for the next one at the same moment, and waits for all of them together. Reloading the open
    level (retry day, Builder play/test/sandbox, `dev.py cmd level`) therefore unloads and loads the *same* scene at
    once, and on Unity 2022.3 that crashed natively now and then (3 in 145 reloads of a stress test; 0 in 264 with
    this): a SIGSEGV on the main thread in EarlyUpdate.UpdatePreloading (looptrace), inside UnityPlayer while it walks a
    std::map whose node was freed.
    On Unity 6000.3 the game's order survived 200 reloads of Nordfels in a row (no crash), but the game still starts both
    at once and the old rate was low, so this stays.
    Only that case runs the copy of the coroutine below; every other scene change runs the game's own. After a game
    update, compare Transition with SceneTransitionAnimation: listeners depend on each event it fires.
*/
namespace PalaceMod
{
    [ManagerOrder(-90)]
    public class SceneLoadOrderManager : BaseManager
    {
        private static readonly AccessTools.FieldRef<SceneTransitionManager, bool> Running =
            AccessTools.FieldRefAccess<SceneTransitionManager, bool>("sceneTransitionIsRunning");
        private static readonly AccessTools.FieldRef<SceneTransitionManager, Color> CloudsIn =
            AccessTools.FieldRefAccess<SceneTransitionManager, Color>("cloudsIn");
        private static readonly AccessTools.FieldRef<SceneTransitionManager, Color> CloudsOut =
            AccessTools.FieldRefAccess<SceneTransitionManager, Color>("cloudsOut");

        /// <summary>Off: the game's own order (dev `sceneorder vanilla`, to compare).</summary>
        private static bool sequential = true;

        public override void Awake(Plugin plugin)
        {
            base.Awake(plugin);
            if (System.Environment.GetEnvironmentVariable("PALACEMOD_DEV") != "1") return;
            DevCommands.Register("sceneorder", "sceneorder [sequential|vanilla]   reloading the open level unloads it before loading (default) or both at once like the game", args =>
            {
                if (args.Length > 0) sequential = args[0] != "vanilla";
                return sequential ? "sequential" : "vanilla";
            });
        }

        [HarmonyPatch(typeof(SceneTransitionManager), "SceneTransitionAnimation")]
        private static class SceneTransitionAnimation_Patch
        {
            private static bool Prefix(SceneTransitionManager __instance, string _scenename, ref IEnumerator __result)
            {
                if (!sequential || !SceneManager.GetSceneByName(_scenename).isLoaded) return true;
                __result = Transition(__instance, _scenename);
                return false;
            }
        }

        private static float FadeFormula(float f) => Mathf.Pow(f, 4f);

        // SceneTransitionManager.SceneTransitionAnimation, with the load started only once the unloads are done.
        private static IEnumerator Transition(SceneTransitionManager t, string scene)
        {
            Running(t) = true;
            int sceneCount = SceneManager.sceneCount;
            t.placeholderCloudsTransition.gameObject.SetActive(true);
            float clock = 0f;
            while (clock <= t.cloudFadeInTime)
            {
                clock += Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
                t.placeholderCloudsTransition.color = Color.Lerp(CloudsOut(t), CloudsIn(t), 1f - FadeFormula(1f - clock / t.cloudFadeInTime));
                t.loadingText.alpha = 1f - FadeFormula(1f - clock / t.cloudFadeInTime);
                yield return null;
            }
            t.placeholderCloudsTransition.color = CloudsIn(t);
            t.loadingText.alpha = 1f;

            var unloads = new List<AsyncOperation>();
            for (int i = sceneCount - 1; i >= 0; i--)
            {
                var open = SceneManager.GetSceneAt(i);
                if (open.name == t.uiScene) continue;
                var op = SceneManager.UnloadSceneAsync(open);
                if (op != null) unloads.Add(op);
            }
            LoopTraceManager.Note("scene unload start");
            while (unloads.Exists(op => !op.isDone)) yield return null;
            LoopTraceManager.Note("scene load start");
            var load = SceneManager.LoadSceneAsync(scene, LoadSceneMode.Additive);
            while (load != null && !load.isDone) yield return null;
            LoopTraceManager.Note("scene load done");

            yield return Resources.UnloadUnusedAssets();
            t.onSceneChangeMid.Invoke();
            SceneManager.SetActiveScene(SceneManager.GetSceneByName(scene));
            UIFrameManager.instance.CloseAllFrames();
            if (scene == t.mainMenuScene) UIFrameManager.instance.SwitchToTitleFrame();
            clock = 0f;
            while (clock <= t.cloudFadeOutTime)
            {
                clock += Mathf.Clamp(Time.unscaledDeltaTime, 0f, 0.1f);
                t.placeholderCloudsTransition.color = Color.Lerp(CloudsIn(t), CloudsOut(t), FadeFormula(clock / t.cloudFadeOutTime));
                t.loadingText.alpha = 1f - FadeFormula(1f - clock / t.cloudFadeInTime);
                yield return null;
            }
            t.placeholderCloudsTransition.color = CloudsOut(t);
            t.loadingText.alpha = 0f;
            t.placeholderCloudsTransition.gameObject.SetActive(false);
            Running(t) = false;
            // The game also sets CurrentlyLoadingLevelName twice here; TransitionToScene has already set it to this scene.
            t.onSceneChangeEnd.Invoke();
        }
    }
}
