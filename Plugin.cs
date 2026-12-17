// HUD behavior adapted from NO_Tactitools Plus 0.7.26.0.
// Original work copyright (c) 2026 George Pied, used under the MIT License.

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using NuclearOption.PhysicalHUD;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;
using UnityEngine.UI;

namespace ThirdPersonHUDPlusStandalone
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInProcess("NuclearOption.exe")]
    [BepInDependency("com.george.NO_Tactitools", BepInDependency.DependencyFlags.SoftDependency)]
    [BepInIncompatibility("com.yessidor.NO_Tactitools-plus")]
    [BepInIncompatibility("com.gnol.thirdpersonhud")]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.nuclearoption.thirdpersonhudplusstandalone";
        public const string PluginName = "Third Person HUD Plus - Standalone";
        public const string PluginVersion = "1.2.0";

        internal static ConfigEntry<bool> HudEnabled;
        internal static ConfigEntry<bool> HudRoll;
        internal static ConfigEntry<bool> HudBoundToScreen;
        internal static ConfigEntry<Vector2> HudScreenOffset;
        internal static ManualLogSource PluginLogger;

        private Harmony harmony;

        private void Awake()
        {
            PluginLogger = Logger;

            HudEnabled = Config.Bind(
                "Third Person HUD",
                "Enabled",
                true,
                "Show the flight HUD in Orbit and Chase cameras while following your aircraft.");

            HudRoll = Config.Bind(
                "Third Person HUD",
                "HUD Roll",
                false,
                "Allow the HUD to roll with the aircraft in the Orbit camera. False keeps it level; the aircraft symbol still banks.");

            HudBoundToScreen = Config.Bind(
                "Third Person HUD",
                "HUD Bound To Screen",
                false,
                "Pin the old flat HUD to the screen. Has no effect on the 3D HUD added in game version 0.35.");

            HudScreenOffset = Config.Bind(
                "Third Person HUD",
                "HUD Screen Offset",
                Vector2.zero,
                "Pixel offset used when HUD Bound To Screen is true.");

            HudEnabled.SettingChanged += OnHudEnabledChanged;

            harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(Plugin).Assembly);

            // Register after Unity's layout rebuild handler. The scene's floating
            // origin moves Canvas roots during LateUpdate; final UI coordinates
            // must be assigned after those roots and their layout have settled.
            _ = CanvasUpdateRegistry.instance;
            Canvas.willRenderCanvases += ThirdPersonHud.BeforeCanvasRender;

            ThirdPersonHud.TrySetRegularNottCompatibility("Plugin startup");

            Logger.LogInfo("HUD-only plugin loaded. Regular NOTT, autopilot, and targeting features were not included.");
            Logger.LogInfo("HUD uses canvas-relative coordinates at render time (world-shift snap fix).");
        }

        private void OnDestroy()
        {
            Canvas.willRenderCanvases -= ThirdPersonHud.BeforeCanvasRender;
        }

        private static void OnHudEnabledChanged(object sender, EventArgs eventArgs)
        {
            ThirdPersonHud.TrySetRegularNottCompatibility("Enabled setting changed");
            ThirdPersonHud.TryApplyCanvas("Enabled setting changed");
        }
    }

    internal static class ThirdPersonHud
    {
        private static readonly FieldInfo FuelReadingField =
            AccessTools.Field(typeof(FuelGauge), "fuelReading");

        private static readonly FieldInfo ThrottleReadingField =
            AccessTools.Field(typeof(ThrottleGauge), "throttleReading");

        // Direct field access avoids reflection/boxing in the per-frame projection pass.
        private static readonly AccessTools.FieldRef<FlightHud, Transform> CockpitTransform =
            AccessTools.FieldRefAccess<FlightHud, Transform>("cockpitTransform");
        private static readonly AccessTools.FieldRef<FlightHud, GameObject> PitchCenter =
            AccessTools.FieldRefAccess<FlightHud, GameObject>("pitchCompassCenter");
        private static readonly AccessTools.FieldRef<FlightHud, RawImage> PitchCompass =
            AccessTools.FieldRefAccess<FlightHud, RawImage>("pitchCompass");
        private static readonly AccessTools.FieldRef<FlightHud, Canvas> HudCanvas =
            AccessTools.FieldRefAccess<FlightHud, Canvas>("canvas");
        private static readonly AccessTools.FieldRef<PhysicalHUDCenter, Transform> PitchLadderGimbal =
            AccessTools.FieldRefAccess<PhysicalHUDCenter, Transform>("pitchLadderGimbal");

        private static readonly FieldInfo CameraModeField =
            AccessTools.Field(typeof(CameraStateManager), "cameraMode");

        private static readonly MethodInfo EffectiveCameraModeMethod =
            AccessTools.Method(typeof(ThirdPersonHud), nameof(GetEffectiveCameraMode));

        private static readonly HashSet<string> LoggedErrors = new HashSet<string>();

        private static FieldInfo regularNottThirdPersonLoadedField;
        private static bool externalCanvasWasEnabled;
        private static bool mapNeedsCockpitRestore;
        private static bool regularNottCompatibilityLogged;
        private static FuelGauge currentFuelGauge;
        private static ThrottleGauge currentThrottleGauge;
        private static bool renderPassLogged;

        internal static void BeforeCanvasRender()
        {
            try
            {
                UpdateFlightHud(SceneSingleton<FlightHud>.i, SceneSingleton<CameraStateManager>.i);
            }
            catch (Exception exception)
            {
                LogErrorOnce("Canvas render HUD synchronization", exception);
            }
        }

        internal static void TryApplyCanvas(string context)
        {
            try
            {
                ApplyCanvas();
            }
            catch (Exception exception)
            {
                LogErrorOnce(context, exception);
            }
        }

        internal static void TrySetRegularNottCompatibility(string context)
        {
            try
            {
                SetRegularNottCompatibility();
            }
            catch (Exception exception)
            {
                LogErrorOnce(context + " (regular NOTT compatibility)", exception);
            }
        }

        private static void SetRegularNottCompatibility()
        {
            if (regularNottThirdPersonLoadedField == null)
            {
                Type compatibilityType = AccessTools.TypeByName(
                    "NO_Tactitools.UI.HMD.ArtificialHorizonPlugin");

                if (compatibilityType == null)
                {
                    return;
                }

                regularNottThirdPersonLoadedField = AccessTools.Field(
                    compatibilityType,
                    "IsThirdPersonModLoaded");
            }

            if (regularNottThirdPersonLoadedField == null)
            {
                return;
            }

            bool enabled = Plugin.HudEnabled != null && Plugin.HudEnabled.Value;
            regularNottThirdPersonLoadedField.SetValue(null, enabled);

            if (enabled && !regularNottCompatibilityLogged && Plugin.PluginLogger != null)
            {
                Plugin.PluginLogger.LogInfo(
                    "Regular NOTT compatibility enabled: its extra external-view horizon is suppressed to prevent a duplicate HUD.");
                regularNottCompatibilityLogged = true;
            }
        }

        private static bool IsExternalCamera()
        {
            CameraMode cameraMode = CameraStateManager.cameraMode;
            return cameraMode == CameraMode.orbit || cameraMode == CameraMode.chase;
        }

        private static bool IsFollowingLocalAircraft()
        {
            CombatHUD combatHud = SceneSingleton<CombatHUD>.i;
            CameraStateManager cameraManager = SceneSingleton<CameraStateManager>.i;

            return combatHud != null &&
                   combatHud.aircraft != null &&
                   cameraManager != null &&
                   combatHud.aircraft == cameraManager.followingUnit;
        }

        private static bool ShouldShowExternalHud()
        {
            return Plugin.HudEnabled != null &&
                   Plugin.HudEnabled.Value &&
                   IsExternalCamera() &&
                   IsFollowingLocalAircraft();
        }

        private static CameraMode GetEffectiveCameraMode()
        {
            // The game draws its 3D HUD, landing guides and G-force blackout only in
            // cockpit mode. Report cockpit mode to those methods while this mod owns
            // the HUD. The 3D HUD is placed from the live camera position, so it
            // lines up with the world from outside the aircraft too.
            return ShouldShowExternalHud()
                ? CameraMode.cockpit
                : CameraStateManager.cameraMode;
        }

        private static IEnumerable<CodeInstruction> TreatExternalViewAsCockpit(
            IEnumerable<CodeInstruction> instructions,
            string context)
        {
            bool replaced = false;

            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldsfld &&
                    Equals(instruction.operand, CameraModeField))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = EffectiveCameraModeMethod;
                    replaced = true;
                }

                yield return instruction;
            }

            if (!replaced && Plugin.PluginLogger != null)
            {
                Plugin.PluginLogger.LogWarning(
                    "Third-person view could not patch '" + context + "'.");
            }
        }

        private static void ApplyCanvas()
        {
            if (ShouldShowExternalHud())
            {
                if (SceneSingleton<FlightHud>.i != null)
                {
                    FlightHud.EnableCanvas(true);
                }

                if (SceneSingleton<DynamicMap>.i != null)
                {
                    DynamicMap.EnableCanvas(true);
                    mapNeedsCockpitRestore = false;
                }

                externalCanvasWasEnabled = true;
                return;
            }

            if (!IsExternalCamera())
            {
                // The cockpit camera owns its normal canvas state.
                externalCanvasWasEnabled = false;
                return;
            }

            if (!externalCanvasWasEnabled)
            {
                return;
            }

            if (SceneSingleton<FlightHud>.i != null)
            {
                FlightHud.EnableCanvas(false);
            }

            if (SceneSingleton<DynamicMap>.i != null)
            {
                DynamicMap.EnableCanvas(false);
                mapNeedsCockpitRestore = true;
            }

            externalCanvasWasEnabled = false;
        }

        private static void RestoreCockpitMap()
        {
            if (!mapNeedsCockpitRestore || SceneSingleton<DynamicMap>.i == null)
            {
                return;
            }

            DynamicMap.EnableCanvas(true);
            mapNeedsCockpitRestore = false;
        }

        private static void UpdateFlightHud(FlightHud flightHud, CameraStateManager cameraManager)
        {
            if (flightHud == null || !flightHud.isActiveAndEnabled ||
                cameraManager == null || cameraManager != SceneSingleton<CameraStateManager>.i ||
                !ShouldShowExternalHud())
            {
                return;
            }

            Camera camera = cameraManager.mainCamera;
            Transform cockpit = CockpitTransform(flightHud);
            Aircraft aircraft = flightHud.CurrentAircraft;
            Rigidbody body = aircraft != null && aircraft.cockpit != null ? aircraft.cockpit.rb : null;
            if (camera == null || cockpit == null || body == null)
            {
                return;
            }

            CameraMode cameraMode = CameraStateManager.cameraMode;
            Transform hudCenter = flightHud.GetHUDCenter();
            if (hudCenter == null)
            {
                return;
            }

            Canvas canvas = HudCanvas(flightHud);
            if (canvas == null || !canvas.isActiveAndEnabled)
            {
                return;
            }
            Canvas rootCanvas = canvas.rootCanvas;
            RectTransform canvasRect = rootCanvas.transform as RectTransform;
            if (canvasRect == null)
            {
                return;
            }

            // Run after camera movement AND Canvas layout. An origin shift moves
            // Canvas roots too, so raw screen pixels must not be world positions.
            // Do not call FlightHud.Update again: other mods patch it too.
            Vector3 cockpitPosition = cockpit.position;
            if (Plugin.HudBoundToScreen.Value)
            {
                Vector2 offset = Plugin.HudScreenOffset.Value;
                Rect viewport = camera.pixelRect;
                SetHudScreenPosition(hudCenter, rootCanvas, canvasRect, new Vector3(
                    viewport.center.x + offset.x,
                    viewport.center.y + offset.y,
                    0f));
            }
            else
            {
                SetHudScreenPosition(hudCenter, rootCanvas, canvasRect, ProjectHudPoint(
                    camera, cockpitPosition + cockpit.forward * 4000f));
            }

            float cameraRoll = camera.transform.eulerAngles.z;
            float aircraftRoll = cockpit.eulerAngles.z;
            bool levelOrbitHud = !Plugin.HudRoll.Value && cameraMode == CameraMode.orbit;
            hudCenter.eulerAngles = new Vector3(0f, 0f,
                levelOrbitHud ? 0f : aircraftRoll - cameraRoll);

            GameObject pitchCenter = PitchCenter(flightHud);
            if (pitchCenter != null)
            {
                pitchCenter.transform.eulerAngles = new Vector3(0f, 0f,
                    levelOrbitHud ? aircraftRoll : -cameraRoll);
            }

            RawImage pitchCompass = PitchCompass(flightHud);
            if (pitchCompass != null)
            {
                pitchCompass.transform.localScale = Vector3.one * (50f / camera.fieldOfView);
            }

            // Correct this world-space marker after moving its HUD parent, otherwise
            // the parent correction itself offsets the marker a second time.
            Image velocityVector = flightHud.velocityVector;
            if (velocityVector != null && velocityVector.gameObject.activeSelf)
            {
                SetHudScreenPosition(velocityVector.transform, rootCanvas, canvasRect, ProjectHudPoint(
                    camera, cockpitPosition + body.linearVelocity * 1000f));
            }

            if (currentFuelGauge != null)
            {
                UpdateGaugeRoll(currentFuelGauge, FuelReadingField);
            }
            if (currentThrottleGauge != null)
            {
                UpdateGaugeRoll(currentThrottleGauge, ThrottleReadingField);
            }
            if (!renderPassLogged && Plugin.PluginLogger != null)
            {
                Plugin.PluginLogger.LogInfo("HUD render synchronization active on " + rootCanvas.renderMode + " canvas.");
                renderPassLogged = true;
            }
        }

        private static void SetHudScreenPosition(
            Transform element, Canvas canvas, RectTransform canvasRect, Vector3 screenPosition)
        {
            if (!CanvasCoordinates.IsFinite(screenPosition.x) ||
                !CanvasCoordinates.IsFinite(screenPosition.y) ||
                !CanvasCoordinates.IsFinite(screenPosition.z))
            {
                return;
            }

            if (canvas.renderMode == RenderMode.WorldSpace)
            {
                Vector3 worldPosition;
                if (RectTransformUtility.ScreenPointToWorldPointInRectangle(
                    canvasRect, screenPosition, canvas.worldCamera, out worldPosition))
                {
                    element.position = worldPosition;
                }
                return;
            }

            Rect pixels = new Rect(0f, 0f, Screen.width, Screen.height);
            if (canvas.renderMode == RenderMode.ScreenSpaceCamera && canvas.worldCamera != null)
            {
                pixels = canvas.worldCamera.pixelRect;
            }
            if (pixels.width <= 0f || pixels.height <= 0f)
            {
                return;
            }

            Rect bounds = canvasRect.rect;
            Vector3 canvasPosition = new Vector3(
                CanvasCoordinates.ToCanvasAxis(screenPosition.x, pixels.xMin, pixels.width, bounds.xMin, bounds.width),
                CanvasCoordinates.ToCanvasAxis(screenPosition.y, pixels.yMin, pixels.height, bounds.yMin, bounds.height),
                screenPosition.z);
            // TransformPoint cancels the root translation when Unity stores this
            // as a child-local position. A later origin/layout reset cannot add a jump.
            element.position = canvasRect.TransformPoint(canvasPosition);
        }

        private static Vector3 ProjectHudPoint(Camera camera, Vector3 worldPosition)
        {
            Vector3 screenPosition = camera.WorldToScreenPoint(worldPosition);
            // Flatten visible points onto the HUD plane. Keep signed depth for
            // points behind the camera, matching the game's projection convention.
            if (screenPosition.z > 0f)
            {
                screenPosition.z = 0f;
            }
            return screenPosition;
        }

        private static void UpdateGaugeRoll(object gauge, FieldInfo readingField)
        {
            if (gauge == null ||
                readingField == null ||
                Plugin.HudRoll.Value ||
                !ShouldShowExternalHud())
            {
                return;
            }

            Component reading = readingField.GetValue(gauge) as Component;
            if (reading != null)
            {
                SetWorldRoll(reading.transform, 0f);
            }
        }

        private static void SetWorldRoll(Transform transform, float roll)
        {
            if (transform == null)
            {
                return;
            }

            Vector3 angles = transform.eulerAngles;
            angles.z = roll;
            transform.eulerAngles = angles;
        }

        private static void LogErrorOnce(string context, Exception exception)
        {
            if (!LoggedErrors.Add(context) || Plugin.PluginLogger == null)
            {
                return;
            }

            Plugin.PluginLogger.LogWarning(
                "Third-person HUD skipped '" + context + "': " + exception.Message);
        }

        [HarmonyPatch(typeof(PhysicalHUDRoot), "LateUpdate")]
        private static class PhysicalHudRootPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(
                IEnumerable<CodeInstruction> instructions)
            {
                return TreatExternalViewAsCockpit(instructions, "PhysicalHUDRoot.LateUpdate");
            }
        }

        [HarmonyPatch(typeof(PhysicalAirbaseOverlay), "LateUpdate")]
        private static class PhysicalAirbaseOverlayPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(
                IEnumerable<CodeInstruction> instructions)
            {
                return TreatExternalViewAsCockpit(instructions, "PhysicalAirbaseOverlay.LateUpdate");
            }
        }

        // Keeps the 3D HUD upright in the Orbit camera. The horizon ladder, aircraft
        // symbol and flight-path marker keep their true attitude and direction.
        [HarmonyPatch(typeof(PhysicalHUDCenter), nameof(PhysicalHUDCenter.UpdateFlightInstruments))]
        private static class LevelPhysicalHudPatch
        {
            private static PhysicalHUDCenter leveledCenter;
            private static Vector3 waterlinePosition;
            private static Quaternion waterlineRotation;

            private static void Prefix(PhysicalHUDCenter __instance)
            {
                // The game never resets the aircraft symbol, so undo last frame's change.
                if (leveledCenter == null || leveledCenter != __instance)
                {
                    return;
                }

                leveledCenter = null;
                __instance.WaterlineRenderer.transform.localPosition = waterlinePosition;
                __instance.WaterlineRenderer.transform.localRotation = waterlineRotation;
            }

            private static void Postfix(PhysicalHUDCenter __instance)
            {
                if (Plugin.HudRoll.Value ||
                    CameraStateManager.cameraMode != CameraMode.orbit ||
                    !ShouldShowExternalHud())
                {
                    return;
                }

                Transform center = __instance.transform;
                Vector3 up = Vector3.ProjectOnPlane(
                    SceneSingleton<CameraStateManager>.i.mainCamera.transform.up, center.forward);
                if (up.sqrMagnitude < 0.0001f)
                {
                    return;
                }

                Transform ladder = PitchLadderGimbal(__instance);
                Transform waterline = __instance.WaterlineRenderer.transform;
                Transform flightPath = __instance.FlightPathMarker;

                waterlinePosition = waterline.localPosition;
                waterlineRotation = waterline.localRotation;
                leveledCenter = __instance;

                Vector3 ladderPosition = ladder.position;
                Quaternion ladderRotation = ladder.rotation;
                Vector3 symbolPosition = waterline.position;
                Quaternion symbolRotation = waterline.rotation;
                Vector3 flightPathPosition = flightPath.position;

                center.rotation = Quaternion.LookRotation(center.forward, up);

                ladder.SetPositionAndRotation(ladderPosition, ladderRotation);
                waterline.SetPositionAndRotation(symbolPosition, symbolRotation);
                flightPath.position = flightPathPosition;
            }
        }

        [HarmonyPatch(typeof(DynamicMap), "Minimize")]
        private static class DynamicMapMinimizePatch
        {
            private static void Postfix()
            {
                TryApplyCanvas("DynamicMap.Minimize");
            }
        }

        [HarmonyPatch(typeof(MainMenu), "Start")]
        private static class MainMenuStartPatch
        {
            private static void Postfix()
            {
                TrySetRegularNottCompatibility("MainMenu.Start");
            }
        }

        [HarmonyPatch(typeof(DynamicMap), "Maximize")]
        private static class DynamicMapMaximizePatch
        {
            private static void Postfix()
            {
                TryApplyCanvas("DynamicMap.Maximize");
            }
        }

        [HarmonyPatch(typeof(CameraCockpitState), "EnterState")]
        private static class CameraCockpitEnterPatch
        {
            private static void Postfix()
            {
                externalCanvasWasEnabled = false;

                try
                {
                    RestoreCockpitMap();
                }
                catch (Exception exception)
                {
                    LogErrorOnce("CameraCockpitState.EnterState map restore", exception);
                }
            }
        }

        [HarmonyPatch(typeof(CameraOrbitState), "EnterState")]
        private static class CameraOrbitEnterPatch
        {
            private static void Postfix()
            {
                TryApplyCanvas("CameraOrbitState.EnterState");
            }
        }

        [HarmonyPatch(typeof(CameraChaseState), "EnterState")]
        private static class CameraChaseEnterPatch
        {
            private static void Postfix()
            {
                TryApplyCanvas("CameraChaseState.EnterState");
            }
        }

        [HarmonyPatch(typeof(GameplayUI), "ResumeGame")]
        private static class GameplayUiResumePatch
        {
            private static void Postfix()
            {
                TryApplyCanvas("GameplayUI.ResumeGame");
            }
        }

        [HarmonyPatch(typeof(GLOC), nameof(GLOC.SimulateGLOC))]
        private static class GLocSimulatePatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(
                IEnumerable<CodeInstruction> instructions)
            {
                return TreatExternalViewAsCockpit(instructions, "GLOC.SimulateGLOC");
            }
        }

        [HarmonyPatch(typeof(GLOC), "GLOC_OnSwitchCamera")]
        private static class GLocCameraSwitchPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(
                IEnumerable<CodeInstruction> instructions)
            {
                return TreatExternalViewAsCockpit(instructions, "GLOC.GLOC_OnSwitchCamera");
            }
        }

        [HarmonyPatch(typeof(FuelGauge), "Refresh")]
        private static class FuelGaugeRefreshPatch
        {
            private static void Postfix(FuelGauge __instance)
            {
                currentFuelGauge = __instance;
                try
                {
                    UpdateGaugeRoll(__instance, FuelReadingField);
                }
                catch (Exception exception)
                {
                    LogErrorOnce("FuelGauge.Refresh", exception);
                }
            }
        }

        [HarmonyPatch(typeof(ThrottleGauge), "Refresh")]
        private static class ThrottleGaugeRefreshPatch
        {
            private static void Postfix(ThrottleGauge __instance)
            {
                currentThrottleGauge = __instance;
                try
                {
                    UpdateGaugeRoll(__instance, ThrottleReadingField);
                }
                catch (Exception exception)
                {
                    LogErrorOnce("ThrottleGauge.Refresh", exception);
                }
            }
        }
    }
}
