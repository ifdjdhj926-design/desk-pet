// DeskPet/AnimeToon_ZZZ - independent ZZZ-only toon shader (v22.9 next-gen upgrade).
// Unity 6000.0.8f1 / URP 17.0.3. Passes: ForwardLit, ShadowCaster, Outline, EyeThroughHair.
// Single UnityPerMaterial CBUFFER (SRP Batcher). 9 sampled samplers (budget <= 16), 11 texture slots.
// v22.9 features: dual-layer head-frame Kajiya-Kay hair angel ring (black/blonde/brown/white adaptive),
// native M/A partitioned stylized GGX x Ramp specular + BaseColor-multiplied mask-gated MatCap,
// skin terminator warmth, adaptive HSV BaseColor outline, URP Stencil Eye-Through-Hair (Zero One alpha-safe).
Shader "DeskPet/AnimeToon_ZZZ"
{
    Properties
    {
        // ---- Textures (11 declared; 9 sampled; _EyeColorMap/_TransitionTex reserved) ----
        _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1,1,1,1)
        _BumpMap ("Normal (RG) + Region Bias (B)", 2D) = "bump" {}
        _MaskMap ("Legacy RMO Mask", 2D) = "white" {}
        _RegionMap ("Region Map (R = region id)", 2D) = "black" {}
        _MatcapTex ("Matcap", 2D) = "black" {}
        _MatcapMask ("Matcap Mask (B)", 2D) = "white" {}
        _BlendTex ("Face SDF (R = area, A = mask)", 2D) = "white" {}
        _HairSpecTex ("Hair Spec Map", 2D) = "black" {}
        _DetailMask ("Detail Mask (legacy stocking leg mask)", 2D) = "white" {}
        _EyeColorMap ("Eye Color Map (reserved)", 2D) = "white" {}
        _TransitionTex ("Transition Map (reserved)", 2D) = "white" {}

        // ---- Render state ----
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendAlpha ("Dst Blend Alpha", Float) = 10
        // v22.9 Stencil & Eye-Through-Hair (default 0 = OFF; Hair sets Ref=16/Pass=2, Eyebrow/Eye sets _EyeThroughAlpha>0)
        _ZzzStencilRef ("ZZZ Stencil Ref (16=Hair)", Float) = 0
        _ZzzStencilPass ("ZZZ Stencil Pass (0=Keep, 2=Replace)", Float) = 0
        _EyeThroughAlpha ("Eye-Through-Hair Opacity", Range(0, 1)) = 0
        _EyeThroughDesat ("Eye-Through-Hair Sclera Suppress", Range(0, 1)) = 0.65

        // ---- Toon core ----
        _ShadowColor ("Shadow Color", Color) = (0.76, 0.72, 0.78, 1)
        _ShadowThreshold ("Shadow Threshold", Range(0, 1)) = 0.48
        _ShadowSmooth ("Shadow Smoothness", Range(0.001, 0.2)) = 0.04
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _NormalStrength ("Normal Strength", Range(0, 1)) = 0
        _RampStrength ("Ramp Strength (region palette)", Range(0, 1)) = 0
        _RampIndiStrength ("Ramp Indirect Strength (legacy, unused)", Range(0, 1)) = 0
        _RampMode ("Ramp Mode (legacy; ZZZ always palette)", Float) = 0
        _RegionBias ("Region Normal B Bias Weight", Range(0, 1)) = 0
        _RegionSmoothness ("Region 0 Smoothness", Range(0.001, 0.25)) = 0.05
        _RegionSmoothness1 ("Region 1 Smoothness", Range(0.001, 0.25)) = 0.05
        _RegionSmoothness2 ("Region 2 Smoothness", Range(0.001, 0.25)) = 0.05
        _RegionSmoothness3 ("Region 3 Smoothness", Range(0.001, 0.25)) = 0.05
        _RegionSmoothness4 ("Region 4 Smoothness", Range(0.001, 0.25)) = 0.05
        _ShadowColor0 ("Region Shadow 0", Color) = (1,1,1,1)
        _ShadowColor1 ("Region Shadow 1", Color) = (1,1,1,1)
        _ShadowColor2 ("Region Shadow 2", Color) = (1,1,1,1)
        _ShadowColor3 ("Region Shadow 3", Color) = (1,1,1,1)
        _ShadowColor4 ("Region Shadow 4", Color) = (1,1,1,1)
        _ShallowColor0 ("Region Shallow 0", Color) = (1,1,1,1)
        _ShallowColor1 ("Region Shallow 1", Color) = (1,1,1,1)
        _ShallowColor2 ("Region Shallow 2", Color) = (1,1,1,1)
        _ShallowColor3 ("Region Shallow 3", Color) = (1,1,1,1)
        _ShallowColor4 ("Region Shallow 4", Color) = (1,1,1,1)
        _PaletteDecodeSrgb ("Palette sRGB Decode (legacy)", Range(0, 1)) = 0
        _RegionPaletteLinear ("Region Palette Is Linear", Range(0, 1)) = 0
        _RegionSpecTint ("Region Spec Tint", Range(0, 1)) = 0
        _RegionRimTint ("Region Rim Tint", Range(0, 1)) = 0
        _OutlineColor0 ("Region Outline 0 (alpha>0 = authored)", Color) = (0,0,0,0)
        _OutlineColor1 ("Region Outline 1", Color) = (0,0,0,0)
        _OutlineColor2 ("Region Outline 2", Color) = (0,0,0,0)
        _OutlineColor3 ("Region Outline 3", Color) = (0,0,0,0)
        _OutlineColor4 ("Region Outline 4", Color) = (0,0,0,0)
        _SpecColor0 ("Region Spec 0", Color) = (0,0,0,0)
        _SpecColor1 ("Region Spec 1", Color) = (0,0,0,0)
        _SpecColor2 ("Region Spec 2", Color) = (0,0,0,0)
        _SpecColor3 ("Region Spec 3", Color) = (0,0,0,0)
        _SpecColor4 ("Region Spec 4", Color) = (0,0,0,0)
        _MatcapColor0 ("Region Matcap Tint 0", Color) = (1,1,1,1)
        _MatcapColor1 ("Region Matcap Tint 1", Color) = (1,1,1,1)
        _MatcapColor2 ("Region Matcap Tint 2", Color) = (1,1,1,1)
        _MatcapColor3 ("Region Matcap Tint 3", Color) = (1,1,1,1)
        _MatcapColor4 ("Region Matcap Tint 4", Color) = (1,1,1,1)
        _MatcapColor ("Matcap Tint (no palette)", Color) = (1,1,1,1)
        _SkinMatId ("Skin Material Id (semantic)", Float) = 0
        _HairMatId ("Hair Material Id (semantic)", Float) = 0

        // ---- Specular / RMO / rim ----
        _SpecStrength ("Specular Strength", Range(0, 3)) = 1.0
        _MaskStrength ("RMO Strength", Range(0, 1)) = 0
        _EnvReflStrength ("Studio IBL Reflection Strength", Range(0, 2)) = 0.85
        _RimStrength ("Rim Light Strength", Range(0, 1)) = 0
        _RimPower ("Rim Light Power", Range(0.5, 12)) = 3.8
        _RimColor ("Rim Light Color", Color) = (0.98, 0.96, 1.0, 1)

        // ---- v22.9 ZZZ native M/A partitioned stylized GGX x Ramp specular & skin warmth ----
        _ZzzPbrSpecOn ("ZZZ Partitioned Stylized GGX On", Float) = 0
        _ZzzPbrSpecStrength ("ZZZ Stylized GGX Specular Strength", Range(0, 2)) = 0
        _ZzzMetallicScale ("ZZZ M.g Metallic Scale", Range(0, 4)) = 2.0
        _ZzzSpecMaskScale ("ZZZ M.b Specular Mask Scale", Range(0, 4)) = 1.6
        _ZzzHasAuxMap ("ZZZ Native A Map Bound", Float) = 0
        _ZzzMatcapAlbedoMul ("ZZZ Matcap BaseColor Multiply", Range(0, 1)) = 0
        _ZzzSkinSubsurface ("ZZZ Skin Terminator Warmth", Range(0, 1)) = 0

        // ---- Matcap (native + legacy weight) ----
        _UseMatcapRef ("Use Legacy Matcap Weight", Float) = 0
        _MatcapIntensity ("Matcap Intensity", Float) = 0
        _MatcapRimPower ("Matcap Rim Power", Range(0.05, 8)) = 1
        _MatcapNormalStrength ("Matcap Normal Strength (legacy, unused)", Range(0, 2)) = 0
        _ReflectionIntensity ("Reflection Intensity (legacy gem weight)", Float) = 0
        _ReflectionFresnelF0 ("Reflection Fresnel F0 (legacy gem weight)", Float) = 0

        // ---- Legacy ZZZ tights (v22.7 four-layer, opt-in) ----
        _ZzzTightsLift ("Legacy Tights Lift", Range(0, 1)) = 0
        _ZzzTightsRegion ("Legacy Tights Region (0-4, -1=luma)", Float) = -1
        _ZzzTightsCoolColor ("Legacy Tights Cool Color", Color) = (0.105, 0.120, 0.155, 1)
        _ZzzTightsWarmColor ("Legacy Tights Warm Skin", Color) = (0.36, 0.22, 0.18, 1)
        _ZzzTightsWarmth ("Legacy Tights Warmth", Range(0, 1)) = 0.35
        _ZzzTightsWarmPower ("Legacy Tights Warm Power", Range(0.5, 4)) = 1.4
        _ZzzTightsEdgeColor ("Legacy Tights Edge Color", Color) = (0.018, 0.022, 0.032, 1)
        _ZzzTightsEdgeGain ("Legacy Tights Edge Gain", Range(0, 1)) = 0.65
        _ZzzTightsEdgePower ("Legacy Tights Edge Power", Range(0.5, 8)) = 2.4
        _ZzzTightsNylonColor ("Legacy Tights Nylon Color", Color) = (0.45, 0.49, 0.58, 1)
        _ZzzTightsNylonStrength ("Legacy Tights Nylon Strength", Range(0, 1)) = 0.10
        _ZzzTightsNylonCenter ("Legacy Tights Nylon Center", Range(0, 1)) = 0.54
        _ZzzTightsNylonSoftness ("Legacy Tights Nylon Softness", Range(0.05, 1)) = 0.42

        // ---- New ZZZ tights profile (default OFF: _TightsEnabled = 0) ----
        _TightsEnabled ("Tights Enabled", Float) = 0
        _TightsRegion0 ("Tights Region 0", Float) = 0
        _TightsRegion1 ("Tights Region 1", Float) = 0
        _TightsRegion2 ("Tights Region 2", Float) = 0
        _TightsRegion3 ("Tights Region 3", Float) = 0
        _TightsRegion4 ("Tights Region 4", Float) = 0
        _TightsTransmitStrength ("Tights Transmit Strength", Range(0, 1)) = 0.18
        _TightsTransmitPower ("Tights Transmit Power", Range(0.25, 8)) = 1.35
        _TightsTransmitColor ("Tights Transmit Color", Color) = (0.36, 0.22, 0.18, 1)
        _TightsEdgeStrength ("Tights Edge Strength", Range(0, 1)) = 0.88
        _TightsEdgePower ("Tights Edge Power", Range(0.25, 8)) = 3.2
        _TightsEdgeColor ("Tights Edge Color", Color) = (0.018, 0.022, 0.032, 1)
        _TightsSheenStrength ("Tights Sheen Strength", Range(0, 1)) = 0.05
        _TightsSheenColor ("Tights Sheen Color", Color) = (0.45, 0.49, 0.58, 1)
        _TightsSheenCenter ("Tights Sheen Center", Range(0, 1)) = 0.52
        _TightsSheenWidth ("Tights Sheen Width", Range(0.05, 1)) = 0.36
        _TightsBasePreserve ("Tights Base Preserve", Range(0, 1)) = 0.70

        // ---- Hair (legacy texture-only + v22.9 head-frame dual-layer Kajiya-Kay angel ring) ----
        _HairSpecTexOn ("Hair Spec Texture On", Float) = 0
        _HairSpecStrength ("Hair Spec Strength", Range(0, 1.5)) = 0
        _HairSpecViewShift ("Hair Spec View Shift", Range(-1, 1)) = 0.1
        _HairSpecLightWeight ("Hair Spec NoL Weight", Range(0, 1)) = 0.5
        _UseSpecularUV2 ("Use Hair Specular UV2", Float) = 0
        _HairSpecAnisoSharpness ("Hair Aniso Sharpness (legacy)", Range(4, 256)) = 64
        _HairSpecAnisoHalo ("Hair Aniso Halo (legacy)", Range(0, 1)) = 0.35
        _HairSpecAnisoFlow ("Hair Aniso Flow (legacy)", Range(-1, 1)) = 0
        _HairAnisoStrength ("ZZZ Hair Angel Ring Strength", Range(0, 2)) = 0
        _HairAnisoRegion0 ("Hair Ring Region 0", Float) = 0
        _HairAnisoRegion1 ("Hair Ring Region 1", Float) = 0
        _HairAnisoRegion2 ("Hair Ring Region 2", Float) = 0
        _HairAnisoRegion3 ("Hair Ring Region 3", Float) = 0
        _HairAnisoRegion4 ("Hair Ring Region 4", Float) = 0
        _HairAnisoHeadRadius ("Hair Ring Head Radius (0=All)", Range(0, 1.5)) = 0
        _HairAnisoShift1 ("Hair Ring Primary Shift", Range(-1, 1)) = -0.14
        _HairAnisoShift2 ("Hair Ring Halo Shift", Range(-1, 1)) = 0.12
        _HairAnisoShiftScale ("Hair Ring Strand Zigzag Scale", Range(0, 2)) = 0.65
        _HairAnisoExp1 ("Hair Ring Primary Sharpness", Range(4, 160)) = 42
        _HairAnisoExp2 ("Hair Ring Halo Sharpness", Range(2, 64)) = 12
        _HairAnisoThresh ("Hair Ring Cel Threshold", Range(0.05, 0.95)) = 0.42
        _HairAnisoFeather ("Hair Ring Cel Feather", Range(0.01, 0.4)) = 0.12
        _HairAnisoColor ("Hair Ring Tint", Color) = (1, 1, 1, 1)

        // ---- Face SDF ----
        _UseBlendTex ("Use Blend Tex", Float) = 0
        _FaceSdfMode ("Face SDF Mode (1=ZZZ native)", Float) = 0
        _FaceShadowStrength ("Face SDF Shadow Strength", Range(0, 1)) = 0
        _FaceShadowSmooth ("Face SDF Shadow Smoothness", Range(0.001, 0.25)) = 0.05
        _FaceSpecStrength ("Face SDF Highlight Strength", Range(0, 1)) = 0
        _FaceReceiveShadow ("Face Receive Shadow Strength", Range(0, 1)) = 0.34
        _ReceiveShadowStrength ("Receive Shadow Strength", Range(0, 1)) = 0.72

        // ---- Eye / special modes ----
        _SpecialMode ("Special Mode (0=Toon,3=Eye,4=Face,6=EyeHl,8=Glasses)", Float) = 0
        _EyeAddClipV ("Eye Add Clip V (1=Off)", Range(0, 1)) = 1.0
        _EyeIrisDepth ("Eye Iris Depth", Range(0, 1)) = 0
        _ZzzEyeScleraFix ("Eye Sclera Fix", Range(0, 1)) = 0
        _ZzzEyeCyanMute ("Eye Cyan Highlight Mute", Range(0, 1)) = 0
        _ZzzEyeArc ("Eye Lower Iris Arc", Range(0, 1)) = 0
        _ZzzEyeLid ("Eye Upper Lid Shadow", Range(0, 1)) = 0
        _ZzzEyeLidCenter ("Eye Lid Center", Range(-0.5, 0.5)) = -0.13
        _ZzzEyeLidSoft ("Eye Lid Softness", Range(0.02, 0.5)) = 0.19
        _ZzzEyeGlint2 ("Eye Soft Glint 2", Range(0, 1)) = 0
        _ZzzEyeHl ("Eye Highlights Overlay", Range(0, 1)) = 0
        _ZzzEyeHlStrength ("Eye Highlights Opacity", Range(0, 1)) = 0.6
        _ZzzEyeShadow ("Eye Shadow Overlay (legacy, unused)", Range(0, 1)) = 0
        _ZzzEyeShadowStrength ("Eye Shadow Strength (legacy, unused)", Range(0, 1)) = 0.45
        _ZzzEyeShadowTint ("Eye Shadow Tint (legacy, unused)", Color) = (0.24, 0.2, 0.28, 1)

        // ---- Legacy stocking falloff ----
        _UseStockingFalloff ("Use Stocking Falloff", Float) = 0
        _StockingMode ("Stocking Mode (0=Fresnel, 1=Dark, 2=White)", Float) = 0
        _StockingFalloffPower ("Stocking Falloff Power", Range(0.1, 8.0)) = 1.5
        _StockingCenterColor ("Stocking Center Color", Color) = (1, 1, 1, 1)
        _StockingFalloffColor ("Stocking Falloff Color", Color) = (0.3, 0.3, 0.3, 1)
        _StockingLegMask ("White Stocking Leg Mask (uses _DetailMask.r)", Float) = 0

        // ---- Outline ----
        _OutlineWidth ("Outline Width", Range(0, 0.01)) = 0.002
        _OutlineColor ("Outline Color", Color) = (0.18, 0.14, 0.16, 1)
        _UseSmoothOutline ("Use Smooth Normal Outline (legacy, always 0)", Float) = 0
        // v22.8 Fix1: desktop-scale outline AA. Screen-pixel floor lowered 1.4 -> 0.9 and a real
        // grazing-angle alpha fade (NdotV of the extruded backface) replaces the dead fwidth() mask AA.
        _OutlineMinPixels ("Outline Minimum Screen Pixels", Range(0, 4)) = 0.9
        _OutlineSoftEdge ("Outline Soft Edge (NdotV fade width)", Range(0.02, 1)) = 0.25
        // v22.9 adaptive HSV outline from BaseColor + max screen pixel cap
        _OutlineAdaptive ("Adaptive HSV BaseColor Outline", Float) = 0
        _OutlineAlbedoBlend ("Adaptive Outline Albedo Blend", Range(0, 1)) = 0.78
        _OutlineMaxPixels ("Outline Max Screen Pixels", Range(1, 8)) = 2.8

        // ---- Legacy accepted knobs (declared so old manifests still bind; no P1A shading effect) ----
        _EmissiveColor ("Emissive Color", Color) = (0, 0, 0, 1)
        _EmissiveIntensity ("Emissive Intensity", Range(0, 4)) = 0
        _FilmicShoulder ("Filmic Highlight Shoulder", Range(0, 1)) = 0.85
        _WarmShadowStrength ("Warm Shadow Strength", Range(0, 1)) = 0
        _ForceOpaqueAlpha ("Force Opaque Alpha", Float) = 0
        _SolidAlphaFix ("Solid Alpha Fix", Float) = 0
        _UseVolumetricEffect ("Legacy Volumetric Flag (unused)", Float) = 0
        _InsideBaseColor ("Legacy Inside Base Color (unused)", Color) = (1, 1, 1, 1)
        _UseDetailMap ("Legacy Detail Map Flag (unused)", Float) = 0
        _DetailStrength ("Legacy Detail Strength (unused)", Range(0, 1)) = 0
        _DetailAlbedoIntensity ("Legacy Detail Albedo (unused)", Range(0, 2)) = 1
        _DetailNormalIntensity ("Legacy Detail Normal (unused)", Range(0, 2)) = 0
        _UseGlitterMap ("Legacy Glitter Flag (unused)", Float) = 0
        _GlitterRimIntensity ("Legacy Glitter Rim (unused)", Range(0, 2)) = 0
        _GlitterRimFalloff ("Legacy Glitter Falloff (unused)", Range(0.5, 16)) = 4.0
        _GlitterSpecIntensity ("Legacy Glitter Spec (unused)", Float) = 0
        _GlitterDensity ("Legacy Glitter Density (unused)", Range(0, 1)) = 1
        _WetGloss ("Legacy Wet Gloss (unused)", Range(0, 1.5)) = 0
        _BaseTiling ("Base Tiling (legacy, unused)", Float) = 1.0
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }

        // One material CBUFFER shared by every pass => identical layout for SRP Batcher.
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            float4 _RegionMap_TexelSize;
            float _OutlineWidth;
            half _OutlineMinPixels, _OutlineSoftEdge;
            half4 _BaseColor;
            half _Cutoff;
            half _ZWrite;
            half _ShadowThreshold, _ShadowSmooth;
            half _NormalStrength, _MaskStrength, _RampStrength, _RampIndiStrength;
            half _RampMode;
            half _SpecStrength, _RimStrength, _RimPower;
            half4 _RimColor;
            half4 _ShadowColor;
            half _BaseTiling, _DetailStrength, _DetailAlbedoIntensity, _DetailNormalIntensity;
            half _UseDetailMap, _UseGlitterMap, _GlitterRimIntensity, _GlitterRimFalloff, _GlitterSpecIntensity, _GlitterDensity;
            half _WetGloss;
            half _SpecialMode, _EyeAddClipV;
            half _UseStockingFalloff, _StockingMode, _StockingFalloffPower, _StockingLegMask;
            half4 _StockingCenterColor, _StockingFalloffColor;
            half _ZzzTightsLift, _ZzzTightsRegion;
            half4 _ZzzTightsCoolColor, _ZzzTightsWarmColor, _ZzzTightsEdgeColor, _ZzzTightsNylonColor;
            half _ZzzTightsWarmth, _ZzzTightsWarmPower, _ZzzTightsEdgeGain, _ZzzTightsEdgePower;
            half _ZzzTightsNylonStrength, _ZzzTightsNylonCenter, _ZzzTightsNylonSoftness;
            half _UseBlendTex, _FaceShadowStrength, _FaceShadowSmooth, _FaceSpecStrength, _FaceSdfMode;
            half _HairSpecStrength, _HairSpecViewShift, _HairSpecLightWeight, _UseSpecularUV2, _HairSpecTexOn;
            half _HairSpecAnisoSharpness, _HairSpecAnisoHalo, _HairSpecAnisoFlow;
            half _ReceiveShadowStrength, _FaceReceiveShadow, _EnvReflStrength;
            half4 _EmissiveColor;
            half _EmissiveIntensity, _FilmicShoulder;
            half _UseMatcapRef, _MatcapIntensity, _MatcapRimPower, _MatcapNormalStrength;
            half _ReflectionIntensity, _ReflectionFresnelF0, _UseVolumetricEffect;
            half4 _InsideBaseColor;
            half _ForceOpaqueAlpha, _SolidAlphaFix;
            half _WarmShadowStrength;
            half _RegionPaletteLinear, _RegionSpecTint, _RegionRimTint, _RegionBias;
            half _RegionSmoothness, _RegionSmoothness1, _RegionSmoothness2, _RegionSmoothness3, _RegionSmoothness4;
            half _PaletteDecodeSrgb;
            half4 _ShadowColor0, _ShadowColor1, _ShadowColor2, _ShadowColor3, _ShadowColor4;
            half4 _ShallowColor0, _ShallowColor1, _ShallowColor2, _ShallowColor3, _ShallowColor4;
            half4 _OutlineColor0, _OutlineColor1, _OutlineColor2, _OutlineColor3, _OutlineColor4;
            half4 _SpecColor0, _SpecColor1, _SpecColor2, _SpecColor3, _SpecColor4;
            half4 _MatcapColor0, _MatcapColor1, _MatcapColor2, _MatcapColor3, _MatcapColor4;
            half4 _MatcapColor;
            half _SkinMatId, _HairMatId;
            half _TightsEnabled;
            half _TightsRegion0, _TightsRegion1, _TightsRegion2, _TightsRegion3, _TightsRegion4;
            half _TightsTransmitStrength, _TightsTransmitPower;
            half4 _TightsTransmitColor;
            half _TightsEdgeStrength, _TightsEdgePower;
            half4 _TightsEdgeColor;
            half _TightsSheenStrength, _TightsSheenCenter, _TightsSheenWidth;
            half4 _TightsSheenColor;
            half _TightsBasePreserve;
            half _EyeIrisDepth, _ZzzEyeScleraFix, _ZzzEyeCyanMute;
            half _ZzzEyeArc, _ZzzEyeLid, _ZzzEyeLidCenter, _ZzzEyeLidSoft, _ZzzEyeGlint2;
            half _ZzzEyeHl, _ZzzEyeHlStrength, _ZzzEyeShadow, _ZzzEyeShadowStrength;
            half4 _ZzzEyeShadowTint;
            half4 _OutlineColor;
            half _UseSmoothOutline;
            // v22.9 CBUFFER additions (shared identically across all passes for SRP Batcher)
            half _ZzzStencilRef, _ZzzStencilPass;
            half _EyeThroughAlpha, _EyeThroughDesat;
            half _ZzzPbrSpecOn, _ZzzPbrSpecStrength, _ZzzMetallicScale, _ZzzSpecMaskScale;
            half _ZzzHasAuxMap, _ZzzMatcapAlbedoMul, _ZzzSkinSubsurface;
            half _HairAnisoStrength;
            half _HairAnisoRegion0, _HairAnisoRegion1, _HairAnisoRegion2, _HairAnisoRegion3, _HairAnisoRegion4;
            half _HairAnisoHeadRadius, _HairAnisoShift1, _HairAnisoShift2, _HairAnisoShiftScale;
            half _HairAnisoExp1, _HairAnisoExp2, _HairAnisoThresh, _HairAnisoFeather;
            half4 _HairAnisoColor;
            half _OutlineAdaptive, _OutlineAlbedoBlend, _OutlineMaxPixels;
        CBUFFER_END

        // Frame globals written from C# (not material properties).
        float4 _FaceHeadFwdWS;
        float4 _FaceHeadRightWS;
        float4 _FaceHeadPosWS;
        float4 _FaceHeadUpWS;
        float _PetEmissionOff;

        // Texture slots. Sampler names are unique to this ZZZ shader (9 sampled; budget <= 16).
        TEXTURE2D(_BaseMap);      SAMPLER(sampler_BaseMap);
        TEXTURE2D(_BumpMap);      SAMPLER(sampler_BumpMap);
        TEXTURE2D(_RegionMap);    SAMPLER(sampler_RegionMap);
        TEXTURE2D(_MatcapTex);    SAMPLER(sampler_MatcapTex);
        TEXTURE2D(_MatcapMask);   SAMPLER(sampler_MatcapMask);
        TEXTURE2D(_MaskMap);      SAMPLER(sampler_MaskMap);
        TEXTURE2D(_BlendTex);     SAMPLER(sampler_BlendTex);
        TEXTURE2D(_HairSpecTex);  SAMPLER(sampler_HairSpecTex);
        TEXTURE2D(_DetailMask);   SAMPLER(sampler_DetailMask);
        TEXTURE2D(_EyeColorMap);
        TEXTURE2D(_TransitionTex);

        // ---- Pure helpers (free functions, implicit static/inline in HLSL) ----
        half AnimeSrgbToLinearChannel(half c)
        {
            c = saturate(c);
            return c <= 0.04045h ? (c / 12.92h) : pow((c + 0.055h) / 1.055h, 2.4h);
        }

        half3 AnimeSrgbToLinear(half3 c)
        {
            return half3(AnimeSrgbToLinearChannel(c.r), AnimeSrgbToLinearChannel(c.g), AnimeSrgbToLinearChannel(c.b));
        }

        // Branchless RGB <-> HSV helpers for v22.9 adaptive anime outline tinting.
        half3 AnimeRgbToHsv(half3 c)
        {
            half4 K = half4(0.0h, -1.0h / 3.0h, 2.0h / 3.0h, -1.0h);
            half4 p = lerp(half4(c.bg, K.wz), half4(c.gb, K.xy), step(c.b, c.g));
            half4 q = lerp(half4(p.xyw, c.r), half4(c.r, p.yzx), step(p.x, c.r));
            half d = q.x - min(q.w, q.y);
            half e = 1.0e-4h;
            return half3(abs(q.z + (q.w - q.y) / (6.0h * d + e)), d / (q.x + e), q.x);
        }

        half3 AnimeHsvToRgb(half3 c)
        {
            half4 K = half4(1.0h, 2.0h / 3.0h, 1.0h / 3.0h, 3.0h);
            half3 p = abs(frac(c.xxx + K.xyz) * 6.0h - K.www);
            return c.z * lerp(K.xxx, saturate(p - K.xxx), c.y);
        }

        // GGX Normal Distribution Function for v22.9 ZZZ stylized specular.
        half AnimeGGX(half ndoth, half roughness)
        {
            half a = max(roughness * roughness, 0.015h);
            half a2 = a * a;
            half d = (ndoth * ndoth) * (a2 - 1.0h) + 1.0h;
            return a2 / max(3.14159265h * d * d, 1.0e-4h);
        }

        // _RegionMap.r thresholds -> discrete region id 0..4.
        half AnimeRegionIdFromR(half r)
        {
            return r >= 0.8h ? 0.0h : (r >= 0.6h ? 1.0h : (r >= 0.4h ? 2.0h : (r >= 0.2h ? 3.0h : 4.0h)));
        }

        half3 AnimePick5(float idx, half3 c0, half3 c1, half3 c2, half3 c3, half3 c4)
        {
            if (idx < 0.5) return c0;
            if (idx < 1.5) return c1;
            if (idx < 2.5) return c2;
            if (idx < 3.5) return c3;
            return c4;
        }

        half AnimePick5F(float idx, half c0, half c1, half c2, half c3, half c4)
        {
            if (idx < 0.5) return c0;
            if (idx < 1.5) return c1;
            if (idx < 2.5) return c2;
            if (idx < 3.5) return c3;
            return c4;
        }

        // Plain LDR shoulder: identical below 0.86, C1 roll-off above; no extra post pass.
        half3 ApplySoftFilmicShoulder(half3 col, half strength)
        {
            if (strength <= 0.001h) return col;
            const half knee = 0.86h;
            const half headroom = 0.14h;
            half3 over = max(col - knee, 0.0h);
            half3 rolled = min(col, knee) + (headroom * over) / (over + headroom);
            return lerp(col, rolled, strength);
        }

        // Base-albedo luminance detail around 1.0 (reference luma 0.10 for dark stocking albedo).
        half AnimeTightsLumaDetail(half baseLuma, half preserveWeight)
        {
            half rel = clamp(baseLuma / 0.10h, 0.35h, 1.80h);
            return lerp(1.0h, rel, saturate(preserveWeight));
        }

        // Analytic studio environment (top softbox + rim + fill), no cubemap cost.
        half3 EvalStudioEnv(float3 reflDirWS, half roughness)
        {
            half gloss = saturate(1.0h - roughness);
            half sharpExp = lerp(3.5h, 44.0h, gloss * gloss);
            half broadExp = lerp(1.6h, 8.0h, gloss);

            float3 topBoxDir  = normalize(float3(-0.28, 0.84, -0.46));
            float3 rimBoxDir  = normalize(float3( 0.72, 0.44,  0.54));
            float3 fillBoxDir = normalize(float3(-0.56, 0.24, -0.79));

            half topPeak  = pow(saturate(dot(reflDirWS, topBoxDir)),  sharpExp) * 0.92h
                          + pow(saturate(dot(reflDirWS, topBoxDir)),  broadExp) * 0.24h;
            half rimPeak  = pow(saturate(dot(reflDirWS, rimBoxDir)),  sharpExp * 0.80h) * 0.68h
                          + pow(saturate(dot(reflDirWS, rimBoxDir)),  broadExp) * 0.16h;
            half fillPeak = pow(saturate(dot(reflDirWS, fillBoxDir)), broadExp) * 0.22h;

            half skyBand = smoothstep(-0.35h, 0.75h, (half)reflDirWS.y);
            half3 envBase = lerp(half3(0.16, 0.15, 0.18), half3(0.42, 0.43, 0.48), skyBand);
            return envBase * 0.42h
                 + half3(1.00, 0.98, 0.95) * topPeak
                 + half3(0.88, 0.94, 1.00) * rimPeak
                 + half3(1.00, 0.95, 0.90) * fillPeak;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            // Separate RGB / alpha blends so transparent windows keep alpha=OneMinusSrcAlpha edges.
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
            Stencil
            {
                Ref [_ZzzStencilRef]
                WriteMask 16
                Comp Always
                Pass [_ZzzStencilPass]
            }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv1        : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 normalWS    : TEXCOORD0;
                float2 uv          : TEXCOORD1;
                float3 positionWS  : TEXCOORD2;
                float2 uv0         : TEXCOORD3;
                float2 uv1         : TEXCOORD4;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posOS = IN.positionOS.xyz;
                OUT.positionHCS = TransformObjectToHClip(posOS);
                OUT.positionWS = TransformObjectToWorld(posOS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.uv0 = IN.uv;
                OUT.uv1 = IN.uv1;
                return OUT;
            }

            half4 frag(Varyings IN, half facing : VFACE) : SV_Target
            {
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;

                // ---- SpecialMode 6: premultiplied eye-highlight overlay ----
                if (_SpecialMode > 5.5h && _SpecialMode < 6.5h && _ZzzEyeHl > 0.5h)
                {
                    half eyeHlClip = 1.0h;
                    if (_EyeAddClipV < 0.999h)
                        eyeHlClip = 1.0h - smoothstep(_EyeAddClipV - 0.015h, _EyeAddClipV + 0.015h, IN.uv.y);
                    half hlA = saturate(albedo.a * _ZzzEyeHlStrength) * eyeHlClip;
                    half3 hlCol = albedo.rgb * hlA;
                    return half4(hlCol, hlA);
                }

                // ---- Alpha contract: clip by _Cutoff, keep authored alpha unless opaque fix applies ----
                half forceOpaque = (_ForceOpaqueAlpha > 0.5h && _ZWrite > 0.5h && _Cutoff <= 0.001h) ? 1.0h : 0.0h;
                if (forceOpaque < 0.5h) clip(albedo.a - _Cutoff);
                half opaqueOutAlpha = (forceOpaque > 0.5h || _SolidAlphaFix > 0.5h) ? 1.0h : albedo.a;

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half rawShadow = mainLight.shadowAttenuation;
                float3 n = SafeNormalize(IN.normalWS) * (facing < 0.0 ? -1.0 : 1.0);
                float3 l = normalize(mainLight.direction);
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);

                // ---- SpecialMode 8: glasses lens (translucent lens + rim / catch-light) ----
                if (_SpecialMode > 7.5h)
                {
                    float3 lensVWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    float3 lensLWS = normalize(mainLight.direction);
                    half lensFacing = saturate(abs(dot(n, lensVWS)));
                    half lensFres = pow(1.0h - lensFacing, 3.0h);
                    half lensGloss = pow(saturate(dot(n, SafeNormalize(lensLWS + lensVWS))), 72.0h);
                    half3 lensTint = lerp(half3(0.62h, 0.78h, 0.92h), half3(0.93h, 0.97h, 1.0h), lensFres);
                    half3 lensCol = lensTint * (0.70h + 0.30h * lensFacing);
                    lensCol += half3(0.92h, 0.96h, 1.0h) * lensFres * 0.50h;
                    lensCol += half3(1.0h, 1.0h, 1.0h) * lensGloss * 0.70h;
                    half lensAlpha = saturate(albedo.a * _BaseColor.a);
                    lensAlpha = saturate(lensAlpha * (0.62h + 0.38h * lensFres) + lensGloss * 0.30h + lensFres * 0.08h);
                    return half4(lensCol, lensAlpha);
                }

                // ---- SpecialMode 3: eye iris (depth, sclera fix, cyan mute, ZZZ eye spirit) ----
                if (_SpecialMode >= 2.5h && _SpecialMode < 3.5h)
                {
                    float ndotlEye = dot(n, normalize(mainLight.direction)) * 0.5 + 0.5;
                    half eyeShadow = lerp(0.92h, 1.0h, rawShadow);
                    half3 eyeShade = lerp(half3(0.93, 0.93, 0.97), half3(1.08, 1.08, 1.08), smoothstep(0.15, 0.85, ndotlEye)) * eyeShadow;
                    half lowerIrisBounce = 1.0h + 0.12h * saturate(1.0h - (half)IN.uv0.y * 1.35h);
                    half3 eyeCol = ApplySoftFilmicShoulder(albedo.rgb * eyeShade * lowerIrisBounce, _FilmicShoulder * 0.6h);
                    half eyeOutAlpha = opaqueOutAlpha;
                    if (_EyeIrisDepth > 0.001h)
                    {
                        half eyeLumaV21 = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half irisDeepV21 = smoothstep(0.02h, 0.55h, eyeLumaV21);
                        half3 irisRichV21 = eyeCol * (lerp(0.76h, 1.04h, irisDeepV21) * 1.11h);
                        float3 eyeViewV21 = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                        float3 eyeHalfV21 = SafeNormalize(normalize(mainLight.direction) + eyeViewV21);
                        half eyeGlintV21 = pow(saturate(dot(n, eyeHalfV21)), 120.0h);
                        half eyeEdgeV21 = pow(1.0h - saturate(abs(dot(n, eyeViewV21))), 3.2h);
                        irisRichV21 *= lerp(1.0h, 0.78h, eyeEdgeV21);
                        irisRichV21 += half3(1.0, 0.97, 0.93) * (eyeGlintV21 * 0.55h * rawShadow * ((_ZzzEyeScleraFix > 0.5h) ? (1.0h - saturate(_ZzzEyeGlint2)) : 1.0h));
                        eyeCol = lerp(eyeCol, irisRichV21, saturate(_EyeIrisDepth));
                    }
                    if (_ZzzEyeScleraFix > 0.001h)
                    {
                        half eyeMaxV22 = max(albedo.r, max(albedo.g, albedo.b));
                        half eyeMinV22 = min(albedo.r, min(albedo.g, albedo.b));
                        half eyeLumaV22 = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half eyeScleraMaskV22 = smoothstep(0.18h, 0.40h, eyeLumaV22) * (1.0h - smoothstep(0.07h, 0.18h, eyeMaxV22 - eyeMinV22));
                        half eyeScleraK = saturate(_ZzzEyeScleraFix) * eyeScleraMaskV22;
                        half3 scleraWhiteV22 = half3(0.93h, 0.925h, 0.92h) * eyeShade;
                        eyeCol = lerp(eyeCol, scleraWhiteV22, eyeScleraK * 0.90h);
                        eyeOutAlpha = lerp(eyeOutAlpha, 1.0h, eyeScleraK);
                    }
                    if (_ZzzEyeCyanMute > 0.001h)
                    {
                        half cyanBaseV22 = min(albedo.g, albedo.b);
                        half cyanMaskV22 = saturate((cyanBaseV22 - albedo.r) * 2.5h) * saturate((cyanBaseV22 - 0.30h) * 3.0h) * saturate((albedo.b - albedo.r) * 2.0h);
                        half cyanLumaV22 = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half3 cyanNeutralV22 = half3(cyanLumaV22, cyanLumaV22, cyanLumaV22) * (1.06h * eyeShade * lowerIrisBounce);
                        eyeCol = lerp(eyeCol, cyanNeutralV22, saturate(_ZzzEyeCyanMute) * cyanMaskV22);
                    }
                    if (_ZzzEyeScleraFix > 0.5h && (_ZzzEyeLid > 0.001h || _ZzzEyeArc > 0.001h || _ZzzEyeGlint2 > 0.001h))
                    {
                        float3 eyeNVS227 = mul((float3x3)UNITY_MATRIX_V, n);
                        half eyeLidMask227 = (half)smoothstep((float)_ZzzEyeLidCenter - (float)_ZzzEyeLidSoft, (float)_ZzzEyeLidCenter + (float)_ZzzEyeLidSoft, eyeNVS227.y);
                        half eyeLidK227 = saturate(_ZzzEyeLid) * eyeLidMask227;
                        eyeCol *= lerp(half3(1.0h, 1.0h, 1.0h), half3(0.58h, 0.55h, 0.65h), eyeLidK227);
                        half eyeChroma227 = max(albedo.r, max(albedo.g, albedo.b)) - min(albedo.r, min(albedo.g, albedo.b));
                        half eyeIrisGate227 = smoothstep(0.05h, 0.16h, eyeChroma227);
                        half eyeLower227 = saturate(-eyeNVS227.y);
                        half eyeArcBand227 = smoothstep(0.26h, 0.62h, eyeLower227) * (1.0h - smoothstep(0.82h, 0.98h, eyeLower227));
                        half eyeArcSide227 = 1.0h - smoothstep(0.55h, 0.95h, abs(eyeNVS227.x));
                        half eyeArcK227 = saturate(_ZzzEyeArc) * eyeIrisGate227 * eyeArcBand227 * eyeArcSide227;
                        half3 eyeArcTint227 = lerp(albedo.rgb, half3(0.93h, 0.96h, 1.0h), 0.30h);
                        eyeCol += eyeArcTint227 * (eyeArcK227 * (0.16h + 0.22h * eyeLower227));
                        float3 eyeV227 = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                        float3 eyeLVS227 = mul((float3x3)UNITY_MATRIX_V, normalize(mainLight.direction));
                        float3 eyeVVS227 = mul((float3x3)UNITY_MATRIX_V, eyeV227);
                        float3 eyeH2VS227 = SafeNormalize(eyeLVS227 + eyeVVS227 + float3(-0.28, 0.22, 0.0));
                        half eyeGlint2Lobe227 = pow(saturate(dot(eyeNVS227, eyeH2VS227)), 22.0h) * rawShadow;
                        eyeCol += half3(1.0, 0.97, 0.93) * (eyeGlint2Lobe227 * saturate(_ZzzEyeGlint2) * 0.42h);
                    }
                    return half4(eyeCol, eyeOutAlpha);
                }

                // ---- SpecialMode 4: flat face + native ZZZ Face SDF (mode 1) / legacy SDF (mode 0) ----
                if (_SpecialMode >= 3.5h && _SpecialMode < 4.5h)
                {
                    float ndotlFace = dot(n, normalize(mainLight.direction)) * 0.5 + 0.5;
                    half faceSmooth = smoothstep(0.16, 0.88, ndotlFace);
                    half3 faceShade = lerp(half3(0.940, 0.898, 0.882), half3(1.028, 1.018, 1.008), faceSmooth);
                    half3 faceCol = albedo.rgb * faceShade + half3(0.018, 0.007, 0.004) * faceSmooth;

                    if (_UseBlendTex > 0.5)
                    {
                        float3 faceFwdWS = normalize(TransformObjectToWorldDir(float3(0.0, 0.0, 1.0)));
                        float3 faceRightWS = normalize(TransformObjectToWorldDir(float3(1.0, 0.0, 0.0)));
                        // Head-bone axes when written by C#; zero vector falls back to the root axes.
                        if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                        {
                            faceFwdWS = normalize(_FaceHeadFwdWS.xyz);
                            faceRightWS = normalize(_FaceHeadRightWS.xyz);
                        }
                        float3 toLightWS = normalize(mainLight.direction);
                        float2 fwdXZ = faceFwdWS.xz;
                        float2 lightXZ = toLightWS.xz;
                        float fwdLen = length(fwdXZ);
                        float lightLen = length(lightXZ);
                        float horizDot = (fwdLen > 1e-4 && lightLen > 1e-4)
                            ? dot(lightXZ / lightLen, fwdXZ / fwdLen)
                            : dot(toLightWS, faceFwdWS);
                        float2 sdfUV = IN.uv0;
                        float side = dot(toLightWS.xz, faceRightWS.xz);
                        if (_FaceSdfMode < 0.5h && side > 0.0) sdfUV.x = 1.0 - sdfUV.x;
                        half4 sdfSample = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, sdfUV);

                        if (_FaceSdfMode > 0.5h)
                        {
                            // ZZZ native Face SDF mode 1: area = smoothstep(T-.5, T+.5, F.r*.9+.1) * mask(F.a).
                            float zzzT = 1.0 - (horizDot * 0.5 + 0.5);
                            half zzzArea = smoothstep(zzzT - 0.5, zzzT + 0.5, sdfSample.r * 0.9h + 0.1h);
                            half zzzLit = saturate(zzzArea * saturate(sdfSample.a));
                            half3 zzzShadow = lerp(half3(0.92, 0.85, 0.84), _ShadowColor.rgb, 0.25h);
                            half3 zzzShade = lerp(zzzShadow, half3(1.0, 1.0, 1.0), zzzLit);
                            // v22.9: subtle warm peach SSS band along the Face SDF terminator (opt-in via _ZzzSkinSubsurface).
                            if (_ZzzSkinSubsurface > 0.001h)
                            {
                                half faceTerm = exp(-pow((zzzLit - 0.5h) * 3.4h, 2.0h));
                                zzzShade += half3(0.11h, 0.038h, 0.022h) * (faceTerm * _ZzzSkinSubsurface);
                            }
                            faceCol = lerp(faceCol, albedo.rgb * zzzShade, saturate(_FaceShadowStrength));
                        }
                        else
                        {
                            // Legacy non-ZZZ SDF fallback (threshold smoothstep + G/B nose/lip hint).
                            float sdfThreshold = saturate((1.0 - horizDot) * 0.5 - 0.08);
                            half sdfSmooth = max(0.14, _FaceShadowSmooth);
                            half sdfLit = smoothstep(sdfThreshold - sdfSmooth, sdfThreshold + sdfSmooth, sdfSample.r);
                            sdfLit = lerp(1.0, sdfLit, saturate(sdfSample.a));
                            half sdfStrength = saturate(_FaceShadowStrength) * 0.55;
                            half3 softFaceShadow = lerp(half3(0.92, 0.85, 0.84), _ShadowColor.rgb, 0.25);
                            half3 sdfShade = lerp(softFaceShadow, half3(1.0, 1.0, 1.0), sdfLit);
                            faceCol = lerp(faceCol, albedo.rgb * sdfShade, sdfStrength);
                            float2 specUV = float2(1.0 - sdfUV.x, sdfUV.y);
                            half4 faceSpecSdf = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, specUV);
                            half noseSpec = smoothstep(sdfThreshold - sdfSmooth, sdfThreshold + sdfSmooth, faceSpecSdf.g);
                            half mouthSpec = smoothstep((1.0 - sdfThreshold) - sdfSmooth, (1.0 - sdfThreshold) + sdfSmooth, faceSpecSdf.b);
                            half faceSpec = noseSpec * mouthSpec * _FaceSpecStrength;
                            faceCol = lerp(faceCol, albedo.rgb * 1.03h, saturate(faceSpec));
                        }
                    }

                    // Soft bangs / hat-brim cast shadow tinted with warm skin rather than grey.
                    if (_FaceReceiveShadow > 0.001)
                    {
                        half bangsLit = smoothstep(0.06h, 0.94h, rawShadow);
                        half3 bangsTint = lerp(half3(0.88, 0.77, 0.76), _ShadowColor.rgb, 0.24h);
                        faceCol *= lerp(lerp(half3(1.0, 1.0, 1.0), bangsTint, _FaceReceiveShadow), half3(1.0, 1.0, 1.0), bangsLit);
                    }

                    // Subtle jaw / side rim.
                    float3 faceViewWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    half faceNdotV = saturate(abs(dot(n, faceViewWS)));
                    half faceRim = pow(1.0h - faceNdotV, 4.4h) * saturate(dot(n, normalize(float3(0.55, 0.35, 0.75))) * 0.5h + 0.5h);
                    faceCol += half3(1.0, 0.92, 0.86) * faceRim * 0.055h * rawShadow;
                    return half4(ApplySoftFilmicShoulder(faceCol, _FilmicShoulder * 0.7h), opaqueOutAlpha);
                }

                // ---- Normal map: single cached fetch for normal perturbation, region bias, and hair strand breakup ----
                half4 bumpSample = half4(0.5h, 0.5h, 0.5h, 1.0h);
                if (_NormalStrength > 0 || _RampStrength > 0.5h || _HairAnisoStrength > 0.001h)
                {
                    bumpSample = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv);
                }
                if (_NormalStrength > 0)
                {
                    float3 u = cross(ddy(IN.positionWS), n);
                    float3 v = cross(n, ddx(IN.positionWS));
                    float2 dx = ddx(IN.uv), dy = ddy(IN.uv);
                    float3 t = u * dx.x + v * dy.x;
                    float3 b = u * dx.y + v * dy.y;
                    float inv = rsqrt(max(1e-20, max(dot(t, t), dot(b, b))));
                    float2 xy = bumpSample.rg * 2.0 - 1.0;
                    n = normalize(n + (xy.x * t + xy.y * b) * inv * _NormalStrength);
                }

                float ndotlRaw = dot(n, l) * 0.5 + 0.5;
                half castShadow = lerp(1.0h, smoothstep(0.05h, 0.95h, rawShadow), _ReceiveShadowStrength);
                float ndotl = min(ndotlRaw, lerp(ndotlRaw * 0.28 + 0.04, ndotlRaw, (float)castShadow));
                half ramp = smoothstep(_ShadowThreshold - _ShadowSmooth, _ShadowThreshold + _ShadowSmooth, ndotl);

                // Region id (0..4) + native metallic (G) + specular mask (B) from single _RegionMap fetch at UV0.
                half4 regionData = SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, IN.uv0, 0);
                half regionR = regionData.r;
                float regionId = (float)AnimeRegionIdFromR(regionR);
                float regionRampD = (float)ndotlRaw * 2.0 - 1.0;

                half3 regionShallow = half3(1.0h, 1.0h, 1.0h);
                // Simple toon fallback (also the base under the palette blend).
                half3 color = albedo.rgb * lerp(_ShadowColor.rgb, half3(1.0h, 1.0h, 1.0h), ramp);

                // ---- ZZZ 5-region palette ramp ----
                if (_RampStrength > 0.5h)
                {
                    half nb = bumpSample.b;
                    half biasB = lerp(0.5h, nb, saturate(_RegionBias));
                    float d = ((float)ndotlRaw * 2.0 - 1.0) + (4.0 * (float)biasB - 2.0);
                    regionRampD = d;
                    float s = (float)AnimePick5F(regionId, _RegionSmoothness, _RegionSmoothness1, _RegionSmoothness2, _RegionSmoothness3, _RegionSmoothness4);
                    s = max(s, 0.00001);
                    float lo = -0.3333 - s;
                    float hi = 0.3333 + s;
                    half a = smoothstep(lo - s, lo + s, d);
                    half b = smoothstep(hi - s, hi + s, d);
                    half3 sh = AnimePick5(regionId, _ShadowColor0.rgb, _ShadowColor1.rgb, _ShadowColor2.rgb, _ShadowColor3.rgb, _ShadowColor4.rgb);
                    half3 sl = AnimePick5(regionId, _ShallowColor0.rgb, _ShallowColor1.rgb, _ShallowColor2.rgb, _ShallowColor3.rgb, _ShallowColor4.rgb);
                    // Legacy palette numbers are display-referred; linear manifests skip the decode.
                    if (_PaletteDecodeSrgb > 0.5h && _RegionPaletteLinear <= 0.5h)
                    {
                        sh = AnimeSrgbToLinear(sh);
                        sl = AnimeSrgbToLinear(sl);
                    }
                    regionShallow = sl;
                    half3 palette = sh * (1.0h - a) + sl * (a * (1.0h - b)) + half3(b, b, b);
                    color = lerp(color, albedo.rgb * palette, _RampStrength);
                }

                // ---- Warm shadow (opt-in, dark-only multiplicative tint, post-ramp) ----
                if (_WarmShadowStrength > 0.001h)
                {
                    half wsLuma227 = dot(color, half3(0.2126h, 0.7152h, 0.0722h));
                    half wsDark227 = 1.0h - smoothstep(0.035h, 0.30h, wsLuma227);
                    half wsShade227 = 1.0h - 0.80h * saturate(ramp);
                    half wsK227 = saturate(_WarmShadowStrength) * wsDark227 * wsShade227;
                    color *= lerp(half3(1.0h, 1.0h, 1.0h), half3(1.18h, 0.99h, 0.85h), wsK227);
                }

                // ---- Legacy RMO specular + analytic studio reflection (legacy _MaskStrength path) ----
                half3 rmo = half3(0.65h, 0.0h, 1.0h);
                if (_MaskStrength > 0.001h)
                {
                    rmo = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, IN.uv).rgb;
                    float3 h = SafeNormalize(l + viewDirWS);
                    half gloss = saturate(1.0h - rmo.r);
                    half ndoth = saturate(dot(n, h));
                    half ndotvSpec = saturate(abs(dot(n, viewDirWS)));
                    half specSharpExp = lerp(12.0h, 128.0h, gloss * gloss);
                    half specBroadExp = lerp(4.0h, 24.0h, gloss);
                    half spec = pow(ndoth, specSharpExp) * lerp(0.22h, 1.15h, gloss)
                              + pow(ndoth, specBroadExp) * lerp(0.04h, 0.22h, gloss * gloss);
                    half3 f0 = lerp(half3(0.05, 0.05, 0.055), albedo.rgb, rmo.g);
                    half3 specTint = lerp(half3(0.24, 0.24, 0.25) * _SpecStrength, albedo.rgb * (1.05 * _SpecStrength), rmo.g);
                    // Per-region spec tint: new linear palette (_SpecColorN) or legacy _RegionSpecTint (shallow).
                    if (_RegionPaletteLinear > 0.5h)
                    {
                        half3 regSpec = AnimePick5(regionId, _SpecColor0.rgb, _SpecColor1.rgb, _SpecColor2.rgb, _SpecColor3.rgb, _SpecColor4.rgb);
                        if (dot(regSpec, regSpec) > 1e-6h)
                        {
                            half specK = (_RegionSpecTint > 0.001h) ? saturate(_RegionSpecTint) : 1.0h;
                            specTint = lerp(specTint, regSpec * (1.05h * _SpecStrength), specK);
                        }
                        else if (_RegionSpecTint > 0.001h)
                        {
                            specTint = lerp(specTint, regionShallow * (1.05h * _SpecStrength), saturate(_RegionSpecTint));
                        }
                    }
                    else if (_RegionSpecTint > 0.001h)
                    {
                        specTint = lerp(specTint, regionShallow * (1.05h * _SpecStrength), saturate(_RegionSpecTint));
                    }
                    color *= lerp(1.0, rmo.b, 0.50 * _MaskStrength);
                    // PBR diffuse energy conservation only for solid-metal texels; satin mid band keeps the old curve.
                    half pbrMetalGate = smoothstep(0.78h, 0.94h, saturate(rmo.g));
                    half pbrDiffuseOld = lerp(1.0h, 0.72h, saturate(rmo.g) * saturate(_MaskStrength));
                    half pbrDiffuseNew = saturate(1.0h - saturate(rmo.g) * saturate(_MaskStrength));
                    color *= lerp(pbrDiffuseOld, pbrDiffuseNew, pbrMetalGate);
                    color += spec * specTint * _MaskStrength * saturate(ndotl * 1.35) * lerp(0.25h, 1.0h, castShadow);
                    if (_EnvReflStrength > 0.001h)
                    {
                        float3 reflDirWS = reflect(-viewDirWS, n);
                        half3 studioEnv = EvalStudioEnv(reflDirWS, rmo.r);
                        half envFres = pow(1.0h - ndotvSpec, 4.0h);
                        half3 envF = f0 + (max(half3(gloss, gloss, gloss), f0) - f0) * envFres;
                        half envWeight = gloss * gloss * lerp(0.28h, 0.92h, rmo.g) * rmo.b * _EnvReflStrength * _MaskStrength;
                        color += studioEnv * envF * envWeight * lerp(0.45h, 1.0h, castShadow);
                    }
                }

                float ndotv = saturate(abs(dot(n, viewDirWS)));
                half outAlphaFinal = opaqueOutAlpha;
                // v22.8 Fix1: tights coverage of the new _TightsEnabled profile (0 when off/legacy).
                // The native matcap texture has a dark seam at view-space u=0.5; on a cylinder-facing
                // tights surface that seam projects to a vertical line down the leg front. Tights are
                // therefore excluded from the native matcap overlay (see matcap block below).
                half zzzTightsMask = 0.0h;

                // ---- Legacy stocking falloff (generic Fresnel / dark / white + leg mask) ----
                if (_UseStockingFalloff > 0.5)
                {
                    float stockPow = max(0.15, (float)_StockingFalloffPower);
                    float stockF = pow(1.0 - ndotv, stockPow);
                    const half3 kLinearLuma = half3(0.2126, 0.7152, 0.0722);
                    half baseLuma = dot(albedo.rgb, kLinearLuma);
                    half glossStock = saturate(1.0h - rmo.r);

                    if (_StockingMode > 1.5)
                    {
                        half stockLegGate = 1.0h;
                        if (_StockingLegMask > 0.5h)
                            stockLegGate = smoothstep(0.10h, 0.65h, SAMPLE_TEXTURE2D(_DetailMask, sampler_DetailMask, IN.uv0).r);
                        half cuffThick = smoothstep(0.86, 0.99, albedo.a) * (1.0 - smoothstep(0.75, 0.95, baseLuma) * 0.35);
                        float whiteSilkF = pow(1.0 - ndotv, max(1.15, stockPow * 1.45));
                        half3 warmSkinHint = half3(1.0, 0.93, 0.89);
                        half3 centerRgb = color * lerp(_StockingCenterColor.rgb * warmSkinHint, _StockingCenterColor.rgb, cuffThick);
                        half falloffMax = max(_StockingFalloffColor.r, max(_StockingFalloffColor.g, _StockingFalloffColor.b));
                        half3 falloffTint = lerp(half3(0.95, 0.96, 0.99), _StockingFalloffColor.rgb / max(0.001h, falloffMax), 0.55);
                        half3 edgeRgb = lerp(color * falloffTint, color * _StockingFalloffColor.rgb * 1.04, 0.55);
                        half3 whiteColor = lerp(centerRgb, edgeRgb, saturate(whiteSilkF * 0.76));
                        half silkSheen = pow(saturate(1.0 - abs(ndotv - 0.55) * 2.15), 2.8) * lerp(0.65, 1.35, glossStock);
                        whiteColor += half3(0.085, 0.082, 0.090) * silkSheen * (0.40 + 0.60 * ramp);
                        half whiteMask = smoothstep(0.25h, 0.48h, baseLuma);
                        half3 fallbackCol = lerp(color * _StockingCenterColor.rgb, color * _StockingFalloffColor.rgb, saturate(stockF * 0.78));
                        half3 stockCol = lerp(fallbackCol, whiteColor, whiteMask);
                        color = lerp(color, stockCol, stockLegGate);
                        if (outAlphaFinal < 0.98)
                            outAlphaFinal = saturate(outAlphaFinal + pow(1.0 - ndotv, 2.1) * 0.24 * (1.0 - outAlphaFinal) * stockLegGate);
                    }
                    else if (_StockingMode > 0.5)
                    {
                        half thickZone = smoothstep(0.88, 0.995, albedo.a) * (1.0 - smoothstep(0.08, 0.28, baseLuma));
                        half fWeight = saturate(stockF * lerp(0.94, 0.52, thickZone));
                        half3 darkEdgeCol = color * _StockingFalloffColor.rgb;
                        half isDarkStock = 1.0h - smoothstep(0.18h, 0.42h, dot(_StockingFalloffColor.rgb, kLinearLuma));
                        darkEdgeCol *= lerp(1.0h, 0.76h, isDarkStock * saturate(stockF));
                        color = lerp(color * _StockingCenterColor.rgb, darkEdgeCol, fWeight);
                        half silkSheen = pow(saturate(1.0 - abs(ndotv - 0.54) * 2.65), 4.0) * lerp(0.70, 1.25, glossStock);
                        half3 brightSheenCol = lerp(albedo.rgb * 1.10h + half3(0.08, 0.075, 0.075), half3(0.90, 0.91, 0.94), 0.40h);
                        half3 darkSheenCol = lerp(albedo.rgb * 0.85h + half3(0.05, 0.045, 0.045), half3(0.55, 0.52, 0.52), 0.28h);
                        half3 sheenCol = lerp(brightSheenCol, darkSheenCol, isDarkStock);
                        half sheenAmp = lerp(0.065h + 0.11h * saturate(ndotl * 1.35), 0.018h + 0.032h * saturate(ndotl * 1.35), isDarkStock);
                        color += sheenCol * silkSheen * sheenAmp * lerp(0.4h, 1.0h, castShadow);
                        if (outAlphaFinal < 0.98)
                            outAlphaFinal = saturate(outAlphaFinal + pow(1.0 - ndotv, 2.1) * 0.24 * (1.0 - outAlphaFinal));
                    }
                    else
                    {
                        color = lerp(color * _StockingCenterColor.rgb, color * _StockingFalloffColor.rgb, saturate(stockF * 0.80));
                    }
                }

                // ---- Legacy ZZZ tights (v22.7 4-layer formula, base-luma modulation added) ----
                if (_ZzzTightsLift > 0.001h && _TightsEnabled <= 0.5h)
                {
                    half tLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half tLumaMask = 1.0h - smoothstep(0.004h, 0.100h, tLuma);
                    half tRegion = 1.0h;
                    if (_ZzzTightsRegion >= 0.0h)
                    {
                        tRegion = 1.0h - step(0.5h, abs(regionId - _ZzzTightsRegion));
                    }
                    half tMask = (_ZzzTightsRegion >= 0.0h ? tRegion : tLumaMask) * saturate(_ZzzTightsLift);
                    if (tMask > 0.001h)
                    {
                        half tFacing = saturate(ndotv);
                        half tRamp = saturate(ramp);
                        // L1: cool fabric body, ramp-graded.
                        half3 tTights227 = _ZzzTightsCoolColor.rgb * lerp(0.58h, 1.0h, tRamp);
                        // L2: restrained warm skin-through at the view-facing core.
                        half tWarmFacing227 = pow(max(tFacing, 0.0001h), max(0.5h, (half)_ZzzTightsWarmPower));
                        half tWarmK227 = saturate(tWarmFacing227 * _ZzzTightsWarmth * lerp(0.55h, 1.0h, tRamp) * 0.85h);
                        tTights227 = lerp(tTights227, _ZzzTightsWarmColor.rgb * lerp(0.72h, 1.0h, tRamp), tWarmK227);
                        // L3: grazing velvet edge toward the deep edge colour.
                        half tEdgeF227 = pow(saturate(1.0h - tFacing), max(0.5h, (half)_ZzzTightsEdgePower));
                        half tEdgeK227 = saturate(tEdgeF227 * _ZzzTightsEdgeGain);
                        tTights227 = lerp(tTights227, _ZzzTightsEdgeColor.rgb * lerp(0.55h, 1.0h, tRamp), tEdgeK227);
                        // L4: soft cool nylon ridge (squared bell around NylonCenter).
                        half tNylonX227 = (tFacing - _ZzzTightsNylonCenter) / max(0.05h, _ZzzTightsNylonSoftness);
                        half tNylonBand227 = saturate(1.0h - tNylonX227 * tNylonX227);
                        tNylonBand227 *= tNylonBand227;
                        half tNylonK227 = tNylonBand227 * _ZzzTightsNylonStrength * (0.50h + 0.50h * saturate(ndotl * 1.15h)) * lerp(0.55h, 1.0h, castShadow);
                        tTights227 += _ZzzTightsNylonColor.rgb * tNylonK227;
                        // Base-luma modulation: keeps the _BaseMap fold/shading structure in the stocking layers.
                        tTights227 *= AnimeTightsLumaDetail(tLuma, 0.70h);
                        color = lerp(color, tTights227, saturate(tMask));
                    }
                }

                // ---- New ZZZ tights profile (default OFF; gated only by _TightsEnabled) ----
                if (_TightsEnabled > 0.5h)
                {
                    half tMask = AnimePick5F(regionId, _TightsRegion0, _TightsRegion1, _TightsRegion2, _TightsRegion3, _TightsRegion4);
                    half tRegionAny = saturate(_TightsRegion0 + _TightsRegion1 + _TightsRegion2 + _TightsRegion3 + _TightsRegion4);
                    half tBaseLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    // No region bits in the profile => luma fallback (dark stocking texels only).
                    half tLumaMask = 1.0h - smoothstep(0.004h, 0.100h, tBaseLuma);
                    tMask = (tRegionAny > 0.5h) ? tMask : tLumaMask;
                    tMask *= _TightsEnabled;
                    zzzTightsMask = saturate(tMask);
                    if (tMask > 0.001h)
                    {
                        half tFacing = saturate(ndotv);
                        // Keep _BaseMap texture detail: normalised base-albedo luminance modulation around 1.0.
                        half tDetail = AnimeTightsLumaDetail(tBaseLuma, _TightsBasePreserve);
                        half3 tTights = color * tDetail;
                        // Warm skin-through at the front-facing core (restrained add, ramp-weighted).
                        half tTransmit = pow(tFacing, max(0.25h, (half)_TightsTransmitPower)) * saturate((half)_TightsTransmitStrength);
                        tTights += _TightsTransmitColor.rgb * (tTransmit * lerp(0.55h, 1.0h, ramp));
                        // Grazing matte velvet edge toward _TightsEdgeColor (mix, no additive white band).
                        half tEdge = saturate(pow(1.0h - tFacing, max(0.25h, (half)_TightsEdgePower)) * saturate((half)_TightsEdgeStrength));
                        tTights = lerp(tTights, _TightsEdgeColor.rgb * lerp(0.55h, 1.0h, ramp), tEdge);
                        // Very low, broad, soft sheen: squared bell around sheenCenter with half-width sheenWidth.
                        half tSheenX = (tFacing - _TightsSheenCenter) / max(0.05h, _TightsSheenWidth);
                        half tSheenBell = saturate(1.0h - tSheenX * tSheenX);
                        tSheenBell *= tSheenBell;
                        half tSheen = tSheenBell * saturate((half)_TightsSheenStrength) * (0.35h + 0.65h * saturate(ndotl * 1.15h)) * lerp(0.65h, 1.0h, castShadow);
                        tTights += _TightsSheenColor.rgb * (tSheen * tDetail);
                        color = lerp(color, tTights, saturate(tMask));
                    }
                }

                // ---- Directional studio rim (legacy _RimStrength path) ----
                if (_RimStrength > 0.001)
                {
                    half rimF = pow(1.0 - ndotv, max(0.8, (float)_RimPower));
                    float3 rimStudioDir = normalize(float3(0.58, 0.46, 0.67));
                    half rimDirMask = saturate(dot(n, rimStudioDir) * 0.52h + 0.58h) * saturate((half)n.y * 0.25h + 0.82h);
                    half rimLightMask = saturate(dot(n, l) * 0.35h + 0.72h) * lerp(0.45h, 1.0h, castShadow);
                    half3 rimTintV21 = _RimColor.rgb;
                    if (_RegionRimTint > 0.001h)
                        rimTintV21 = lerp(rimTintV21, regionShallow * 1.15h, saturate(_RegionRimTint));
                    color += rimTintV21 * rimF * rimDirMask * rimLightMask * _RimStrength * lerp(0.75, 1.25, saturate(1.0 - rmo.r));
                }

                // ---- v22.9 ZZZ native M/A partitioned stylized GGX x Ramp specular & skin warmth ----
                half zzzIsSkin = (_SkinMatId >= 0.0h && _SkinMatId < 4.5h) ? (1.0h - step(0.5h, abs(regionId - _SkinMatId))) : 0.0h;
                half zzzHairRegSum = _HairAnisoRegion0 + _HairAnisoRegion1 + _HairAnisoRegion2 + _HairAnisoRegion3 + _HairAnisoRegion4;
                half zzzHairRegMask = (_HairAnisoStrength > 0.001h)
                    ? ((zzzHairRegSum > 0.5h) ? AnimePick5F(regionId, _HairAnisoRegion0, _HairAnisoRegion1, _HairAnisoRegion2, _HairAnisoRegion3, _HairAnisoRegion4) : 1.0h)
                    : 0.0h;
                // Compute head-frame & optional spatial head-sphere gate once (shared by hair exclusion & hair cel ring).
                float3 zzzHeadUpWS = (dot(_FaceHeadUpWS.xyz, _FaceHeadUpWS.xyz) > 0.25) ? normalize(_FaceHeadUpWS.xyz) : float3(0.0, 1.0, 0.0);
                float3 zzzHeadCenterWS = (_FaceHeadPosWS.w > 0.5) ? (_FaceHeadPosWS.xyz + zzzHeadUpWS * 0.055) : IN.positionWS;
                float3 zzzHeadRelWS = IN.positionWS - zzzHeadCenterWS;
                half zzzHairSpatialMask = 1.0h;
                if (_HairAnisoStrength > 0.001h && _HairAnisoHeadRadius > 0.01h && _FaceHeadPosWS.w > 0.5)
                {
                    float headDist = length(zzzHeadRelWS);
                    float headY = dot(zzzHeadRelWS, zzzHeadUpWS);
                    zzzHairSpatialMask = (1.0h - smoothstep(_HairAnisoHeadRadius * 0.75, _HairAnisoHeadRadius, headDist))
                                       * smoothstep(-0.22, -0.06, headY);
                }
                // Explicit hair regions (_HairAnisoRegion0..4) must NEVER be suppressed by default _SkinMatId=0!
                half zzzHairSkinGate = (zzzHairRegSum > 0.5h) ? 1.0h : (1.0h - zzzIsSkin);
                half zzzIsHair = zzzHairRegMask * zzzHairSpatialMask * (1.0h - zzzTightsMask) * zzzHairSkinGate;

                half zzzMetal = 0.0h;
                half4 zzzAuxSample = half4(1.0h, 0.35h, 1.0h, 1.0h);
                bool zzzAuxSampled = false;
                if (_ZzzPbrSpecOn > 0.5h)
                {
                    if (_ZzzHasAuxMap > 0.5h)
                    {
                        zzzAuxSample = SAMPLE_TEXTURE2D(_MatcapMask, sampler_MatcapMask, IN.uv0);
                        zzzAuxSampled = true;
                    }
                    // Subtle warm peach subsurface scatter right on the skin lit/shadow terminator (0 plastic glare).
                    if (_ZzzSkinSubsurface > 0.001h && zzzIsSkin > 0.5h)
                    {
                        half sssBell = exp(-((half)regionRampD * (half)regionRampD) * 4.2h);
                        color += albedo.rgb * half3(0.28h, 0.095h, 0.055h) * (sssBell * _ZzzSkinSubsurface * lerp(0.45h, 1.0h, castShadow));
                    }

                    // Exclude skin, tights, and hair regions (hair M.b stores the native angel ring mask!) from body GGX specular.
                    half nonSkinTights = (1.0h - zzzIsSkin) * (1.0h - zzzTightsMask) * (1.0h - zzzIsHair);
                    zzzMetal = saturate(regionData.g * _ZzzMetallicScale) * nonSkinTights;
                    half zzzSpecMask = saturate(regionData.b * _ZzzSpecMaskScale) * nonSkinTights;
                    // Also allow A.b (MatCap mask) to boost metallic recognition on high-gloss armor/trims when M.g is authored low.
                    half auxGlossMask = (_ZzzHasAuxMap > 0.5h) ? zzzAuxSample.b * nonSkinTights : 0.0h;
                    half metalDriver = saturate(max(zzzMetal, auxGlossMask * 0.55h * step(0.08h, regionData.g)));

                    // Matte cloth stays 100% clean matte (gate cuts off near-zero mask noise).
                    half activeSpecGate = smoothstep(0.14h, 0.34h, max(metalDriver, zzzSpecMask));
                    if (activeSpecGate > 0.001h && _ZzzPbrSpecStrength > 0.001h)
                    {
                        // Energy conservation on true metallic texels: deepen diffuse so specular & matcap gleam with crisp ZZZ contrast.
                        half solidMetal = smoothstep(0.28h, 0.78h, metalDriver);
                        color *= lerp(1.0h, 0.56h, solidMetal * 0.85h);

                        half smoothness = (_ZzzHasAuxMap > 0.5h)
                            ? clamp(zzzAuxSample.g * 1.45h + solidMetal * 0.22h, 0.14h, 0.86h)
                            : lerp(0.32h, 0.76h, solidMetal);
                        half roughness = clamp(1.0h - smoothness, 0.14h, 0.86h);

                        float3 halfVec = SafeNormalize(l + viewDirWS);
                        half ndoth = saturate(dot(n, halfVec));
                        half ggxRaw = AnimeGGX(ndoth, roughness);

                        // Stylized ZZZ anime GGX x Ramp shaping: crisp ribbon peak + subtle rim shoulder, never muddy wash!
                        half ggxCel = smoothstep(0.24h, 0.92h, ggxRaw * lerp(0.28h, 0.62h, solidMetal));
                        half ggxTight = pow(ndoth, lerp(36.0h, 112.0h, solidMetal)) * lerp(0.18h, 0.65h, solidMetal);
                        half specArea = (ggxCel * 0.72h + ggxTight * 0.45h);

                        // Per-region authored specular color when linear palette is present.
                        half3 regSpecCol = half3(1.0h, 1.0h, 1.0h);
                        if (_RegionPaletteLinear > 0.5h)
                        {
                            half3 picked = AnimePick5(regionId, _SpecColor0.rgb, _SpecColor1.rgb, _SpecColor2.rgb, _SpecColor3.rgb, _SpecColor4.rgb);
                            if (dot(picked, picked) > 1e-5h) regSpecCol = picked;
                        }
                        // F0 conductor/dielectric blend (lerp 0.16..albedo*1.15 by metalness).
                        half3 f0Tint = lerp(lerp(half3(0.22h, 0.22h, 0.24h), albedo.rgb * 0.75h + half3(0.15h, 0.15h, 0.16h), 0.45h),
                                            albedo.rgb * 1.25h + half3(0.08h, 0.08h, 0.09h), solidMetal);
                        half specLitGate = lerp(0.18h, 1.0h, smoothstep(0.15h, 0.85h, ramp)) * lerp(0.35h, 1.0h, castShadow);
                        half specWeight = lerp(zzzSpecMask * 0.48h, max(metalDriver, zzzSpecMask) * 0.95h, solidMetal);
                        color += specArea * f0Tint * regSpecCol * (specWeight * activeSpecGate * specLitGate * _ZzzPbrSpecStrength);

                        // Crisp metallic Fresnel rim glint strictly on metallic texels.
                        if (solidMetal > 0.05h)
                        {
                            half metalFres = pow(1.0h - ndotv, 3.4h) * solidMetal * specLitGate;
                            color += f0Tint * regSpecCol * (metalFres * 0.24h * _ZzzPbrSpecStrength);
                        }
                    }
                }

                // ---- Matcap: legacy _UseMatcapRef gem weight, or native weight for linear-palette manifests only ----
                // _MatcapTex is sampled only for (legacy gem) || (new native: _MatcapIntensity>0 && _RegionPaletteLinear>0.5).
                // Legacy non-gem mats with _MatcapIntensity alone (e.g. the legacy zzz_sunna 4 mats) stay a no-op, as before.
                if (_UseMatcapRef > 0.5h || (_MatcapIntensity > 0.001h && _RegionPaletteLinear > 0.5h))
                {
                    half mcNdotV = saturate(abs(dot(n, viewDirWS)));
                    half mcFres = pow(1.0h - mcNdotV, max(0.05h, (float)_MatcapRimPower));
                    if (_MatcapIntensity > 0.001h)
                    {
                        float3 mcNVS = mul((float3x3)UNITY_MATRIX_V, n);
                        float2 mcUV = saturate(mcNVS.xy * 0.5 + 0.5);
                        half3 mc = SAMPLE_TEXTURE2D(_MatcapTex, sampler_MatcapTex, mcUV).rgb;
                        half mcMask = zzzAuxSampled ? zzzAuxSample.b : SAMPLE_TEXTURE2D(_MatcapMask, sampler_MatcapMask, IN.uv0).b;
                        half3 mcTint = _MatcapColor.rgb;
                        if (_RegionPaletteLinear > 0.5h)
                            mcTint = AnimePick5(regionId, _MatcapColor0.rgb, _MatcapColor1.rgb, _MatcapColor2.rgb, _MatcapColor3.rgb, _MatcapColor4.rgb);
                        half mcWeight;
                        if (_UseMatcapRef > 0.5h)
                        {
                            // Legacy gem weight: reflection-gated fresnel lobe; the mask stays neutral (white) when unbound.
                            mcWeight = saturate((float)_MatcapIntensity * 0.10h) * (0.55h + 0.85h * mcFres * (float)_ReflectionIntensity * (float)_ReflectionFresnelF0);
                        }
                        else
                        {
                            // New native weight: only reachable when _RegionPaletteLinear > 0.5 (linear-palette manifests).
                            mcWeight = saturate((float)_MatcapIntensity) * (0.20h + 0.80h * mcFres);
                            // v22.9: BaseColor-multiplied & strictly mask/metal-gated MatCap (clean metallic gleam, zero oily haze).
                            if (_ZzzMatcapAlbedoMul > 0.001h)
                            {
                                mcTint *= lerp(half3(1.0h, 1.0h, 1.0h), albedo.rgb * 1.65h + half3(0.05h, 0.05h, 0.06h), saturate(_ZzzMatcapAlbedoMul));
                                mcWeight *= (1.0h - zzzIsSkin) * (1.0h - zzzIsHair) * lerp(0.45h, 1.0h, ramp) * lerp(0.55h, 1.35h, zzzMetal);
                            }
                        }
                        // v22.8 Fix1: no matcap on tights (dark centre seam -> vertical line on leg fronts).
                        mcWeight *= (1.0h - zzzTightsMask);
                        color += mc * mcTint * (mcWeight * mcMask);
                    }
                    if (_UseMatcapRef > 0.5h)
                    {
                        // Legacy gem edge glint (kept; no volumetric interior layer in the clean ZZZ shader).
                        color += _StockingFalloffColor.rgb * pow(1.0h - mcNdotV, 2.6h) * 0.55h;
                        // The old shader returned right here for the gem branch (skipping hair/emissive/filmic).
                        // Keep that exact legacy parity for non-linear (legacy) manifests only.
                        if (_RegionPaletteLinear <= 0.5h) return half4(color, opaqueOutAlpha);
                    }
                }

                // ---- v22.9.2 Next-Gen ZZZ Hair Angel Ring: Native M.b Hand-Painted Hard-Edge Cel Cutout ----
                // Anchored strictly to Mihoyo's native hand-painted M.b (_RegionMap.b) hair highlight strokes in UV0
                // with manual 2x2 bilinear filtering + 1px fwidth cel AA (zero procedural sine/sawtooth waves, zero grey fog,
                // zero vertical sliding during head pitch/nod!). Pitch-damped horizontal shimmer keeps subtle ZZZ life.
                if (_HairAnisoStrength > 0.001h && zzzIsHair > 0.001h)
                {
                    // Manual 2x2 bilinear fetch on _RegionMap.b (Point-filtered for discrete .r region IDs)
                    // -> vector-crisp, anti-aliased hard-edge cel strokes even at 1:1 face close-up, 0 extra samplers/VRAM!
                    float2 mTexel = _RegionMap_TexelSize.xy;
                    float2 mSize = max(_RegionMap_TexelSize.zw, float2(1.0, 1.0));
                    float2 mPix = IN.uv0 * mSize - 0.5;
                    float2 mFrac = frac(mPix);
                    float2 mBase = (floor(mPix) + 0.5) * mTexel;
                    half mb00 = SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, mBase, 0).b;
                    half mb10 = SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, mBase + float2(mTexel.x, 0.0), 0).b;
                    half mb01 = SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, mBase + float2(0.0, mTexel.y), 0).b;
                    half mb11 = SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, mBase + mTexel, 0).b;
                    half mbSmooth = lerp(lerp(mb00, mb10, (half)mFrac.x), lerp(mb01, mb11, (half)mFrac.x), (half)mFrac.y);

                    // Pitch-damped head-local horizontal shimmer (suppresses 85% of vertical pitch delta so nodding/looking up/down
                    // NEVER slides the highlight off the bangs, while yaw/light sweep gives gentle living glint!).
                    float3 vHoriz = SafeNormalize(viewDirWS - zzzHeadUpWS * (dot(viewDirWS, zzzHeadUpWS) * 0.88));
                    float3 lHoriz = SafeNormalize(l - zzzHeadUpWS * (dot(l, zzzHeadUpWS) * 0.88));
                    float3 hHoriz = SafeNormalize(vHoriz + lHoriz);
                    half viewShimmer = saturate(dot(n, hHoriz) * 0.5 + 0.5);

                    // Subtle native normal-map strand breakup only (ZERO procedural azimuth sine/sawtooth waves!).
                    half normalStrand = (bumpSample.r - 0.5h) * 0.06h + (bumpSample.g - 0.5h) * 0.04h;

                    // Razor-sharp hard-edge cel cutout with 1px fwidth anti-aliasing (no soft blurry gradient!).
                    half effThresh = clamp(_HairAnisoThresh - (viewShimmer - 0.5h) * 0.10h + normalStrand, 0.16h, 0.88h);
                    half celAA = clamp(fwidth(mbSmooth) * 1.15h, 0.012h, 0.055h);
                    half celRing = smoothstep(effThresh - celAA, effThresh + celAA, mbSmooth);
                    half coreThresh = min(0.92h, effThresh + 0.24h);
                    half celCore = smoothstep(coreThresh - celAA, coreThresh + celAA, mbSmooth);

                    // 4-hair-color luminance-adaptive cel palette calibrated directly against real in-game ZZZ captures:
                    half hairLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half isDarkHair  = 1.0h - smoothstep(0.06h, 0.22h, hairLuma);
                    half isLightHair = smoothstep(0.38h, 0.70h, hairLuma);
                    half isWhiteHair = smoothstep(0.64h, 0.84h, hairLuma);

                    // For light blonde & pure white hair: crisp delicate edge-framing tint along outer M.b margin so bright cel strokes pop!
                    if (isLightHair > 0.01h)
                    {
                        half marginBand = smoothstep(0.06h, 0.14h, mbSmooth) * (1.0h - celRing);
                        half3 lightMarginTint = lerp(half3(0.86h, 0.76h, 0.66h), half3(0.76h, 0.80h, 0.90h), isWhiteHair);
                        color *= lerp(half3(1.0h, 1.0h, 1.0h), lightMarginTint, marginBand * isLightHair * zzzIsHair * 0.65h);
                    }

                    // Jet-black hair (Miyabi / Ellen): sleek, restrained cool slate-steel cel highlight (matching in-game ZZZ contrast, never loud blue or grey wash!).
                    // Brown hair (Ye Shunguang): crisp warm honey-champagne cel stroke.
                    // Blonde / White hair (Alice / Mingxingjing): crisp champagne-ivory / diamond-white cel stroke.
                    half3 darkCelCol  = lerp(albedo.rgb * 0.72h + half3(0.024h, 0.032h, 0.044h), _HairAnisoColor.rgb * 0.095h, 0.32h);
                    half3 midCelCol   = lerp(albedo.rgb * 0.95h + half3(0.075h, 0.062h, 0.048h), _HairAnisoColor.rgb * 0.48h, 0.35h);
                    half3 lightCelCol = lerp(albedo.rgb * 0.65h + half3(0.16h, 0.15h, 0.14h), half3(1.0h, 1.0h, 1.0h), 0.62h);
                    half3 ringCol = lerp(lerp(midCelCol, darkCelCol, isDarkHair), lightCelCol, isLightHair) * _HairAnisoColor.rgb;
                    half3 coreCol = lerp(ringCol * 0.65h + half3(0.012h, 0.018h, 0.026h), half3(1.0h, 1.0h, 1.0h) * 0.45h, isLightHair);

                    half hairLit = lerp(0.52h, 1.0h, saturate(ramp * 0.85h + 0.15h)) * lerp(0.68h, 1.0h, castShadow);
                    half shimmerAmp = lerp(0.68h, 1.12h, viewShimmer);
                    half ringGain = lerp(0.76h, 0.72h, isLightHair) * lerp(1.0h, 0.86h, isDarkHair);
                    half coreGain = lerp(0.22h, 0.24h, isLightHair);

                    color += (ringCol * (celRing * ringGain) + coreCol * (celCore * coreGain)) * (zzzIsHair * hairLit * shimmerAmp * _HairAnisoStrength);
                }

                // ---- Hair specular: legacy texture-only path ----
                if (_HairSpecTexOn > 0.5h && _HairSpecStrength > 0.001h)
                {
                    float2 hairBaseUV = (_UseSpecularUV2 > 0.5h) ? IN.uv1 : IN.uv0;
                    float hairFlowWave = sin((hairBaseUV.x + hairBaseUV.y * 0.5) * 12.56637) * (float)_HairSpecAnisoFlow * 0.03;
                    float hairShift = clamp((viewDirWS.y - n.y * 0.25) * (float)_HairSpecViewShift, -0.18, 0.18) + hairFlowWave;
                    float2 hairSpecUV = float2(hairBaseUV.x, saturate(hairBaseUV.y + hairShift));
                    half3 hairSpecTex = SAMPLE_TEXTURE2D(_HairSpecTex, sampler_HairSpecTex, hairSpecUV).rgb;
                    half hairSpecMask = max(hairSpecTex.r, max(hairSpecTex.g, hairSpecTex.b));
                    hairSpecMask = (half)pow((float)saturate(hairSpecMask), clamp((float)_HairSpecAnisoSharpness / 64.0, 0.25, 4.0));
                    half hairNoV = pow(saturate(dot(n, viewDirWS)), 0.65h);
                    half hairNoL = saturate(dot(n, l));
                    half hairDrive = hairNoV * lerp(1.0h, hairNoL * 0.85h + 0.15h, (half)_HairSpecLightWeight) * lerp(0.35h, 1.0h, castShadow);
                    half3 hairRingTint = lerp(albedo.rgb * 1.55h + half3(0.14, 0.14, 0.16), mainLight.color.rgb, 0.52h);
                    color += hairRingTint * hairSpecMask * hairDrive * _HairSpecStrength;
                    // Soft secondary lobe from the same map (slightly offset V), energy gated by the legacy halo knob.
                    float2 hairHaloUV = float2(hairBaseUV.x, saturate(hairBaseUV.y + hairShift * 0.5 + 0.015));
                    half3 hairHaloTex = SAMPLE_TEXTURE2D(_HairSpecTex, sampler_HairSpecTex, hairHaloUV).rgb;
                    half hairHaloMask = max(hairHaloTex.r, max(hairHaloTex.g, hairHaloTex.b));
                    half hairHaloDrive = saturate(dot(n, viewDirWS)) * saturate(ndotl * 1.2h) * lerp(0.35h, 1.0h, castShadow);
                    color += hairRingTint * hairHaloMask * hairHaloDrive * (_HairSpecStrength * saturate(_HairSpecAnisoHalo) * 0.16h);
                }

                // ---- Emissive (global emission switch respected) ----
                if (_EmissiveIntensity > 0.001 && _PetEmissionOff < 0.5)
                {
                    color += _EmissiveColor.rgb * _EmissiveIntensity;
                }

                color = ApplySoftFilmicShoulder(color, _FilmicShoulder);
                return half4(color, outAlphaFinal);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct ShadowAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct ShadowVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            ShadowVaryings ShadowPassVertex(ShadowAttributes IN)
            {
                ShadowVaryings OUT;
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float3 nWS   = TransformObjectToWorldNormal(IN.normalOS);
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirWS = normalize(_LightPosition - posWS);
                #else
                    float3 lightDirWS = _LightDirection;
                #endif
                float4 posCS = TransformWorldToHClip(ApplyShadowBias(posWS, nWS, lightDirWS));
                #if UNITY_REVERSED_Z
                    posCS.z = min(posCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    posCS.z = max(posCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                OUT.positionCS = posCS;
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            half4 ShadowPassFragment(ShadowVaryings IN) : SV_TARGET
            {
                // Eye overlays / translucent layers must not cast solid shadow blobs.
                if ((_SpecialMode > 0.5h && _SpecialMode < 2.5h) || (_SpecialMode > 5.5h && _SpecialMode < 6.5h) || (_SpecialMode >= 4.5h && _SpecialMode < 5.5h))
                {
                    clip(-1.0);
                }
                if (_ZWrite < 0.5 || _Cutoff > 0.001)
                {
                    half alpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).a * _BaseColor.a;
                    clip(alpha - max(0.38h, _Cutoff));
                }
                return 0;
            }
            ENDHLSL
        }

        Pass
        {
            Name "Outline"
            Tags { "LightMode"="OutlinePass" }
            Cull Front
            ZWrite On
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vertOutline
            #pragma fragment fragOutline

            struct OutlineAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct OutlineVaryings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float3 positionWS  : TEXCOORD2;
            };

            OutlineVaryings vertOutline(OutlineAttributes IN)
            {
                OutlineVaryings OUT;
                float3 posOS = IN.positionOS.xyz;
                float3 extrudeN = SafeNormalize(IN.normalOS);
                float3 posWS = TransformObjectToWorld(posOS);
                OUT.positionWS = posWS;
                OUT.normalWS = TransformObjectToWorldNormal(extrudeN);

                float camDist = length(_WorldSpaceCameraPos.xyz - posWS);
                float width = _OutlineWidth;
                posOS += extrudeN * width;
                OUT.positionHCS = TransformObjectToHClip(posOS);
                OUT.uv = IN.uv;

                // v22.8 Fix1: camera-distance compensation, screen-pixel floor, small z bias.
                // NDC spans 2.0 over _ScaledScreenParams.xy, so a pixel delta must be converted PER AXIS:
                // (2.0 / _ScaledScreenParams.x, 2.0 / _ScaledScreenParams.y). The old 2.0 / y denominator
                // squeezed horizontal expansion by width/height (0.703 at 1440x2048).
                if (_OutlineWidth > 0.0)
                {
                    float4 centerHCS = TransformObjectToHClip(posOS - extrudeN * width);
                    float2 centerUV = centerHCS.xy / max(centerHCS.w, 1e-5);
                    float2 edgeUV = OUT.positionHCS.xy / max(OUT.positionHCS.w, 1e-5);
                    float2 deltaPx = (edgeUV - centerUV) * _ScaledScreenParams.xy * 0.5;
                    float pxLen = length(deltaPx);
                    float distComp = clamp(camDist / 2.2, 0.45, 1.48);
                    float maxPx = (_OutlineAdaptive > 0.5h) ? max(_OutlineMinPixels, (float)_OutlineMaxPixels) : 12.0;
                    float targetPx = clamp(max(pxLen * distComp, _OutlineMinPixels), _OutlineMinPixels, maxPx);
                    float2 dirPx = (pxLen > 1e-4) ? (deltaPx / pxLen) : float2(0.0, 1.0);
                    float2 expandPx = (targetPx - pxLen) * dirPx;
                    OUT.positionHCS.xy += expandPx * (2.0 * OUT.positionHCS.w / max(_ScaledScreenParams.xy, float2(1.0, 1.0)));
                    float zBias = 0.00012 * OUT.positionHCS.w;
                    #if defined(UNITY_REVERSED_Z)
                        OUT.positionHCS.z -= zBias;
                    #else
                        OUT.positionHCS.z += zBias;
                    #endif
                }
                return OUT;
            }

            half4 fragOutline(OutlineVaryings IN) : SV_Target
            {
                half3 outlineRGB = _OutlineColor.rgb;
                if (_RegionPaletteLinear > 0.5h)
                {
                    // Per-region outline colour (UV0 => _RegionMap.r); falls back to _OutlineColor when unauthored.
                    half rr = SAMPLE_TEXTURE2D(_RegionMap, sampler_RegionMap, IN.uv).r;
                    float rid = (float)AnimeRegionIdFromR(rr);
                    half3 regOutline = AnimePick5(rid, _OutlineColor0.rgb, _OutlineColor1.rgb, _OutlineColor2.rgb, _OutlineColor3.rgb, _OutlineColor4.rgb);
                    if (dot(regOutline, regOutline) > 1e-6h) outlineRGB = regOutline;
                }
                // v22.9: BaseColor HSV darkened & saturated adaptive anime ink outline (no muddy dead-black lines).
                if (_OutlineAdaptive > 0.5h)
                {
                    half3 baseCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, TRANSFORM_TEX(IN.uv, _BaseMap)).rgb * _BaseColor.rgb;
                    half3 hsv = AnimeRgbToHsv(baseCol);
                    // Boost chroma so skin->warm terracotta, gold->deep amber, pink->deep rose; keep white/grey crisp cool ink.
                    hsv.y = saturate(hsv.y * 1.42h + 0.12h * step(0.06h, hsv.y));
                    hsv.z = clamp(hsv.z * 0.28h + 0.025h, 0.035h, 0.40h);
                    half3 adaptiveInk = AnimeHsvToRgb(hsv);
                    // Subtle cool-lavender tint on near-achromatic bright cloth/white hair so outlines never look brownish-grey.
                    half isAchromaticLight = (1.0h - smoothstep(0.05h, 0.20h, hsv.y)) * smoothstep(0.45h, 0.85h, max(baseCol.r, max(baseCol.g, baseCol.b)));
                    adaptiveInk = lerp(adaptiveInk, half3(0.24h, 0.23h, 0.30h), isAchromaticLight * 0.55h);
                    outlineRGB = lerp(outlineRGB, adaptiveInk, saturate(_OutlineAlbedoBlend));
                }
                // v22.8 Fix1: the old outlineMask varying was always 1.0 -> fwidth(1)=0 -> edge=1 -> the
                // "analytic AA" was dead code. Replace it with a real soft outer fringe: the extruded
                // backface turns grazing (NdotV -> 0) at its outer silhouette, so fade alpha there.
                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half outlineNdotV = saturate(abs(dot(nWS, vWS)));
                half softEdge = smoothstep(0.0h, max(0.02h, (half)_OutlineSoftEdge), outlineNdotV);
                // Alpha stays the global _OutlineColor.a * soft coverage (region outline entries are RGB only).
                return half4(outlineRGB, _OutlineColor.a * softEdge);
            }
            ENDHLSL
        }

        Pass
        {
            Name "EyeThroughHair"
            Tags { "LightMode"="ZzzEyeThroughHair" }
            Cull Back
            ZWrite Off
            ZTest Greater
            // RGB blends softly over bangs; Alpha is Zero One so transparent desktop background Alpha is 100% untouched!
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            Stencil
            {
                Ref 16
                ReadMask 16
                Comp Equal
            }

            HLSLPROGRAM
            #pragma vertex vertEyeThrough
            #pragma fragment fragEyeThrough

            struct EyeThroughAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct EyeThroughVaryings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float3 positionWS  : TEXCOORD2;
            };

            EyeThroughVaryings vertEyeThrough(EyeThroughAttributes IN)
            {
                EyeThroughVaryings OUT;
                float3 posOS = IN.positionOS.xyz;
                OUT.positionHCS = TransformObjectToHClip(posOS);
                OUT.positionWS = TransformObjectToWorld(posOS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            half4 fragEyeThrough(EyeThroughVaryings IN) : SV_Target
            {
                if (_EyeThroughAlpha <= 0.001h) clip(-1.0);

                // Strictly front-facing guard using BOTH face forward axis & surface normal
                // so eyebrows, lashes, and mouth-cavity interior NEVER bleed through back-of-head hair!
                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half headFront = 1.0h;
                if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                    headFront = smoothstep(0.08h, 0.32h, (half)dot(normalize(_FaceHeadFwdWS.xyz), vWS));
                half frontFacing = smoothstep(0.12h, 0.38h, (half)dot(nWS, vWS)) * headFront;
                if (frontFacing <= 0.001h) clip(-1.0);

                half4 texCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;
                clip(texCol.a - 0.15h);

                half3 outRgb = texCol.rgb;
                half outAlpha = saturate(texCol.a) * saturate(_EyeThroughAlpha) * frontFacing;

                // For Eye iris/sclera (_SpecialMode == 3): softly suppress bright white sclera behind bangs
                // while keeping crisp dark lashes & colorful iris clearly readable through hair!
                if (_SpecialMode >= 2.5h && _SpecialMode < 3.5h)
                {
                    half maxC = max(outRgb.r, max(outRgb.g, outRgb.b));
                    half minC = min(outRgb.r, min(outRgb.g, outRgb.b));
                    half chroma = maxC - minC;
                    half luma = dot(outRgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half scleraMask = smoothstep(0.32h, 0.65h, luma) * (1.0h - smoothstep(0.06h, 0.18h, chroma));
                    outAlpha *= lerp(1.0h, 1.0h - saturate(_EyeThroughDesat), scleraMask);
                }
                // For characters whose eyebrows are baked on Face (_SpecialMode == 4 + _EyeThroughDesat > 0.5, e.g. Ellen):
                // reveal ONLY dark painted eyebrow/lash strokes behind bangs, suppressing pale skin completely!
                else if (_SpecialMode >= 3.5h && _SpecialMode < 4.5h && _EyeThroughDesat > 0.5h)
                {
                    half faceLuma = dot(outRgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half darkStrokeMask = 1.0h - smoothstep(0.18h, 0.34h, faceLuma);
                    outAlpha *= darkStrokeMask;
                    if (outAlpha <= 0.005h) clip(-1.0);
                }

                return half4(outRgb, outAlpha);
            }
            ENDHLSL
        }
    }
}
