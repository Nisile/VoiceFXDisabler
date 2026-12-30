using System;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace VoiceFxDisabler;

[BepInPlugin("Nisile.VoiceFxDisabler", "VoiceFxDisabler", "1.0.1")]
public class VoiceFxDisablerPlugin : BaseUnityPlugin
{
    internal static VoiceFxDisablerPlugin Instance { get; private set; } = null!;
    internal new static ManualLogSource Logger => Instance._logger;
    private ManualLogSource _logger => base.Logger;

    private static ConfigEntry<KeyboardShortcut> _toggleKey = null!;
    internal static bool DisableVoiceEffects = false;

    internal static string HudMessage = string.Empty;
    internal static float HudMessageTimer;

    private void Awake()
    {
        Instance = this;
        this.gameObject.transform.parent = null;
        this.gameObject.hideFlags = HideFlags.HideAndDontSave;

        _toggleKey = Config.Bind(
            "General",
            "ToggleVoiceFxKey",
            new KeyboardShortcut(KeyCode.F10),
            "Клавиша отключения/включения эффектов голоса (TeethBot, Плевака, гармошка/флейта и т.п.)");

        DisableVoiceEffects = Config.Bind(
            "General",
            "DisableVoiceEffectsByDefault",
            false,
            "Отключать эффекты голоса при запуске (false = Voice FX ON)").Value;

        CachedReflection.Init();

        // PatchAll(assembly) scans every type in the mod assembly for [HarmonyPatch],
        // including VoiceFxDisablerPatches. PatchAll(typeof(VoiceFxDisablerPlugin)) would only
        // scan the plugin class itself and silently apply nothing.
        var harmony = new Harmony(Info.Metadata.GUID);
        try
        {
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            PatchOptionalVoiceMute(harmony);
        }
        catch (Exception ex)
        {
            Logger.LogError($"[VoiceFxDisabler] PatchAll failed: {ex.Message}");
        }

        var overlayObj = new GameObject("VoiceFxHudOverlay");
        UnityEngine.Object.DontDestroyOnLoad(overlayObj);
        overlayObj.hideFlags = HideFlags.HideAndDontSave;
        overlayObj.AddComponent<VoiceFxHudOverlay>();

        Logger.LogInfo($"{Info.Metadata.GUID} v{Info.Metadata.Version} has loaded! Initial VoiceFX={(DisableVoiceEffects ? "OFF" : "ON")}");
    }

    private void Update()
    {
        if (_toggleKey.Value.IsDown())
        {
            DisableVoiceEffects = !DisableVoiceEffects;
            Logger.LogInfo($"Voice FX disabler: {(DisableVoiceEffects ? "ON (effects disabled)" : "OFF (effects enabled)")}");

            HudMessage = DisableVoiceEffects ? "Voice FX: OFF" : "Voice FX: ON";
            HudMessageTimer = 2.5f;

            if (DisableVoiceEffects)
                ResetAllVoiceEffects();
        }
    }

