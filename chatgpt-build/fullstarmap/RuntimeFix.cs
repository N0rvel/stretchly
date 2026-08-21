using System;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace DSP_FullStarmap
{
    [BepInPlugin(GUID, NAME, VERSION)]
    [BepInDependency(FullStarmapPlugin.GUID, BepInDependency.DependencyFlags.HardDependency)]
    public sealed class FullStarmapRuntimeFix : BaseUnityPlugin
    {
        public const string GUID = "com.openai.dsp.fullstarmap.runtimefix";
        public const string NAME = "Full Starmap Runtime Fix";
        public const string VERSION = "0.4.1";

        private Harmony harmony;
        private static FieldInfo mapCamField;
        private static FieldInfo gameCamField;
        private static FieldInfo gameMaskField;

        private void Awake()
        {
            var rendererType = AccessTools.TypeByName("DSP_FullStarmap.FullStarmapPlugin+NativeRenderer");
            var target = rendererType != null ? AccessTools.Method(rendererType, "ApplyCameras") : null;
            if (target == null)
            {
                Logger.LogError("Could not locate NativeRenderer.ApplyCameras");
                return;
            }

            mapCamField = AccessTools.Field(rendererType, "mapCam");
            gameCamField = AccessTools.Field(rendererType, "gameCam");
            gameMaskField = AccessTools.Field(rendererType, "gameMask");

            harmony = new Harmony(GUID);
            var prefix = new HarmonyMethod(typeof(FullStarmapRuntimeFix).GetMethod(nameof(ApplyCamerasPrefix), BindingFlags.Static | BindingFlags.NonPublic));
            harmony.Patch(target, prefix: prefix);
            Logger.LogInfo("Full Starmap 0.4.1 runtime fix active.");
        }

        private void OnDestroy()
        {
            harmony?.UnpatchSelf();
        }

        private static bool ApplyCamerasPrefix(object __instance)
        {
            try
            {
                var mapCam = mapCamField?.GetValue(__instance) as Camera;
                if (mapCam == null)
                    return false;

                mapCam.clearFlags = CameraClearFlags.Depth;

                var gameCam = gameCamField?.GetValue(__instance) as Camera;
                if (gameCam != null)
                {
                    gameCam.enabled = true;
                    gameCam.transform.position = mapCam.transform.position;
                    gameCam.transform.rotation = mapCam.transform.rotation;
                    gameCam.fieldOfView = mapCam.fieldOfView;
                    gameCam.nearClipPlane = Math.Max(0.01f, mapCam.nearClipPlane);
                    gameCam.farClipPlane = Math.Max(100000f, mapCam.farClipPlane);

                    // gameLayerMask is private in the actual DSP 0.10.34.28529 assembly.
                    // Keep the main camera's original culling mask captured by FullStarmap instead.
                    if (gameMaskField != null)
                        gameCam.cullingMask = (int)gameMaskField.GetValue(__instance);
                }

                if (GameMain.data != null)
                    GameMain.data.hidePlayerModel = true;
            }
            catch (Exception e)
            {
                Debug.LogError("[FullStarmap 0.4.1] ApplyCameras hotfix failed: " + e);
            }

            return false;
        }
    }
}
