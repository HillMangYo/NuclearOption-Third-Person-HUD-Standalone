// HUD behavior adapted from NO_Tactitools Plus 0.7.26.0.
// Original work copyright (c) 2026 George Pied, used under the MIT License.

using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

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
        public const string PluginVersion = "1.1.0";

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
                "Allow the HUD to roll with the aircraft. False keeps the main HUD level.");

            HudBoundToScreen = Config.Bind(
                "Third Person HUD",
                "HUD Bound To Screen",
                false,
                "Pin the HUD center to the screen instead of using the game's normal HUD position.");

            HudScreenOffset = Config.Bind(
                "Third Person HUD",
                "HUD Screen Offset",
                Vector2.zero,
                "Pixel offset used when HUD Bound To Screen is true.");

            HudEnabled.SettingChanged += OnHudEnabledChanged;

            harmony = new Harmony(PluginGuid);
            harmony.PatchAll(typeof(Plugin).Assembly);

            ThirdPersonHud.TrySetRegularNottCompatibility("Plugin startup");

            Logger.LogInfo("HUD-only plugin loaded. Regular NOTT, autopilot, and targeting features were not included.");
        }

        private static void OnHudEnabledChanged(object sender, EventArgs eventArgs)
        {
            ThirdPersonHud.TrySetRegularNottCompatibility("Enabled setting changed");
            ThirdPersonHud.TryApplyCanvas("Enabled setting changed");
        }
    }

    internal static class ThirdPersonHud
    {
        private static readonly FieldInfo PitchCompassCenterField =
            AccessTools.Field(typeof(FlightHud), "pitchCompassCenter");

        private static readonly FieldInfo CockpitTransformField =
            AccessTools.Field(typeof(FlightHud), "cockpitTransform");

        private static readonly FieldInfo FuelReadingField =
            AccessTools.Field(typeof(FuelGauge), "fuelReading");

        private static readonly FieldInfo ThrottleReadingField =
            AccessTools.Field(typeof(ThrottleGauge), "throttleReading");

        private static readonly FieldInfo CameraModeField =
            AccessTools.Field(typeof(CameraStateManager), "cameraMode");

        private static readonly MethodInfo EffectiveGForceCameraModeMethod =
            AccessTools.Method(typeof(ThirdPersonHud), nameof(GetEffectiveGForceCameraMode));

        private static readonly HashSet<string> LoggedErrors = new HashSet<string>();

        private static FieldInfo regularNottThirdPersonLoadedField;
        private static bool externalCanvasWasEnabled;
        private static bool mapNeedsCockpitRestore;
        private static bool regularNottCompatibilityLogged;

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

        private static CameraMode GetEffectiveGForceCameraMode()
        {
            // GLOC only renders its stock blackout in cockpit mode. Report cockpit
            // mode while this mod owns the HUD so the game reuses the exact same
            // blackout, desaturation, vignette, and muffled-audio effect.
            return ShouldShowExternalHud()
                ? CameraMode.cockpit
                : CameraStateManager.cameraMode;
        }

        private static IEnumerable<CodeInstruction> EnableExternalGForceEffect(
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
                    instruction.operand = EffectiveGForceCameraModeMethod;
                    replaced = true;
                }

                yield return instruction;
            }

            if (!replaced && Plugin.PluginLogger != null)
            {
                Plugin.PluginLogger.LogWarning(
                    "Third-person G-force effect could not patch '" + context + "'.");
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

        private static void UpdateFlightHud(FlightHud flightHud)
        {
            if (flightHud == null || !ShouldShowExternalHud())
            {
                return;
            }

            CameraMode cameraMode = CameraStateManager.cameraMode;
            Transform hudCenter = flightHud.GetHUDCenter();

            if (!Plugin.HudRoll.Value && cameraMode == CameraMode.orbit)
            {
                SetWorldRoll(hudCenter, 0f);

                GameObject pitchCompassCenter = GetFieldValue<GameObject>(
                    PitchCompassCenterField,
                    flightHud);

                Transform cockpitTransform = GetFieldValue<Transform>(
                    CockpitTransformField,
                    flightHud);

                if (pitchCompassCenter != null && cockpitTransform != null)
                {
                    SetWorldRoll(pitchCompassCenter.transform, cockpitTransform.eulerAngles.z);
                }
            }

            if (Plugin.HudBoundToScreen.Value && hudCenter != null)
            {
                Vector2 offset = Plugin.HudScreenOffset.Value;
                hudCenter.position = new Vector3(
                    0.5f * Screen.width + offset.x,
                    0.5f * Screen.height + offset.y,
                    0f);
            }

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

        private static T GetFieldValue<T>(FieldInfo field, object instance) where T : class
        {
            if (field == null || instance == null)
            {
                return null;
            }

            return field.GetValue(instance) as T;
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

        [HarmonyPatch(typeof(FlightHud), "Update")]
        private static class FlightHudUpdatePatch
        {
            private static void Postfix(FlightHud __instance)
            {
                try
                {
                    UpdateFlightHud(__instance);
                }
                catch (Exception exception)
                {
                    LogErrorOnce("FlightHud.Update", exception);
                }
            }
        }

        [HarmonyPatch(typeof(GLOC), nameof(GLOC.SimulateGLOC))]
        private static class GLocSimulatePatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(
                IEnumerable<CodeInstruction> instructions)
            {
                return EnableExternalGForceEffect(instructions, "GLOC.SimulateGLOC");
            }
        }

        [HarmonyPatch(typeof(GLOC), "GLOC_OnSwitchCamera")]
        private static class GLocCameraSwitchPatch
        {
            private static IEnumerable<CodeInstruction> Transpiler(
                IEnumerable<CodeInstruction> instructions)
            {
                return EnableExternalGForceEffect(instructions, "GLOC.GLOC_OnSwitchCamera");
            }
        }

        [HarmonyPatch(typeof(FuelGauge), "Refresh")]
        private static class FuelGaugeRefreshPatch
        {
            private static void Postfix(FuelGauge __instance)
            {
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