    internal static void ResetAllVoiceEffects()
    {
        var all = Resources.FindObjectsOfTypeAll<PlayerVoiceChat>();
        for (int i = 0; i < all.Length; i++)
        {
            var vc = all[i];
            if (vc == null || vc.gameObject == null || !vc.gameObject.scene.IsValid())
                continue;

            try
            {
                vc.OverridePitchCancel();

                // Finish the pitch restore immediately instead of letting it lerp back.
                if (CachedReflection.PitchLerpRef != null)
                    CachedReflection.PitchLerpRef(vc) = 0f;

                // Instruments (harmonica, pan flute, mouth harp, ocarina) mute the voice via
                // OverrideVolumeMute; drop the active mute timer so the voice comes back at once.
                if (CachedReflection.VolumeMuteTimerRef != null)
                    CachedReflection.VolumeMuteTimerRef(vc) = 0f;

                if (CachedReflection.VoiceDistortionTimerRef != null)
                    CachedReflection.VoiceDistortionTimerRef(vc) = 0f;
                if (CachedReflection.DistortedOverrideActiveRef != null)
                    CachedReflection.DistortedOverrideActiveRef(vc) = false;
                if (CachedReflection.VolumeStutterTimerRef != null)
                    CachedReflection.VolumeStutterTimerRef(vc) = 0f;
                if (CachedReflection.VolumeStutterCurrentRef != null)
                    CachedReflection.VolumeStutterCurrentRef(vc) = 1f;
                if (CachedReflection.OverrideHearSelfTimerRef != null)
                    CachedReflection.OverrideHearSelfTimerRef(vc) = 0f;

                if (CachedReflection.InLobbyMixerRef != null)
                {
                    bool inLobby = CachedReflection.InLobbyMixerRef(vc);
                    vc.ToggleMixer(inLobby, false);
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning($"ResetAllVoiceEffects skipped an instance: {ex.Message}");
            }
        }
    }

    // PlayerVoiceChat.OverrideVolumeMute exists in current game builds (used by ValuableMusicInstrument:
    // harmonica, pan flute, mouth harp, ocarina) but is missing from older reference assemblies such as
    // R.E.P.O.GameLibs.Steam 0.4.4, so it is resolved by name instead of being referenced directly.
    private static void PatchOptionalVoiceMute(Harmony harmony)
    {
        var volumeMute = AccessTools.Method(typeof(PlayerVoiceChat), "OverrideVolumeMute");
        if (volumeMute == null)
        {
            Logger.LogWarning("[VoiceFxDisabler] PlayerVoiceChat.OverrideVolumeMute not found; instrument mute will not be disabled.");
            return;
        }

        harmony.Patch(volumeMute, prefix: new HarmonyMethod(
            typeof(VoiceFxDisablerPatches),
            nameof(VoiceFxDisablerPatches.OverrideVolumeMutePrefix)));
        Logger.LogInfo("[VoiceFxDisabler] Patched PlayerVoiceChat.OverrideVolumeMute.");
    }

    internal static void LogReflectionWarning(string message)
    {
        if (Instance != null && Logger != null)
            Logger.LogWarning(message);
    }
}

internal static class CachedReflection
{
    internal static AccessTools.FieldRef<PlayerVoiceChat, bool>? InLobbyMixerRef;
    internal static AccessTools.FieldRef<PlayerVoiceChat, float>? VoiceDistortionTimerRef;
    internal static AccessTools.FieldRef<PlayerVoiceChat, bool>? DistortedOverrideActiveRef;
    internal static AccessTools.FieldRef<PlayerVoiceChat, float>? VolumeStutterTimerRef;
    internal static AccessTools.FieldRef<PlayerVoiceChat, float>? VolumeStutterCurrentRef;
    internal static AccessTools.FieldRef<PlayerVoiceChat, float>? OverrideHearSelfTimerRef;
    internal static AccessTools.FieldRef<PlayerVoiceChat, float>? PitchLerpRef;
    internal static AccessTools.FieldRef<PlayerVoiceChat, float>? VolumeMuteTimerRef;

    internal static void Init()
    {
        InLobbyMixerRef = TryBind<bool>("inLobbyMixer");
        VoiceDistortionTimerRef = TryBind<float>("voiceDistortionOvertimeTimer");
        DistortedOverrideActiveRef = TryBind<bool>("distortedOverrideActive");
        VolumeStutterTimerRef = TryBind<float>("overrideVolumeStutterTimer");
        VolumeStutterCurrentRef = TryBind<float>("overrideVolumeStutterCurrent");
        OverrideHearSelfTimerRef = TryBind<float>("overrideHearSelfTimer");
        PitchLerpRef = TryBind<float>("overridePitchLerp");
        VolumeMuteTimerRef = TryBind<float>("overrideVolumeMuteTimer");
    }

