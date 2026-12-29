using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

[BepInPlugin("soymonster.flightofnova.radiancecompatibility", "Radiance Compatibility", "1.4.0")]
[BepInDependency("soymonster.flightofnova.cockpitvr")]
public sealed class RadianceCompatibility : BaseUnityPlugin
{
    static RadianceCompatibility instance;
    Harmony harmony;
    static object radiancePlugin;
    static Type sgtLightType;
    static bool reportedLightExposure;
    static int lastMeterFrame = -1;
    void Start()
    {
        instance = this;
        // Discover the optional integration by type, without embedding a
        // previous author's personal identifier in the distributed binary.
        var info = Chainloader.PluginInfos.Values.FirstOrDefault(p => p.Instance != null &&
            p.Instance.GetType().FullName == "Radiance.RadiancePlugin");
        if (info == null) { Logger.LogInfo("Radiance not installed; optional integration inactive."); return; }
        var plugin = info.Instance;
        radiancePlugin = plugin;
        var assembly = plugin.GetType().Assembly;
        var sky = assembly.GetType("Radiance.SkyLighting", true);
        var main = assembly.GetType("Radiance.RadiancePlugin", true);
        harmony = new Harmony("soymonster.flightofnova.radiancecompatibility");
        harmony.Patch(AccessTools.Method(sky, "FindTargets"), postfix: new HarmonyMethod(typeof(RadianceCompatibility), nameof(ResolveSkySetters)));
        harmony.Patch(AccessTools.Method(main, "SetUpPatches"), postfix: new HarmonyMethod(typeof(RadianceCompatibility), nameof(EnsureStarWriters)));
        harmony.Patch(FindMeterMethod(main), prefix: new HarmonyMethod(typeof(RadianceCompatibility), nameof(OncePerFrameMeter)));
        harmony.Patch(AccessTools.Method(main, "ResolveCamera"), prefix: new HarmonyMethod(typeof(RadianceCompatibility), nameof(HeadsetViewCamera)));
        harmony.Patch(AccessTools.Method(sky, "Apply"), prefix: new HarmonyMethod(typeof(RadianceCompatibility), nameof(ApplySkyAtUpload)));
        harmony.Patch(AccessTools.Method(sky, "Restore"), prefix: new HarmonyMethod(typeof(RadianceCompatibility), nameof(RestoreSkyUpload)));
        Camera.onPreCull += RefreshSkyForCamera;
        Logger.LogInfo("Installed setter-aware sky resolution, pre-exposure sunlight hooks, headset view-direction model and left-eye metering through " + FindMeterMethod(main).Name + ". Original Radiance binary/settings preserved.");
    }

