# Third-Party Notices & Attributions

NaToon builds on top of open-source community ecosystems and published real-time rendering research. We gratefully acknowledge the following projects and authors:

---

## 1. Open-Source Projects & Headers

### lilToon
- **Author**: lilxyzw
- **License**: MIT License
- **Repository**: https://github.com/lilxyzw/lilToon
- **Usage**: NaToon is implemented as an extension built on lilToon's official custom shader framework (`.lilcontainer` / `.lilblock` / `lilToonInspector`). Stock `lilToon` files are never modified and remain an independent prerequisite installed by the user.

### VRC Light Volumes
- **Author**: REDSIM
- **License**: MIT License (full license text included in `Assets/NaToon/Shader/VRC Light Volumes/LICENSE.md`)
- **Repository**: https://github.com/REDSIM/VRCLightVolumes
- **Usage**: NaToon bundles `LightVolumes.cginc` and `LightVolumesBuildConfig.cginc` under `Assets/NaToon/Shader/VRC Light Volumes/` to provide native per-pixel 3D Light Volume GI and virtual punctual light support in VRChat worlds.

### LTCGI
- **Author**: `_pi_` (`@pimaker`) — with original Linearly Transformed Cosines math adapted from Eric Heitz, Jonathan Dupuy, Stephen Hill, and David Neubelt (SIGGRAPH 2016 / 2017)
- **License**: MIT License & BSD-3 attribution notice (full license text included in `Assets/NaToon/Shader/LTCGI/LICENSE.md`)
- **Repository**: https://github.com/PiMaker/ltcgi
- **Usage**: NaToon bundles the MIT shader include subset (`LTCGI*.cginc`) under `Assets/NaToon/Shader/LTCGI/` in `LTCGI_AVATAR_MODE` so avatars react natively to real-time LTCGI area lights and video screens in VRChat worlds with zero extra dependencies.

---

## 2. Referenced Rendering Papers & Techniques

NaToon's original HLSL modules draw inspiration from the following published graphics techniques:

- **Back-Lit Subsurface Translucency** (`na_multilight.hlsl`):
  Colin Barré-Brisebois & Marc Bouchard, *"Approximating Translucency for a Fast, Cheap and Convincing Subsurface Scattering Look"*, GDC 2011.
- **View-Dependent 2D Stylized Shading / Backlight Atmosphere** (`na_fusion_ramp.hlsl`):
  Pascal Barla, Joëlle Thollot, Lee Markosian, *"X-Toon: An Extended Toon Shader"*, NPAR 2006.
- **Production Microfacet Sheen BRDF** (`na_stockings.hlsl`):
  Alejandro Conty Estevez & Christopher Kulla, *"Production Friendly Microfacet Sheen BRDF"*, SIGGRAPH 2017.
- **Anisotropic Hair Shading** (`na_hair_specular.hlsl`):
  James T. Kajiya & Timothy L. Kay, *"Rendering Fur with Three Dimensional Textures"*, SIGGRAPH 1989.
- **Percentage-Closer Soft Shadows (PCSS)** (`na_soft_shadow.hlsl`):
  Randima Fernando, *"Percentage-Closer Soft Shadows"*, NVIDIA Corporation, 2005.
- **Interleaved Gradient Noise (IGN)** (`na_soft_shadow.hlsl`):
  Jorge Jimenez, *"Next Generation Post Processing in Call of Duty: Advanced Warfare"*, SIGGRAPH 2014.
- **GT (Gran Turismo) Tonemapping Curve** (`na_fusion_ramp.hlsl` & `na_multilight.hlsl`):
  Hajime Uchimura, *"HDR Theory and Practice"*, CEDEC 2017.
