using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace DSP_FullStarmap_RuntimeFix2
{
    [BepInPlugin(GUID, NAME, VERSION)]
    [BepInDependency("com.openai.dsp.fullstarmap", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string GUID = "com.openai.dsp.fullstarmap.runtimefix2";
        public const string NAME = "Full Starmap Runtime Fix 2";
        public const string VERSION = "0.4.2";

        private Harmony harmony;
        private static MethodInfo safeMaskMethod;

        private void Awake()
        {
            var rendererType = AccessTools.TypeByName("DSP_FullStarmap.FullStarmapPlugin+NativeRenderer");
            var target = rendererType != null ? AccessTools.Method(rendererType, "ApplyCameras") : null;
            if (target == null)
            {
                Logger.LogError("FullStarmap NativeRenderer.ApplyCameras was not found.");
                return;
            }

            safeMaskMethod = AccessTools.Method(typeof(Plugin), nameof(GetSafeCameraMask));
            harmony = new Harmony(GUID);
            harmony.Patch(target, transpiler: new HarmonyMethod(typeof(Plugin), nameof(ApplyCamerasTranspiler)));
            Logger.LogInfo("Full Starmap 0.4.2 FieldAccess hotfix active.");
        }

        private void OnDestroy()
        {
            harmony?.UnpatchSelf();
        }

        private static int GetSafeCameraMask(GameCamera ignored)
        {
            var cam = GameCamera.main;
            return cam != null ? cam.cullingMask : -1;
        }

        private static IEnumerable<CodeInstruction> ApplyCamerasTranspiler(IEnumerable<CodeInstruction> source)
        {
            bool replaced = false;
            foreach (var instruction in source)
            {
                var field = instruction.operand as FieldInfo;
                if (!replaced && instruction.opcode == OpCodes.Ldfld && field != null &&
                    field.DeclaringType == typeof(GameCamera) && field.Name == "gameLayerMask")
                {
                    var replacement = new CodeInstruction(OpCodes.Call, safeMaskMethod);
                    replacement.labels.AddRange(instruction.labels);
                    replacement.blocks.AddRange(instruction.blocks);
                    replaced = true;
                    yield return replacement;
                    continue;
                }
                yield return instruction;
            }
        }
    }
}