    // Scan what the game actually calls, then look inside the setter for its
    // backing field. Handles obfuscated setter names without guessing them.
    public static void ResolveSkySetters(object __instance, Type sunType)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var skyField = (FieldInfo)AccessTools.Field(__instance.GetType(), "_skyField").GetValue(__instance);
        if (skyField == null) return;
        foreach (var method in sunType.GetMethods(flags | BindingFlags.DeclaredOnly))
        {
            if (method.GetMethodBody() == null || method.ContainsGenericParameters) continue;
            string channel = null;
            foreach (var instruction in PatchProcessor.ReadMethodBody(method))
            {
                var field = instruction.Value as FieldInfo;
                if (field != null && field.DeclaringType == sunType)
                {
                    if (field.Name == "skyBrightnessOverSun01") channel = "_brightness";
                    if (field.Name == "skyExposureOverSun01") channel = "_exposure";
                }
                var called = instruction.Value as MethodInfo;
                if (channel == null || called == null || called.DeclaringType != skyField.FieldType || called.ReturnType != typeof(void)) continue;
                var parameters = called.GetParameters();
                if (parameters.Length != 1 || parameters[0].ParameterType != typeof(float) || called.GetMethodBody() == null) continue;
                var writes = PatchProcessor.ReadMethodBody(called)
                    .Where(i => i.Key == OpCodes.Stfld)
                    .Select(i => i.Value as FieldInfo)
                    .Where(f => f != null && f.DeclaringType == skyField.FieldType && f.FieldType == typeof(float)).Distinct().ToArray();
                if (writes.Length != 1) continue;
                var target = AccessTools.Field(__instance.GetType(), channel);
                if (target.GetValue(__instance) == null)
                {
                    target.SetValue(__instance, writes[0]);
                    instance?.Logger.LogInfo("Sky curve resolved via setter " + called.Name + " -> " + skyField.FieldType.Name + "." + writes[0].Name + " (" + channel + ")");
                }
                channel = null;
            }
        }
    }

    sealed class SkyUpload
    {
        public object Sky;
        public FieldInfo Brightness, Exposure, Model;
        public int BrightnessId, ExposureId;
        public Action<MaterialPropertyBlock, Camera> Build;
        public float BrightnessScale = 1f;
        public float Scale = 1f;
        public bool AlsoExposure;
        public bool Active;
        public MaterialPropertyBlock Block = new MaterialPropertyBlock();
        public Renderer Renderer;
    }
    static readonly Dictionary<object, SkyUpload> uploads = new Dictionary<object, SkyUpload>();

    // Identify shader IDs by the actual data flow: static shader ID, source
    // brightness/exposure field, MaterialPropertyBlock.SetFloat. No obfuscated
    // names or encrypted shader property strings are assumed.
    public static MethodInfo FindSkyUpload(Type skyType, FieldInfo brightness, FieldInfo exposure,
        out FieldInfo brightnessId, out FieldInfo exposureId)
    {
        brightnessId = exposureId = null;
        foreach (var method in skyType.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            var args = method.GetParameters();
            if (method.ReturnType != typeof(void) || args.Length != 2 ||
                args[0].ParameterType != typeof(MaterialPropertyBlock) || args[1].ParameterType != typeof(Camera) || method.GetMethodBody() == null) continue;
            FieldInfo id = null, source = null, brightId = null, expId = null;
            foreach (var instruction in PatchProcessor.ReadMethodBody(method))
            {
                var field = instruction.Value as FieldInfo;
                if (instruction.Key == OpCodes.Ldsfld && field != null && field.FieldType == typeof(int)) { id = field; source = null; }
                if (instruction.Key == OpCodes.Ldfld && (field == brightness || field == exposure)) source = field;
                var call = instruction.Value as MethodInfo;
                if (call != null && call.DeclaringType == typeof(MaterialPropertyBlock) && call.Name == "SetFloat")
                {
                    if (source == brightness) brightId = id;
                    if (source == exposure) expId = id;
                    id = source = null;
                }
            }
            if (brightId != null && expId != null)
            { brightnessId = brightId; exposureId = expId; return method; }
        }
        return null;
    }

    static object GetSky(object helper, object binding)
    {
        if (binding == null) return null;
        var source = AccessTools.Field(binding.GetType(), "SunSource")?.GetValue(binding)
            ?? AccessTools.Property(binding.GetType(), "SunSource")?.GetValue(binding, null);
        var field = AccessTools.Field(helper.GetType(), "_skyField").GetValue(helper) as FieldInfo;
        return source == null || field == null ? null : field.GetValue(source);
    }

    static bool ApplySkyAtUpload(object __instance, object __0, float __1, bool __2)
    {
        var sky = GetSky(__instance, __0);
        if (sky == null) return true;
        SkyUpload state;
        if (!uploads.TryGetValue(sky, out state))
        {
            var type = __instance.GetType();
            var brightness = AccessTools.Field(type, "_brightness").GetValue(__instance) as FieldInfo;
            var exposure = AccessTools.Field(type, "_exposure").GetValue(__instance) as FieldInfo;
            if (brightness == null || exposure == null) return true;
            FieldInfo brightnessId, exposureId;
            var build = FindSkyUpload(sky.GetType(), brightness, exposure, out brightnessId, out exposureId);
            var model = sky.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .SingleOrDefault(f => f.FieldType.Name == "SgtSkyModel");
            if (build == null || model == null) return true;
            state = new SkyUpload { Sky = sky, Brightness = brightness, Exposure = exposure,
                BrightnessId = (int)brightnessId.GetValue(null), ExposureId = (int)exposureId.GetValue(null), Model = model };
            if (Harmony.GetPatchInfo(build)?.Owners.Contains("soymonster.flightofnova.radiancecompatibility") != true)
                instance.harmony.Patch(build, postfix: new HarmonyMethod(typeof(RadianceCompatibility), nameof(ScaleSkyUpload)));
            state.Build = (Action<MaterialPropertyBlock, Camera>)Delegate.CreateDelegate(
                typeof(Action<MaterialPropertyBlock, Camera>), sky, build);
            uploads.Add(sky, state);
            instance.Logger.LogInfo("SGT atmosphere exposure now applied at shader upload: " + build.Name +
                "; camera parameters refreshed per render. Stock curve fields remain unscaled.");
        }
        state.Scale = float.IsNaN(__1) || float.IsInfinity(__1) ? 1f : Mathf.Max(0f, __1);
        state.AlsoExposure = __2;
        state.Active = true;
        // All cameras for this frame share the same sunlight and exposure.
        float renderScale;
        bool exposed = HasExposedStar(state, out renderScale);
        state.BrightnessScale = SkyBrightnessScale(state.Scale, renderScale, exposed);
        // Keep Radiance's diagnostic panel current without changing game-owned fields.
        float stock = (float)state.Brightness.GetValue(sky);
        AccessTools.Field(__instance.GetType(), "_stockBrightness").SetValue(__instance, stock);
        AccessTools.Field(__instance.GetType(), "_stockExposure").SetValue(__instance, (float)state.Exposure.GetValue(sky));
        AccessTools.Field(__instance.GetType(), "<LiveBrightness>k__BackingField")?.SetValue(__instance, stock * state.BrightnessScale);
        return false;
    }

    public static float SkyBrightnessScale(float requested, float lightExposure, bool exposedLight)
    {
        // SGT multiplies brightness by Light.intensity. Radiance has already
        // pre-exposed that intensity; only the independent atmosphere trim
        // remains to be applied to brightness.
        return exposedLight && lightExposure > 0f ? requested / lightExposure : requested;
    }

    static bool HasExposedStar(SkyUpload state, out float renderScale)
    {
        renderScale = 1f;
        if (radiancePlugin == null) return false;
        var type = radiancePlugin.GetType();
        var pre = (ConfigEntry<bool>)AccessTools.Field(type, "_preExposure").GetValue(radiancePlugin);
        var auto = (ConfigEntry<bool>)AccessTools.Field(type, "_autoExposure").GetValue(radiancePlugin);
        if (!pre.Value || !auto.Value) return false;
        var binding = AccessTools.Field(type, "_binding").GetValue(radiancePlugin);
        if (binding == null) return false;
        var light = AccessTools.Field(binding.GetType(), "StarLight").GetValue(binding) as Light;
        if (light == null || !light.enabled) return false;
        if (sgtLightType == null) sgtLightType = state.Sky.GetType().Assembly.GetType("SpaceGraphicsToolkit.LightAndShadow.SgtLight", true);
        var sgt = light.GetComponent(sgtLightType) as Behaviour;
        var sky = state.Sky as Component;
        if (sgt == null || !sgt.isActiveAndEnabled || sky == null ||
            (light.cullingMask & (1 << sky.gameObject.layer)) == 0 ||
            !(bool)AccessTools.Field(sgtLightType, "useLightIntensity").GetValue(sgt)) return false;
        renderScale = (float)AccessTools.Field(type, "_renderScale").GetValue(radiancePlugin);
        if (!reportedLightExposure)
        {
            reportedLightExposure = true;
            instance.Logger.LogInfo("PlanetForge SGT sky uses Radiance-pre-exposed star '" + light.name +
                "'; removing duplicate brightness pre-exposure. Atmosphere trim retained.");
        }
        return true;
    }

    static void ScaleSkyUpload(object __instance, MaterialPropertyBlock __0)
    {
        SkyUpload state;
        if (!uploads.TryGetValue(__instance, out state)) return;
        if (!state.Active) return;
        // The builder has just populated this block with unscaled values.
        __0.SetFloat(state.BrightnessId, __0.GetFloat(state.BrightnessId) * state.BrightnessScale);
        if (state.AlsoExposure)
            __0.SetFloat(state.ExposureId, __0.GetFloat(state.ExposureId) * state.Scale);
    }

    static void RefreshSkyForCamera(Camera camera)
    {
        foreach (var state in uploads.Values)
        {
            if (!state.Active) continue;
            var component = state.Sky as Component;
            if (component == null || !component.gameObject.activeInHierarchy) continue;
            if (state.Renderer == null)
            {
                var model = state.Model.GetValue(state.Sky) as Component;
                if (model != null) state.Renderer = model.GetComponent<Renderer>();
            }
            var renderer = state.Renderer;
            if (renderer == null || !renderer.enabled || (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) continue;
            renderer.GetPropertyBlock(state.Block);
            state.Build(state.Block, camera);
            renderer.SetPropertyBlock(state.Block);
        }
    }

    static void RestoreBlock(SkyUpload state)
    {
        if (!state.Active || state.Renderer == null || (state.Sky as Component) == null) return;
        state.Renderer.GetPropertyBlock(state.Block);
        state.Block.SetFloat(state.BrightnessId, (float)state.Brightness.GetValue(state.Sky));
        state.Block.SetFloat(state.ExposureId, (float)state.Exposure.GetValue(state.Sky));
        state.Renderer.SetPropertyBlock(state.Block);
    }

    static bool RestoreSkyUpload(object __instance, object __0)
    {
        var sky = GetSky(__instance, __0);
        SkyUpload state;
        if (sky == null || !uploads.TryGetValue(sky, out state)) return true;
        RestoreBlock(state);
        state.Scale = 1f;
        state.Active = false;
        state.AlsoExposure = false;
        return false; // game-owned fields already contain the current stock values
    }

    static void EnsureStarWriters(object __instance)
    {
        var type = __instance.GetType();
        var preExpose = (ConfigEntry<bool>)AccessTools.Field(type, "_preExposure").GetValue(__instance);
        var auto = (ConfigEntry<bool>)AccessTools.Field(type, "_autoExposure").GetValue(__instance);
        bool patched = (bool)AccessTools.Field(type, "_starPatched").GetValue(__instance);
        var existingHarmony = AccessTools.Field(type, "_harmony").GetValue(__instance);
        if (preExpose.Value && auto.Value && !patched && existingHarmony != null)
        {
            AccessTools.Method(type, "PatchStarWriters").Invoke(__instance, null);
            instance.Logger.LogInfo("Sunlight writers enabled for pre-exposure even when custom irradiance and eclipse are disabled.");
        }
    }

    public static MethodInfo FindMeterMethod(Type main)
    {
        var method = AccessTools.Method(main, "Meter", new[] { typeof(RenderTexture) });
        if (method == null) throw new MissingMethodException(main.FullName, "Meter(RenderTexture)");
        return method;
    }

    public static bool ShouldMeter(bool headsetActive, int eye, int frame, int previousFrame)
    {
        return (!headsetActive || eye == 0) && frame != previousFrame;
    }

    static bool OncePerFrameMeter()
    {
        // Camera.Render adds two grader passes in VR. Metering is specified
        // in frames, so those passes must not advance its interval again.
        if (!ShouldMeter(CockpitVR.HeadsetMeteringActive, CockpitVR.RenderingEye, Time.frameCount, lastMeterFrame)) return false;
        lastMeterFrame = Time.frameCount;
        return true;
    }

    static bool HeadsetViewCamera(ref Camera __result)
    {
        Camera camera = CockpitVR.HeadsetCamera;
        if (camera == null) return true;
        __result = camera;
        return false;
    }

    void OnDestroy()
    {
        Camera.onPreCull -= RefreshSkyForCamera;
        foreach (var state in uploads.Values) RestoreBlock(state);
        uploads.Clear();
        harmony?.UnpatchSelf(); instance = null;
    }
}