    private static AccessTools.FieldRef<PlayerVoiceChat, TField>? TryBind<TField>(string fieldName)
    {
        try
        {
            if (AccessTools.Field(typeof(PlayerVoiceChat), fieldName) == null)
            {
                VoiceFxDisablerPlugin.LogReflectionWarning($"[VoiceFxDisabler] Field PlayerVoiceChat.{fieldName} not found, skipping.");
                return null;
            }
            return AccessTools.FieldRefAccess<PlayerVoiceChat, TField>(fieldName);
        }
        catch (Exception ex)
        {
            VoiceFxDisablerPlugin.LogReflectionWarning($"[VoiceFxDisabler] Failed to bind PlayerVoiceChat.{fieldName}: {ex.Message}");
            return null;
        }
    }
}

[HarmonyPatch]
internal static class VoiceFxDisablerPatches
{
    [HarmonyPatch(typeof(PlayerVoiceChat), nameof(PlayerVoiceChat.ToggleMixer))]
    [HarmonyPrefix]
    private static void ToggleMixerPrefix(bool _lobby, ref bool _distorted)
    {
        if (VoiceFxDisablerPlugin.DisableVoiceEffects)
            _distorted = false;
    }

    [HarmonyPatch(typeof(PlayerVoiceChat), nameof(PlayerVoiceChat.OverridePitch))]
    [HarmonyPrefix]
    private static bool OverridePitchPrefix()
    {
        return !VoiceFxDisablerPlugin.DisableVoiceEffects;
    }

    [HarmonyPatch(typeof(PlayerVoiceChat), nameof(PlayerVoiceChat.OverrideHearSelf))]
    [HarmonyPrefix]
    private static bool OverrideHearSelfPrefix()
    {
        return !VoiceFxDisablerPlugin.DisableVoiceEffects;
    }

    [HarmonyPatch(typeof(PlayerVoiceChat), nameof(PlayerVoiceChat.OverrideVoiceDistortion))]
    [HarmonyPrefix]
    private static bool OverrideVoiceDistortionPrefix()
    {
        return !VoiceFxDisablerPlugin.DisableVoiceEffects;
    }

    [HarmonyPatch(typeof(PlayerVoiceChat), nameof(PlayerVoiceChat.OverrideVolumeStutter))]
    [HarmonyPrefix]
    private static bool OverrideVolumeStutterPrefix()
    {
        return !VoiceFxDisablerPlugin.DisableVoiceEffects;
    }

    // ValuableMusicInstrument (harmonica, pan flute, mouth harp, ocarina) calls OverrideVolumeMute
    // every frame while the instrument is attached, which mutes the player's voice for other players.
    // Applied manually from VoiceFxDisablerPlugin.PatchOptionalVoiceMute (no attributes here, because
    // the method is missing from older reference assemblies and PatchAll would fail on it).
    internal static bool OverrideVolumeMutePrefix()
    {
        return !VoiceFxDisablerPlugin.DisableVoiceEffects;
    }
}

public class VoiceFxHudOverlay : MonoBehaviour
{
    private GUIStyle? _hudStyle;
    private Texture2D? _hudBg;

    private void Update()
    {
        if (VoiceFxDisablerPlugin.HudMessageTimer > 0f)
            VoiceFxDisablerPlugin.HudMessageTimer -= Time.unscaledDeltaTime;
    }

    private void OnGUI()
    {
        if (VoiceFxDisablerPlugin.HudMessageTimer <= 0f || string.IsNullOrEmpty(VoiceFxDisablerPlugin.HudMessage))
            return;

        if (_hudStyle == null)
        {
            _hudStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 16,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                normal = { textColor = Color.white }
            };

            _hudBg = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _hudBg.SetPixel(0, 0, new Color(0f, 0f, 0f, 0.65f));
            _hudBg.Apply();
            _hudBg.hideFlags = HideFlags.HideAndDontSave;
        }

        float alpha = Mathf.Clamp01(VoiceFxDisablerPlugin.HudMessageTimer / 0.5f);
        Color prevColor = GUI.color;

        GUI.color = new Color(1f, 1f, 1f, alpha);
        var rect = new Rect((Screen.width - 480f) * 0.5f, 20f, 480f, 32f);
        GUI.DrawTexture(rect, _hudBg!);

        _hudStyle!.normal.textColor = new Color(1f, 0.78f, 0.32f, alpha);
        GUI.Label(rect, VoiceFxDisablerPlugin.HudMessage, _hudStyle);

        GUI.color = prevColor;
    }

    private void OnDestroy()
    {
        if (_hudBg != null)
            Destroy(_hudBg);
    }
}
