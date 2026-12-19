# DX11 DLSS

A BepInEx plugin for NVIDIA DLSS on DirectX 11 in CarX Drift Racing Online 2. It corrects the camera jitter that DLSS receives and adds optional RCAS sharpening after DLSS.

## Install

1. Install the [CarX BepInEx 6 IL2CPP runtime](https://github.com/david568303/CarX-Modding/releases/latest) and launch the game once.
2. Extract the [mod release ZIP](https://github.com/david568303/CarX-DRO2-DLSS-DX11/releases/latest) into the CarX Drift Racing Online 2 folder. The plugin goes in `BepInEx/plugins/dlss-on-dx11/`.
3. Launch the game with DirectX 11.
4. Open **Settings → Graphics** and choose **DLSS Super Resolution** under **Resolution Scaling**. Select your preferred DLSS mode, including DLAA.

The plugin requires Windows, an NVIDIA RTX GPU, and the Steam game.

The optional `Sharpness` setting is in `BepInEx/config/carx.dlss.dx11.cfg`. It defaults to `0.35`. Use `0` to leave sharpening to the game.

## Game versions

| Game version | Plugin version |
| --- | --- |
| 0.22.0 Alpha and later builds with the RenderCore native upscaler | 1.2.0 |
| 0.21.x Alpha with the older RenderCore DLSS pass | 1.1.0 |

Version 1.2.0 detects the render pipeline at startup. On a build that it does not support, it writes one line to the BepInEx log and installs no patches.

## Changes

### 1.2.0

Game version 0.22.0 replaced its DLSS pass with a native upscaler. The game now offers DLSS on DirectX 11 by itself, and it runs DLSS before post-processing, so motion blur already follows DLSS. The plugin changes for this version are listed below.

- The DLSS unlock and the post-DLSS motion blur features are removed because the game now provides both.
- The camera jitter correction supports the new camera update method. The game still scales DLSS jitter by the render scale.
- Sharpening uses the game's own RCAS pass after DLSS. The `Sharpness` setting sets its strength in upscaled modes. DLAA is not sharpened.
- Each feature checks the game members that it needs before it installs any patch. A feature that cannot be installed removes its patches. Each patch handles its own errors and falls back to the game's behavior.

### 1.1.0

This version enabled DLSS on DirectX 11, corrected the camera jitter, added sharpening, and moved motion blur after DLSS. It was tested in Test Drive on 0.21.4 Alpha.

## Build

Use a .NET SDK that can target .NET 6. Run CarX with BepInEx once so it generates its interop assemblies, then build from the repository root.

```powershell
dotnet build CarXDlssDx11.csproj -c Release '-p:CarXGameDirectory=C:\path\to\CarX Drift Racing Online 2'
```

## License

The original plugin source is [MIT licensed](LICENSE). The [third-party notices](THIRD-PARTY-NOTICES.md) identify the runtime references. Releases include a combined license notice beside the plugin. The source and release contain only the original plugin and its documentation and notices.
