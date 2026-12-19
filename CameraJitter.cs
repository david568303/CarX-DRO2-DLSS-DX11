using System;
using System.Reflection;
using BepInEx.Logging;
using RenderCore.Enums;

namespace CarX.DlssDx11;

/// <summary>
/// The camera's DLSS jitter branch scales the Halton offset by the render scale, so DLSS receives
/// less than one source pixel of coverage. The STP branch uses the same sequence at full amplitude.
/// The native upscaler reads the jitter from the camera data, so DLSS and the projection stay in sync.
/// </summary>
internal static class CameraJitter
{
    private static ManualLogSource logger;
    private static int dlssMode;
    private static int fullPixelMode;
    private static bool reported;
    private static bool failed;

    internal static string Install(Assembly renderCore, PatchSet patches, ManualLogSource log)
    {
        var check = new MemberCheck(renderCore);
        var camera = check.Type("RenderCore.RenderCamera");
        var mode = check.Type("RenderCore.Enums.JitterPhaseMode");
        var hasModes = check.EnumValue(mode, "Dlss", out var dlss) & check.EnumValue(mode, "Stp", out var stp);
        // 0.22 added a temporal upsampling flag after the multi-viewport flag. Both overloads share the first three parameters.
        var update = check.Method(camera, "UpdateCameraParameters", parameters =>
                parameters.Length is 4 or 5 && parameters[0].ParameterType == typeof(float) &&
                parameters[1].ParameterType == typeof(float) && parameters[2].ParameterType == mode,
            "RenderCamera.UpdateCameraParameters(float, float, JitterPhaseMode, ...)");
        if (check.Reason != null || !hasModes)
            return check.Reason;
        if (mode != typeof(JitterPhaseMode))
            return "the jitter mode type does not match the compiled reference";

        logger = log;
        dlssMode = dlss;
        fullPixelMode = stp;
        patches.Patch(update, prefix: MemberCheck.Patch(typeof(CameraJitter), nameof(UseFullPixelJitter)));
        log.LogInfo("Installed the DLSS camera jitter correction.");
        return null;
    }

    private static void UseFullPixelJitter(float __0, ref JitterPhaseMode __2)
    {
        if (failed)
            return;

        try
        {
            if ((int)__2 != dlssMode || !(__0 > 0f && __0 < 0.9999f))
                return;

            // On DirectX 11 the native FSR backend is unavailable, so the DLSS jitter mode means DLSS.
            __2 = (JitterPhaseMode)fullPixelMode;
            if (!reported)
            {
                reported = true;
                logger.LogInfo("Using full source-pixel camera jitter for DirectX 11 DLSS upscaling.");
            }
        }
        catch (Exception exception)
        {
            failed = true;
            logger.LogWarning($"Using the stock camera jitter after an error: {exception.Message}");
        }
    }
}
