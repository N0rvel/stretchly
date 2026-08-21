using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace DSP_FullStarmap
{
    [BepInPlugin(GUID, NAME, VERSION)]
    public sealed class FullStarmapPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.openai.dsp.fullstarmap";
        public const string NAME = "Full Starmap";
        public const string VERSION = "0.4.3";

        private static FullStarmapPlugin instance;
        private Harmony harmony;
        private NativeRenderer native;
        private ConfigEntry<bool> enabled;
        private ConfigEntry<bool> loadFactories;
        private ConfigEntry<bool> unloadOnClose;
        private ConfigEntry<int> maxPlanets;

        private void Awake()
        {
            instance = this;
            enabled = Config.Bind("General", "Enabled", true, "Render V with DSP native planet/factory rendering.");
            loadFactories = Config.Bind("Rendering", "LoadFactories", true, "Load remote factory models while V is open.");
            unloadOnClose = Config.Bind("Rendering", "UnloadOnClose", true, "Unload assets loaded by this mod when V closes.");
            maxPlanets = Config.Bind("Performance", "MaxPlanets", 0,
                new ConfigDescription("Maximum visible native planets. 0 = unlimited.", new AcceptableValueRange<int>(0, 64)));

            native = new NativeRenderer(this);
            harmony = new Harmony(GUID);
            harmony.PatchAll(typeof(FullStarmapPlugin));
            Logger.LogInfo("Full Starmap 0.4.3 loaded for DSP 0.10.34.28529.");
        }

        private void LateUpdate()
        {
            UIStarmap map = UIRoot.instance != null && UIRoot.instance.uiGame != null
                ? UIRoot.instance.uiGame.starmap
                : null;

            if (!enabled.Value || map == null || !map.isFullOpened)
            {
                native.Dispose();
                return;
            }

            native.Update(map);
        }

        private void OnDestroy()
        {
            native?.Dispose();
            harmony?.UnpatchSelf();
            instance = null;
        }

        private bool FreezePlayer() => native != null && native.Active;

        [HarmonyPrefix, HarmonyPatch(typeof(PlayerController), nameof(PlayerController.GameTick))]
        private static bool PlayerGameTick() => instance == null || !instance.FreezePlayer();

        [HarmonyPrefix, HarmonyPatch(typeof(PlayerController), "LateUpdate")]
        private static bool PlayerLateUpdate() => instance == null || !instance.FreezePlayer();

        [HarmonyPrefix, HarmonyPatch(typeof(PlayerOrder), nameof(PlayerOrder.GameTick))]
        private static bool PlayerOrderTick() => instance == null || !instance.FreezePlayer();

        private sealed class NativeRenderer
        {
            private readonly FullStarmapPlugin owner;
            private readonly Dictionary<int, PlanetCtx> contexts = new Dictionary<int, PlanetCtx>();
            private readonly HashSet<int> seen = new HashSet<int>();
            private readonly List<int> remove = new List<int>();

            private Camera mapCam;
            private Camera gameCam;

            private bool mapSaved;
            private int mapMask;
            private CameraClearFlags mapClear;
            private Color mapBg;

            private bool gameSaved;
            private Vector3 gamePos;
            private Quaternion gameRot;
            private float gameFov;
            private float gameNear;
            private float gameFar;
            private int gameMask;
            private bool gameEnabled;
            private CameraClearFlags gameClear;

            public bool Active => mapSaved && contexts.Count > 0;

            public NativeRenderer(FullStarmapPlugin owner)
            {
                this.owner = owner;
            }

            public void Update(UIStarmap map)
            {
                if (map.screenCamera == null)
                {
                    Dispose();
                    return;
                }

                CaptureCameras(map.screenCamera);
                ApplyCameras();

                UIStarmapPlanet[] planets = map.planetUIs;
                if (planets == null) return;

                seen.Clear();
                int accepted = 0;

                for (int i = 0; i < planets.Length; i++)
                {
                    UIStarmapPlanet ui = planets[i];
                    if (ui == null || ui.planet == null || ui.planetRenderer == null || !ui.gameObject.activeInHierarchy)
                        continue;

                    if (owner.maxPlanets.Value > 0 && accepted >= owner.maxPlanets.Value)
                        continue;

                    accepted++;
                    int id = ui.planet.id;
                    seen.Add(id);

                    PlanetCtx context;
                    if (!contexts.TryGetValue(id, out context))
                    {
                        context = new PlanetCtx(owner, ui.planet);
                        contexts.Add(id, context);
                    }

                    try
                    {
                        context.Update(ui, gameCam != null ? gameCam : mapCam);
                    }
                    catch (Exception e)
                    {
                        owner.Logger.LogError("Native V planet " + id + " failed: " + e);
                        context.Disable();
                    }
                }

                remove.Clear();
                foreach (KeyValuePair<int, PlanetCtx> kv in contexts)
                {
                    if (!seen.Contains(kv.Key)) remove.Add(kv.Key);
                }

                for (int i = 0; i < remove.Count; i++)
                {
                    int id = remove[i];
                    contexts[id].Dispose(owner.unloadOnClose.Value);
                    contexts.Remove(id);
                }
            }

            private void CaptureCameras(Camera m)
            {
                if (!mapSaved)
                {
                    mapCam = m;
                    mapMask = m.cullingMask;
                    mapClear = m.clearFlags;
                    mapBg = m.backgroundColor;
                    mapSaved = true;
                }

                gameCam = GameCamera.main;
                if (!gameSaved && gameCam != null)
                {
                    gamePos = gameCam.transform.position;
                    gameRot = gameCam.transform.rotation;
                    gameFov = gameCam.fieldOfView;
                    gameNear = gameCam.nearClipPlane;
                    gameFar = gameCam.farClipPlane;
                    gameMask = gameCam.cullingMask;
                    gameEnabled = gameCam.enabled;
                    gameClear = gameCam.clearFlags;
                    gameSaved = true;
                }
            }

            private void ApplyCameras()
            {
                if (mapCam == null) return;

                mapCam.clearFlags = CameraClearFlags.Depth;

                if (gameCam != null)
                {
                    gameCam.enabled = true;
                    gameCam.transform.position = mapCam.transform.position;
                    gameCam.transform.rotation = mapCam.transform.rotation;
                    gameCam.fieldOfView = mapCam.fieldOfView;
                    gameCam.nearClipPlane = Math.Max(0.01f, mapCam.nearClipPlane);
                    gameCam.farClipPlane = Math.Max(100000f, mapCam.farClipPlane);

                    // Important: do NOT access GameCamera.gameLayerMask here.
                    // It is private in the actual DSP 0.10.34.28529 runtime.
                    gameCam.cullingMask = gameMask;
                }
            }

            public void Dispose()
            {
                foreach (PlanetCtx context in contexts.Values)
                {
                    try { context.Dispose(owner.unloadOnClose.Value); }
                    catch { }
                }

                contexts.Clear();
                seen.Clear();
                remove.Clear();

                if (mapSaved && mapCam != null)
                {
                    mapCam.cullingMask = mapMask;
                    mapCam.clearFlags = mapClear;
                    mapCam.backgroundColor = mapBg;
                }

                if (gameSaved && gameCam != null)
                {
                    gameCam.transform.position = gamePos;
                    gameCam.transform.rotation = gameRot;
                    gameCam.fieldOfView = gameFov;
                    gameCam.nearClipPlane = gameNear;
                    gameCam.farClipPlane = gameFar;
                    gameCam.cullingMask = gameMask;
                    gameCam.enabled = gameEnabled;
                    gameCam.clearFlags = gameClear;
                }

                mapCam = null;
                gameCam = null;
                mapSaved = false;
                gameSaved = false;
            }

            private sealed class PlanetCtx
            {
                private static readonly MethodInfo Load = AccessTools.Method(typeof(PlanetData), "Load");
                private static readonly MethodInfo LoadFactory = AccessTools.Method(typeof(PlanetData), "LoadFactory");
                private static readonly MethodInfo Unload = AccessTools.Method(typeof(PlanetData), "Unload");
                private static readonly MethodInfo UnloadFactory = AccessTools.Method(typeof(PlanetData), "UnloadFactory");

                private readonly FullStarmapPlugin owner;
                private readonly PlanetData planet;
                private readonly bool wasLoaded;
                private readonly bool wasFactoryLoaded;

                private bool requestedBody;
                private bool requestedFactory;
                private bool disabled;

                private UIStarmapPlanet ui;
                private bool schematicSaved;
                private bool schematicEnabled;

                private Transform root;
                private Transform rootParent;
                private Vector3 rootLocalPosition;
                private Quaternion rootLocalRotation;
                private Vector3 rootLocalScale;
                private bool rootActive;
                private bool rootSaved;
                private bool bodySaved;
                private bool bodyActive;

                private PlanetSimulator simulator;
                private Transform simulatorTransform;
                private Transform simulatorParent;
                private Vector3 simulatorLocalPosition;
                private Quaternion simulatorLocalRotation;
                private Vector3 simulatorLocalScale;
                private bool simulatorSaved;

                public PlanetCtx(FullStarmapPlugin owner, PlanetData planet)
                {
                    this.owner = owner;
                    this.planet = planet;
                    wasLoaded = planet.loaded;
                    wasFactoryLoaded = planet.factoryLoaded;
                }

                public void Update(UIStarmapPlanet newUi, Camera camera)
                {
                    if (disabled) return;

                    if (ui != newUi)
                    {
                        RestoreSchematic();
                        ui = newUi;
                        schematicSaved = false;
                    }

                    RequestAssets();
                    if (planet.gameObject == null) return;

                    PlaceRoot(newUi);
                    PlaceSimulator(newUi);
                    HideSchematic();

                    if (owner.loadFactories.Value && planet.factoryLoaded && planet.factoryModel != null && camera != null)
                        planet.factoryModel.DrawInstancedBatches(camera, true);
                }

                private void RequestAssets()
                {
                    if (!planet.loaded && !planet.loading && !requestedBody && Load != null)
                    {
                        requestedBody = true;
                        Load.Invoke(planet, null);
                    }

                    if (owner.loadFactories.Value && planet.loaded && planet.bodyObject != null && planet.factory != null &&
                        !planet.factoryLoaded && !planet.factoryLoading && !requestedFactory && LoadFactory != null)
                    {
                        requestedFactory = true;
                        LoadFactory.Invoke(planet, null);
                    }
                }

                private static float Radius(Renderer renderer)
                {
                    if (renderer == null) return 0f;
                    Vector3 e = renderer.bounds.extents;
                    return Math.Max(e.x, Math.Max(e.y, e.z));
                }

                private void PlaceRoot(UIStarmapPlanet starmapPlanet)
                {
                    Transform t = planet.gameObject.transform;

                    if (!rootSaved || root != t)
                    {
                        RestoreRoot();
                        root = t;
                        rootParent = t.parent;
                        rootLocalPosition = t.localPosition;
                        rootLocalRotation = t.localRotation;
                        rootLocalScale = t.localScale;
                        rootActive = t.gameObject.activeSelf;
                        rootSaved = true;

                        if (planet.bodyObject != null)
                        {
                            bodyActive = planet.bodyObject.activeSelf;
                            bodySaved = true;
                        }
                    }

                    float targetRadius = Radius(starmapPlanet.planetRenderer);
                    if (targetRadius <= 0.0001f) return;

                    float ratio = targetRadius / Math.Max(1f, planet.realRadius);

                    if (!root.gameObject.activeSelf) root.gameObject.SetActive(true);
                    if (planet.bodyObject != null && !planet.bodyObject.activeSelf) planet.bodyObject.SetActive(true);

                    root.position = starmapPlanet.planetRenderer.bounds.center;
                    root.rotation = starmapPlanet.planetRenderer.transform.rotation;
                    root.localScale = rootLocalScale * ratio;
                }

                private void PlaceSimulator(UIStarmapPlanet starmapPlanet)
                {
                    UniverseSimulator universe = GameMain.universeSimulator;
                    PlanetSimulator found = universe != null ? universe.FindPlanetSimulator(planet) : null;

                    if (found == null || found.transform == null)
                    {
                        RestoreSimulator();
                        return;
                    }

                    if (!simulatorSaved || simulator != found)
                    {
                        RestoreSimulator();
                        simulator = found;
                        simulatorTransform = found.transform;
                        simulatorParent = simulatorTransform.parent;
                        simulatorLocalPosition = simulatorTransform.localPosition;
                        simulatorLocalRotation = simulatorTransform.localRotation;
                        simulatorLocalScale = simulatorTransform.localScale;
                        simulatorSaved = true;
                    }

                    float targetRadius = Radius(starmapPlanet.planetRenderer);
                    if (targetRadius <= 0.0001f) return;

                    float ratio = targetRadius / Math.Max(1f, planet.realRadius);
                    simulatorTransform.position = starmapPlanet.planetRenderer.bounds.center;
                    simulatorTransform.rotation = starmapPlanet.planetRenderer.transform.rotation;
                    simulatorTransform.localScale = simulatorLocalScale * ratio;
                }

                private void HideSchematic()
                {
                    if (ui == null || ui.planetRenderer == null) return;
                    if (!schematicSaved)
                    {
                        schematicEnabled = ui.planetRenderer.enabled;
                        schematicSaved = true;
                    }
                    ui.planetRenderer.enabled = false;
                }

                private void RestoreSchematic()
                {
                    if (schematicSaved && ui != null && ui.planetRenderer != null)
                        ui.planetRenderer.enabled = schematicEnabled;
                    schematicSaved = false;
                }

                private void RestoreRoot()
                {
                    if (!rootSaved || root == null)
                    {
                        rootSaved = false;
                        return;
                    }

                    root.SetParent(rootParent, false);
                    root.localPosition = rootLocalPosition;
                    root.localRotation = rootLocalRotation;
                    root.localScale = rootLocalScale;
                    root.gameObject.SetActive(rootActive);

                    if (bodySaved && planet.bodyObject != null)
                        planet.bodyObject.SetActive(bodyActive);

                    root = null;
                    rootSaved = false;
                    bodySaved = false;
                }

                private void RestoreSimulator()
                {
                    if (simulatorSaved && simulatorTransform != null)
                    {
                        simulatorTransform.SetParent(simulatorParent, false);
                        simulatorTransform.localPosition = simulatorLocalPosition;
                        simulatorTransform.localRotation = simulatorLocalRotation;
                        simulatorTransform.localScale = simulatorLocalScale;
                    }

                    simulator = null;
                    simulatorTransform = null;
                    simulatorSaved = false;
                }

                public void Disable()
                {
                    disabled = true;
                    RestoreSchematic();
                    RestoreSimulator();
                    RestoreRoot();
                }

                public void Dispose(bool unload)
                {
                    RestoreSchematic();
                    RestoreSimulator();
                    RestoreRoot();

                    if (!unload || planet == null || GameMain.localPlanet == planet)
                        return;

                    if (!wasFactoryLoaded && requestedFactory && UnloadFactory != null)
                    {
                        try { UnloadFactory.Invoke(planet, null); }
                        catch { }
                    }

                    if (!wasLoaded && requestedBody && Unload != null)
                    {
                        try { Unload.Invoke(planet, null); }
                        catch { }
                    }
                }
            }
        }
    }
}
