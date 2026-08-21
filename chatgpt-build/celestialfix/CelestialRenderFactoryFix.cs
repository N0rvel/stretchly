using System;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace CelestialRenderFactoryFix
{
    [BepInPlugin(Guid, Name, Version)]
    [BepInDependency("fr.bastien.dsp.celestialrender", BepInDependency.DependencyFlags.HardDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string Guid = "fr.bastien.dsp.celestialrender.factoryfix";
        public const string Name = "CelestialRender Factory Fix";
        public const string Version = "2.2.1";

        private Harmony harmony;
        private static Type impostorType;
        private static FieldInfo fUi, fSim, fCamera, fTexture;

        private void Awake()
        {
            Type pluginType = AccessTools.TypeByName("CelestialRender.CelestialRenderPlugin");
            impostorType = AccessTools.TypeByName("CelestialRender.CelestialRenderPlugin+PlanetImpostor");
            MethodInfo target = pluginType != null && impostorType != null
                ? AccessTools.Method(pluginType, "RenderImpostor", new[] { impostorType, typeof(UIStarmap) })
                : null;

            if (target == null)
            {
                Logger.LogError("CelestialRender.RenderImpostor was not found.");
                return;
            }

            fUi = AccessTools.Field(impostorType, "ui");
            fSim = AccessTools.Field(impostorType, "sim");
            fCamera = AccessTools.Field(impostorType, "camera");
            fTexture = AccessTools.Field(impostorType, "texture");

            harmony = new Harmony(Guid);
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(Plugin), nameof(RenderImpostorPrefix)));
            Logger.LogInfo("CelestialRender Factory Fix 2.2.1 active.");
        }

        private void OnDestroy()
        {
            if (harmony != null) harmony.UnpatchSelf();
        }

        private static bool RenderImpostorPrefix(object __0, UIStarmap __1)
        {
            if (__0 == null || __1 == null) return false;

            UIStarmapPlanet ui = fUi.GetValue(__0) as UIStarmapPlanet;
            PlanetSimulator sim = fSim.GetValue(__0) as PlanetSimulator;
            Camera mini = fCamera.GetValue(__0) as Camera;
            RenderTexture texture = fTexture.GetValue(__0) as RenderTexture;

            if (ui == null || ui.planet == null || ui.planetRenderer == null || sim == null || mini == null || texture == null)
                return false;

            Camera view = __1.screenCamera;
            Camera main = GameCamera.main;
            if (view == null || main == null) return false;

            PlanetData planet = ui.planet;
            Transform simTransform = sim.transform;
            Renderer schematic = ui.planetRenderer;

            Vector3 simLossy = simTransform.lossyScale;
            float simScale = Mathf.Max(Mathf.Abs(simLossy.x), Mathf.Max(Mathf.Abs(simLossy.y), Mathf.Abs(simLossy.z)));
            float worldRadius = Mathf.Max(0.00001f, planet.realRadius * simScale);

            Vector3 dirStarmap = view.transform.position - schematic.transform.position;
            if (dirStarmap.sqrMagnitude < 0.000001f) dirStarmap = -view.transform.forward;
            dirStarmap.Normalize();

            Quaternion mapToReal = simTransform.rotation * Quaternion.Inverse(schematic.transform.rotation);
            Vector3 dirReal = mapToReal * dirStarmap;
            Vector3 upReal = mapToReal * view.transform.up;

            const float impostorFov = 20f;
            const float impostorFill = 0.72f;
            float margin = 1.5f;

            // Read the user's actual configured margin from the existing plugin when possible.
            try
            {
                object owner = __0.GetType().GetField("owner", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(__0);
                if (owner != null)
                {
                    FieldInfo cfg = owner.GetType().GetField("cfgFrameMargin", BindingFlags.Instance | BindingFlags.NonPublic);
                    object entry = cfg != null ? cfg.GetValue(owner) : null;
                    PropertyInfo value = entry != null ? entry.GetType().GetProperty("Value") : null;
                    if (value != null) margin = (float)value.GetValue(entry, null);
                }
            }
            catch { }

            float halfFovRad = impostorFov * 0.5f * Mathf.Deg2Rad;
            float distance = worldRadius * margin / (Mathf.Tan(halfFovRad) * impostorFill);
            Vector3 planetPos = simTransform.position;
            Vector3 cameraPos = planetPos + dirReal * distance;
            Quaternion cameraRot = Quaternion.LookRotation(-dirReal, upReal);
            float nearPlane = Mathf.Max(0.05f, distance - worldRadius * 1.35f);
            float farPlane = distance + worldRadius * 1.35f;

            mini.transform.position = cameraPos;
            mini.transform.rotation = cameraRot;
            mini.nearClipPlane = nearPlane;
            mini.farClipPlane = farPlane;

            Transform mt = main.transform;
            Vector3 savedPosition = mt.position;
            Quaternion savedRotation = mt.rotation;
            float savedFov = main.fieldOfView;
            float savedAspect = main.aspect;
            float savedNear = main.nearClipPlane;
            float savedFar = main.farClipPlane;
            int savedMask = main.cullingMask;
            CameraClearFlags savedClear = main.clearFlags;
            Color savedBackground = main.backgroundColor;
            RenderTexture savedTarget = main.targetTexture;
            bool savedHdr = main.allowHDR;
            bool savedMsaa = main.allowMSAA;
            bool savedOcclusion = main.useOcclusionCulling;

            GPUInstancingManager gpui = GameMain.gpuiManager;
            PlanetData savedSpecify = gpui != null ? gpui.specifyPlanet : null;

            try
            {
                mt.position = cameraPos;
                mt.rotation = cameraRot;
                main.fieldOfView = impostorFov;
                main.aspect = 1f;
                main.nearClipPlane = nearPlane;
                main.farClipPlane = farPlane;
                main.cullingMask = mini.cullingMask;
                main.clearFlags = mini.clearFlags;
                main.backgroundColor = mini.backgroundColor;
                main.targetTexture = texture;
                main.allowHDR = true;
                main.allowMSAA = true;
                main.useOcclusionCulling = false;

                if (gpui != null) gpui.specifyPlanet = planet;

                // Recompute simulator / shader state against GameCamera.main, then submit the real factory.
                try { sim.LateUpdate(); } catch { }
                if (planet.factoryLoaded && planet.factoryModel != null)
                    planet.factoryModel.DrawInstancedBatches(main, true);

                main.Render();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CelestialRender Factory Fix] render failed: " + e);
            }
            finally
            {
                if (gpui != null) gpui.specifyPlanet = savedSpecify;
                main.targetTexture = savedTarget;
                mt.position = savedPosition;
                mt.rotation = savedRotation;
                main.fieldOfView = savedFov;
                main.aspect = savedAspect;
                main.nearClipPlane = savedNear;
                main.farClipPlane = savedFar;
                main.cullingMask = savedMask;
                main.clearFlags = savedClear;
                main.backgroundColor = savedBackground;
                main.allowHDR = savedHdr;
                main.allowMSAA = savedMsaa;
                main.useOcclusionCulling = savedOcclusion;

                // Restore the normal local factory submission so opening V cannot blank the world view.
                PlanetData local = GameMain.localPlanet;
                if (local != null && local.factoryLoaded && local.factoryModel != null)
                {
                    try
                    {
                        PlanetSimulator localSim = GameMain.universeSimulator != null ? GameMain.universeSimulator.FindPlanetSimulator(local) : null;
                        if (localSim != null) localSim.LateUpdate();
                        local.factoryModel.DrawInstancedBatches(main, true);
                    }
                    catch { }
                }
            }

            return false;
        }
    }
}
