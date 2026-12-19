using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using RenderCore.API;
using UnityEngine;
using UnityEngine.Rendering;

namespace CarX.DlssDx11;

[BepInPlugin(Id, "CarX DRO2 DLSS on DirectX 11", Version)]
public sealed class Plugin : BasePlugin
{
    internal const string Version = "1.2.0";
    private const string Id = "carx.dlss.dx11";

    public override void Load()
    {
        try
        {
            LoadFeatures();
        }
        catch (Exception exception)
        {
            Log.LogWarning($"The plugin is inactive after an unexpected startup error: {exception}");
        }
    }

    private void LoadFeatures()
    {
        const int nvidiaVendorId = 0x10DE;
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
            SystemInfo.graphicsDeviceVendorID != nvidiaVendorId)
            return;

        var sharpness = Config.Bind("DLSS", "Sharpness", 0.35f, new ConfigDescription(
            "RCAS sharpening after DLSS in upscaled modes. Use 0 to leave sharpening to the game and 1 for maximum strength.",
            new AcceptableValueRange<float>(0f, 1f)));

        // Identify the render pipeline before installing any patch.
        var renderCore = typeof(RenderCoreAPI).Assembly;
        if (renderCore.GetType("RenderCore.DlssPass") != null)
        {
            Log.LogWarning("This game build uses the older RenderCore DLSS pass. Use version 1.1.0 of this plugin with it.");
            return;
        }

        if (renderCore.GetType("RenderCore.PostProcessing.NativeUpscalerSettings") == null)
        {
            Log.LogWarning("This game build has no supported DLSS upscaler. The plugin is inactive.");
            return;
        }

        Log.LogInfo("The game offers DLSS on DirectX 11 itself and runs it before post-processing, " +
            "so motion blur already follows DLSS.");
        var harmony = new Harmony(Id);
        PatchSet.Install("DLSS camera jitter correction", harmony, Log,
            patches => CameraJitter.Install(renderCore, patches, Log));
        PatchSet.Install("post-DLSS sharpening", harmony, Log,
            patches => Sharpening.Install(renderCore, patches, sharpness, Log));
    }
}

/// <summary>
/// Installs the patches of one feature. A feature keeps either all of its patches or none of them.
/// </summary>
internal sealed class PatchSet
{
    private readonly Harmony harmony;
    private readonly List<(MethodBase Target, MethodInfo Patch)> applied = new();

    private PatchSet(Harmony harmony) => this.harmony = harmony;

    internal static void Install(string feature, Harmony harmony, ManualLogSource log, Func<PatchSet, string> install)
    {
        var patches = new PatchSet(harmony);
        try
        {
            // The installer returns a reason when this game build lacks something the feature needs.
            var unavailable = install(patches);
            if (unavailable == null)
                return;

            patches.Rollback();
            log.LogInfo($"Skipping the {feature} because {unavailable}.");
        }
        catch (Exception exception)
        {
            patches.Rollback();
            log.LogWarning($"Skipping the {feature} because it could not be installed: {exception.Message}");
        }
    }

    internal void Patch(MethodBase target, MethodInfo prefix = null, MethodInfo finalizer = null)
    {
        if (target == null || (prefix == null && finalizer == null))
            throw new ArgumentException("A patch needs a target and a patch method.");

        // Record the patch before applying it so a partial failure is still rolled back.
        if (prefix != null) applied.Add((target, prefix));
        if (finalizer != null) applied.Add((target, finalizer));
        harmony.Patch(target,
            prefix: prefix == null ? null : new HarmonyMethod(prefix),
            finalizer: finalizer == null ? null : new HarmonyMethod(finalizer));
    }

    private void Rollback()
    {
        foreach (var (target, patch) in applied)
        {
            try
            {
                harmony.Unpatch(target, patch);
            }
            catch
            {
                // Continue removing the remaining patches.
            }
        }

        applied.Clear();
    }
}

/// <summary>
/// Checks game members by name, so a missing member is reported instead of failing at JIT time.
/// </summary>
internal sealed class MemberCheck
{
    private readonly Assembly assembly;
    private readonly List<string> missing = new();

    internal MemberCheck(Assembly assembly) => this.assembly = assembly;

    internal string Reason => missing.Count == 0 ? null :
        "this game build lacks " + string.Join(", ", missing);

    internal Type Type(string name)
    {
        var type = assembly.GetType(name);
        if (type == null) missing.Add(name);
        return type;
    }

    internal void Property(Type type, string name, bool writable = false)
    {
        if (type == null) return;
        var property = AccessTools.Property(type, name);
        if (property?.GetMethod == null || (writable && property.SetMethod == null))
            missing.Add($"{type.Name}.{name}");
    }

    internal bool EnumValue(Type type, string name, out int value)
    {
        value = 0;
        if (type == null) return false;
        if (type.IsEnum && Enum.IsDefined(type, name))
        {
            value = Convert.ToInt32(Enum.Parse(type, name));
            return true;
        }

        missing.Add($"{type.Name}.{name}");
        return false;
    }

    internal MethodInfo Method(Type type, string name, Func<ParameterInfo[], bool> matches, string description)
    {
        if (type == null) return null;
        foreach (var method in type.GetMethods(AccessTools.allDeclared))
        {
            if (method.Name != name) continue;
            try
            {
                if (matches(method.GetParameters()))
                    return method;
            }
            catch
            {
                // A parameter type of another overload could not be loaded.
            }
        }

        missing.Add(description);
        return null;
    }

    internal static MethodInfo Patch(Type owner, string name) =>
        AccessTools.DeclaredMethod(owner, name) ?? throw new MissingMethodException(owner.Name, name);
}
