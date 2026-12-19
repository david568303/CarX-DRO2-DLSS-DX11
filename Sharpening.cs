using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using RenderCore;
using RenderCore.PostProcessing;
using UnityEngine.Rendering;

namespace CarX.DlssDx11;

/// <summary>
/// The game records DLSS before post-processing and can finish the frame with its own RCAS pass.
/// That pass reads the RCAS switch and strength from the resolved upscaling options while the
/// post-processing graph is recorded. This feature sets both values for that recording only.
/// </summary>
internal static class Sharpening
{
    private static ConfigEntry<float> sharpness;
    private static ManualLogSource logger;
    private static int dlssBackend;
    private static bool failed;
    private static bool reported;
    private static bool reportedStock;
    private static bool reportedSkip;

    internal static string Install(Assembly renderCore, PatchSet patches, ConfigEntry<float> amount, ManualLogSource log)
    {
        var check = new MemberCheck(renderCore);
        var system = check.Type("RenderCore.PostProcessing.PostProcessSystem");
        var context = check.Type("RenderCore.RenderContext");
        var handler = check.Type("RenderCore.PostProcessing.GlobalUpscalerHandler");
        var settings = check.Type("RenderCore.PostProcessing.NativeUpscalerSettings");
        var backend = check.Type("RenderCore.PostProcessing.NativeUpscalerPlugin+Backend");
        var upscaling = check.Type("RenderCore.PostProcessing.UpscalingPass");
        var options = check.Type("RenderCore.PostProcessing.UpscalingOptions");
        var rcas = check.Type("RenderCore.PostProcessing.RcasPass");
        var hasDlss = check.EnumValue(backend, "Dlss", out var dlss);
        var record = check.Method(system, "RecordRenderGraph", parameters =>
                parameters.Length == 3 && parameters[0].ParameterType == context,
            "PostProcessSystem.RecordRenderGraph(RenderContext, TextureHandle, BlueNoise)");
        check.Property(system, "m_upscalingPass");
        check.Property(system, "m_rcasPass");
        check.Property(context, "globalUpscalerHandler");
        check.Property(handler, "nativeUpscalerSettings");
        foreach (var name in new[] { "enabled", "backend", "isBeforePostProcessing", "isTemporalSuperResolution", "renderScale" })
            check.Property(settings, name);
        check.Property(upscaling, "m_upscalingOptions");
        check.Property(options, "isRcasEnabled");
        check.Property(options, "fsrSharpness");
        check.Property(rcas, "m_material");
        check.Property(typeof(BoolParameter), "value", writable: true);
        check.Property(typeof(ClampedFloatParameter), "value", writable: true);
        if (check.Reason != null || !hasDlss)
            return check.Reason;
        if (system != typeof(PostProcessSystem) || context != typeof(RenderContext) ||
            PropertyType(options, "isRcasEnabled") != typeof(BoolParameterMod) ||
            PropertyType(options, "fsrSharpness") != typeof(ClampedFloatParameterMod))
            return "the RCAS members do not match the compiled references";

        sharpness = amount;
        logger = log;
        dlssBackend = dlss;
        patches.Patch(record,
            prefix: MemberCheck.Patch(typeof(Sharpening), nameof(BeforePostProcess)),
            finalizer: MemberCheck.Patch(typeof(Sharpening), nameof(AfterPostProcess)));
        log.LogInfo("Installed post-DLSS sharpening through the game's RCAS pass.");
        return null;
    }

    private static Type PropertyType(Type owner, string property) => AccessTools.Property(owner, property)?.PropertyType;

    private static void BeforePostProcess(PostProcessSystem __instance, RenderContext __0, out Override __state)
    {
        __state = null;
        if (failed)
            return;

        try
        {
            Apply(__instance, __0, ref __state);
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    private static void AfterPostProcess(Override __state)
    {
        if (__state == null)
            return;

        try
        {
            Restore(__state);
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    // Kept out of the patch bodies, so a member missing at JIT time is caught by their handlers.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Apply(PostProcessSystem system, RenderContext context, ref Override state)
    {
        var settings = context?.globalUpscalerHandler?.nativeUpscalerSettings;
        if (settings == null || !settings.enabled || (int)settings.backend != dlssBackend ||
            !settings.isBeforePostProcessing || settings.isTemporalSuperResolution || !(settings.renderScale < 0.9999f))
            return;

        var options = system?.m_upscalingPass?.m_upscalingOptions;
        var enabled = options?.isRcasEnabled;
        var strength = options?.fsrSharpness;
        if (enabled == null || strength == null || system.m_rcasPass?.m_material == null)
        {
            Skip("the game's RCAS pass or options are unavailable");
            return;
        }

        var stockEnabled = enabled.value;
        var stockStrength = strength.value;
        var amount = sharpness.Value;
        if (!float.IsFinite(amount) || amount <= 0f)
        {
            if (!reportedStock)
            {
                reportedStock = true;
                logger.LogInfo($"Sharpness is 0, so the game's RCAS setting applies: {Describe(stockEnabled, stockStrength)}.");
            }
            return;
        }

        // Publish the stock values before changing them, so the finalizer can always restore them.
        state = new Override(enabled, stockEnabled, strength, stockStrength);
        enabled.value = true;
        strength.value = Math.Min(amount, 1f);
        if (!reported)
        {
            reported = true;
            logger.LogInfo($"Applying the game's RCAS after DLSS at {strength.value:0.###} in place of its own setting " +
                $"({Describe(stockEnabled, stockStrength)}), at {settings.renderScale:0.###} render scale.");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Restore(Override state)
    {
        state.Enabled.value = state.StockEnabled;
        state.Strength.value = state.StockStrength;
    }

    private static string Describe(bool enabled, float strength) =>
        enabled ? $"on at {strength:0.###}" : "off";

    private static void Skip(string reason)
    {
        if (reportedSkip)
            return;

        reportedSkip = true;
        logger.LogInfo($"Not sharpening this frame because {reason}.");
    }

    private static void Fail(Exception exception)
    {
        if (failed)
            return;

        failed = true;
        logger.LogWarning($"Disabled post-DLSS sharpening after an error. The game's RCAS setting applies: {exception}");
    }

    private sealed class Override
    {
        internal Override(BoolParameterMod enabled, bool stockEnabled, ClampedFloatParameterMod strength, float stockStrength)
        {
            Enabled = enabled;
            StockEnabled = stockEnabled;
            Strength = strength;
            StockStrength = stockStrength;
        }

        internal readonly BoolParameterMod Enabled;
        internal readonly bool StockEnabled;
        internal readonly ClampedFloatParameterMod Strength;
        internal readonly float StockStrength;
    }
}
