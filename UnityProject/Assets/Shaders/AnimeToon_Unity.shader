Shader "DeskPet/AnimeToon_Unity"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1,1,1,1)
        _BumpMap ("Normal", 2D) = "bump" {}
        _RampMap ("Ramp", 2D) = "white" {}
        _DetailMap ("Detail Lace", 2D) = "black" {}
        _DetailMask ("Detail Mask", 2D) = "white" {}
        _BaseTiling ("Base Tiling", Float) = 1.0
        _DetailStrength ("Detail Strength", Range(0,1)) = 0
        _NormalStrength ("Normal Strength", Range(0,1)) = 0
        _MaskStrength ("RMO Strength", Range(0,1)) = 0
        _RampStrength ("Ramp Strength", Range(0,1)) = 0
        _RampIndiStrength ("Ramp Indirect Strength", Range(0,1)) = 0
        _SpecStrength ("Specular Strength", Range(0,3)) = 1.0
        _RimStrength ("Rim Light Strength", Range(0,1)) = 0
        _RimPower ("Rim Light Power", Range(0.5,12)) = 3.8
        _RimColor ("Rim Light Color", Color) = (0.98, 0.96, 1.0, 1)
        _MaskMap ("Mask / LightMap", 2D) = "white" {}
        _ShadowColor ("Shadow Color", Color) = (0.76, 0.72, 0.78, 1)
        _ShadowThreshold ("Shadow Threshold", Range(0, 1)) = 0.48
        _ShadowSmooth ("Shadow Smoothness", Range(0.001, 0.2)) = 0.04
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _OutlineWidth ("Outline Width", Range(0, 0.01)) = 0.002
        _OutlineColor ("Outline Color", Color) = (0.18, 0.14, 0.16, 1)
        _UseSmoothOutline ("Use Smooth Normal Outline", Float) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendAlpha ("Dst Blend Alpha", Float) = 10
        _SpecialMode ("Special Mode (0=Toon,1=EyeAdd,2=EyeMul,3=EyeIris,4=FlatFace,5=VeilLace)", Float) = 0
        _EyeAddClipV ("Eye Add Clip V (1=Off)", Range(0, 1)) = 1.0
        _UseStockingFalloff ("Use Stocking Falloff", Float) = 0
        _StockingMode ("Stocking Mode (0=GenericFresnel,1=ColorOrDarkStocking,2=WhiteStocking)", Float) = 0
        _StockingFalloffPower ("Stocking Falloff Power", Range(0.1, 8.0)) = 1.5
        _StockingCenterColor ("Stocking Center Color", Color) = (1, 1, 1, 1)
        _StockingFalloffColor ("Stocking Falloff Color", Color) = (0.3, 0.3, 0.3, 1)
        // v22.6 WS4: white-stocking leg-only gate (0=off; >0.5 -> multiply the _StockingMode>1.5 branch by _DetailMask.r)
        _StockingLegMask ("White Stocking Leg Mask (0=off, >0.5 uses _DetailMask.r)", Float) = 0
        _ZzzTightsLift ("ZZZ Dark Tights Skin-Through Lift", Range(0, 1)) = 0
        _ZzzTightsRegion ("ZZZ Tights Region Index (0-4, -1=luma fallback)", Float) = -1
        _GlitterRimIntensity ("Glitter Rim Intensity", Range(0, 2)) = 0
        _GlitterRimFalloff ("Glitter Rim Falloff", Range(0.5, 16)) = 4.0
        _BlendTex ("Blend / SDF Mask (GF2: face SDF / hair spec)", 2D) = "white" {}
        _UseBlendTex ("Use Blend Tex", Float) = 0
        _FaceShadowStrength ("Face SDF Shadow Strength", Range(0, 1)) = 0
        _FaceShadowSmooth ("Face SDF Shadow Smoothness", Range(0.001, 0.25)) = 0.05
        _FaceSpecStrength ("Face SDF Highlight Strength", Range(0, 1)) = 0
        _HairSpecStrength ("Hair Angel Ring Strength", Range(0, 1.5)) = 0
        _HairSpecViewShift ("Hair Angel Ring View Shift", Range(-1, 1)) = 0.1
        _HairSpecLightWeight ("Hair Angel Ring NoL Weight", Range(0, 1)) = 0.5
        _UseSpecularUV2 ("Use Hair Specular UV2", Float) = 0
        _ReceiveShadowStrength ("Receive Shadow Strength", Range(0, 1)) = 0.72
        _FaceReceiveShadow ("Face Receive Shadow Strength", Range(0, 1)) = 0.34
        _EnvReflStrength ("Studio IBL Reflection Strength", Range(0, 2)) = 0.85
        _EmissiveColor ("Emissive Color", Color) = (0, 0, 0, 1)
        _EmissiveIntensity ("Emissive Intensity", Range(0, 4)) = 0
        _FilmicShoulder ("Filmic Highlight Shoulder", Range(0, 1)) = 0.85
        // P4：原包 GFL2 uber 晶体/礼服材质数据驱动（zuanshi*_matcap_d + *_vol_d / cloth6_dt + gitter）
        _MatcapTex ("Matcap Crystal", 2D) = "black" {}
        _MatcapNormalTex ("Matcap Normal", 2D) = "bump" {}
        _UseMatcapRef ("Use Matcap Ref", Float) = 0
        _MatcapIntensity ("Matcap Intensity", Float) = 0
        _MatcapRimPower ("Matcap Rim Power", Range(0.05, 8)) = 1
        _MatcapNormalStrength ("Matcap Normal Strength", Range(0, 2)) = 0
        _ReflectionIntensity ("Reflection Intensity", Float) = 0
        _ReflectionFresnelF0 ("Reflection Fresnel F0", Float) = 0
        _UseVolumetricEffect ("Use Volumetric Effect", Float) = 0
        _InsideColorBias ("Inside Color Bias", Range(-1, 2)) = 0.5
        _InsideColorContrast ("Inside Color Contrast", Range(0, 4)) = 1
        _InsideHeightBias ("Inside Height Bias", Range(-1, 2)) = 0
        _InsideHeightContrast ("Inside Height Contrast", Range(0, 4)) = 1
        _InsideBaseColor ("Inside Base Color", Color) = (1, 1, 1, 1)
        _BaseInsideLerp ("Base Inside Lerp", Float) = 0
        _UseDetailMap ("Use Cloth Detail", Float) = 0
        _DetailAlbedo ("Cloth Detail Albedo", 2D) = "black" {}
        _DetailNormalRM ("Cloth Detail Normal", 2D) = "bump" {}
        _DetailAlbedoIntensity ("Detail Albedo Intensity", Range(0, 2)) = 1
        _DetailNormalIntensity ("Detail Normal Intensity", Range(0, 2)) = 0
        _UseGlitterMap ("Use Glitter Map", Float) = 0
        _GlitterMap ("Glitter Map", 2D) = "black" {}
        _GlitterSpecIntensity ("Glitter Spec Intensity", Float) = 0
        _GlitterDensity ("Glitter Density", Range(0, 1)) = 1
        _VeilTulleFloor ("Veil Tulle Alpha Floor", Range(0, 0.5)) = 0.14
        _VeilFresnelAlpha ("Veil Fresnel Alpha", Range(0, 0.5)) = 0.18
        _VeilTulleScale ("Veil Tulle Alpha Scale", Range(0, 1.5)) = 0.72
        _WetGloss ("Wet / Oil Clearcoat Gloss", Range(0, 1.5)) = 0
        [Enum(Off,0,On,1)] _ForceOpaqueAlpha ("Force Opaque Alpha", Float) = 0
        // v22.1: non-GFL2 solid-alpha gate. MaterialBinder enables this ONLY for truly opaque/cutout
        // materials (ZWrite=1, not transparent, not eye overlay/veil); clip() still runs for cutout.
        [Enum(Off,0,On,1)] _SolidAlphaFix ("Solid Alpha Fix (non-GFL2 opaque/cutout)", Float) = 0
        // v22.4: opt-in opacity gain for soft alpha-blended materials (WuWa 1311 tail; default 1 = unchanged).
        _AlphaOpacityGain ("Alpha Opacity Gain", Range(0, 2)) = 1.0
        // v22.5: WuWa 1311 tail alpha finish (opt-in; defaults 0 => legacy result). Set only via material overrides.
        _TailAlphaFloor ("Tail Alpha Floor", Range(0, 0.6)) = 0.0
        _TailFresnelGain ("Tail Fresnel Edge Gain", Range(0, 1)) = 0.0
        _TailFresnelPower ("Tail Fresnel Edge Power", Range(0.5, 8)) = 2.2
        [Enum(Legacy,0,WuWa5Row,1,ZZZ5Region,2)] _RampMode ("Ramp Mode", Float) = 0
        _RampV ("Ramp Row V", Range(0,1)) = 0.1
        _RegionMap ("ZZZ Region Map (R=id)", 2D) = "black" {}
        _RegionSmoothness ("Region 0 Smoothness", Range(0.001,0.25)) = 0.05
        _RegionSmoothness1 ("Region 1 Smoothness", Range(0.001,0.25)) = 0.05
        _RegionSmoothness2 ("Region 2 Smoothness", Range(0.001,0.25)) = 0.05
        _RegionSmoothness3 ("Region 3 Smoothness", Range(0.001,0.25)) = 0.05
        _RegionSmoothness4 ("Region 4 Smoothness", Range(0.001,0.25)) = 0.05
        _RegionBias ("Region Normal B Bias Weight", Range(0,1)) = 0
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
        _ShadowLutTex ("Endfield 3D LUT (32x32x32 packed)", 2D) = "white" {}
        _ShadowLutSize ("Endfield LUT Size", Float) = 32
        [Enum(Q11p,0,Flipped,1)] _ShadowLutFlipV ("Endfield LUT Flip V", Float) = 0
        _ShadowLutStrength ("Endfield LUT Strength", Range(0,1)) = 0
        // v22.1 Endfield native gloss + spec-ramp (reference A_55 L292-298). Opt-in; 0 for all non-Endfield.
        _EndfieldParamOn ("Endfield Native Param/SpecRamp (0=off)", Float) = 0
        _EndfieldEmissionOn ("Endfield Native Emission Map (0=off)", Float) = 0
        _EndfieldHairSplitOn ("Endfield Hair Split Normal (0=off)", Float) = 0
        _EndfieldSatLift ("Endfield Reference Saturation Lift (0=off)", Float) = 0
        [Enum(Legacy,0,Approx,1,ApproxFlippedX,2,EndfieldNative,3)] _FaceSdfMode ("Face SDF Mode (1=approx, 2=approx flip X, 3=Endfield native RG)", Float) = 0
        // v22.4 Endfield: black-tights leg mask / skin-through (opt-in, 0 = legacy identical) and plastic-highlight soften.
        _EndfieldTightsLift ("Endfield Black-Tights Skin-Through (0=off)", Range(0,1)) = 0
        _EndfieldPlasticSoften ("Endfield Plastic Highlight Soften (0=off)", Range(0,1)) = 0
        // v21 Worker1: optional Gakumas native colour maps (all default 0 => legacy identical; GFL2 forced 0 in MaterialBinder)
        _ShadeMap ("Gakumas Shade Map", 2D) = "white" {}
        _HighlightMap ("Gakumas Highlight Map", 2D) = "white" {}
        _ShadeMapStrength ("Gakumas Shade Map Strength", Range(0,1)) = 0
        _HighlightMapStrength ("Gakumas Highlight Map Strength", Range(0,2)) = 0
        // v21 Worker1: ZZZ opt-ins (default 0 = v20 behaviour)
        _PaletteDecodeSrgb ("ZZZ Palette sRGB Decode", Range(0,1)) = 0
        _RegionSpecTint ("ZZZ Region Spec Tint", Range(0,1)) = 0
        _RegionRimTint ("ZZZ Region Rim Tint", Range(0,1)) = 0
        _EyeIrisDepth ("ZZZ Eye Iris Depth", Range(0,1)) = 0
        // v22 ZZZ eye opt-ins (default 0 = exact v21 behaviour; set only in ZZZ eye material overrides)
        _ZzzEyeScleraFix ("ZZZ Eye Sclera Fix (Opaque + Clean White)", Range(0,1)) = 0
        _ZzzEyeCyanMute ("ZZZ Eye Cyan Highlight Mute", Range(0,1)) = 0
        // v22.3 ZZZ eye overlay split (reconstructed; GLB COLOR_0 style nibbles are absent — see temp/v223/zzz/REPORT.md)
        _ZzzEyeHl ("ZZZ Eye Highlights (premultiplied overlay)", Range(0,1)) = 0
        _ZzzEyeHlStrength ("ZZZ Eye Highlights Opacity", Range(0,1)) = 0.6
        _ZzzEyeShadow ("ZZZ Eye Shadow Overlay", Range(0,1)) = 0
        _ZzzEyeShadowStrength ("ZZZ Eye Shadow Strength", Range(0,1)) = 0.45
        _ZzzEyeShadowTint ("ZZZ Eye Shadow Tint", Color) = (0.24, 0.2, 0.28, 1)
        // v22.7 WS1: opt-in procedural hair angel ring / ZZZ 4-layer tights / ZZZ eye spirit / warm shadow.
        _HairSpecAnisoSharpness ("Hair Aniso Sharpness", Range(4, 256)) = 64
        _HairSpecAnisoHalo ("Hair Aniso Halo", Range(0, 1)) = 0.35
        _HairSpecAnisoFlow ("Hair Aniso Flow", Range(-1, 1)) = 0
        _ZzzTightsCoolColor ("ZZZ Tights Cool Color", Color) = (0.105, 0.120, 0.155, 1)
        _ZzzTightsWarmColor ("ZZZ Tights Warm Skin", Color) = (0.36, 0.22, 0.18, 1)
        _ZzzTightsWarmth ("ZZZ Tights Warmth", Range(0, 1)) = 0.35
        _ZzzTightsWarmPower ("ZZZ Tights Warm Power", Range(0.5, 4)) = 1.4
        _ZzzTightsEdgeColor ("ZZZ Tights Edge Color", Color) = (0.018, 0.022, 0.032, 1)
        _ZzzTightsEdgeGain ("ZZZ Tights Edge Gain", Range(0, 1)) = 0.65
        _ZzzTightsEdgePower ("ZZZ Tights Edge Power", Range(0.5, 8)) = 2.4
        _ZzzTightsNylonColor ("ZZZ Tights Nylon Color", Color) = (0.45, 0.49, 0.58, 1)
        _ZzzTightsNylonStrength ("ZZZ Tights Nylon Strength", Range(0, 1)) = 0.10
        _ZzzTightsNylonCenter ("ZZZ Tights Nylon Center", Range(0, 1)) = 0.54
        _ZzzTightsNylonSoftness ("ZZZ Tights Nylon Softness", Range(0.05, 1)) = 0.42
        _ZzzEyeArc ("ZZZ Eye Lower Iris Arc", Range(0, 1)) = 0
        _ZzzEyeLid ("ZZZ Eye Upper Lid Shadow", Range(0, 1)) = 0
        _ZzzEyeLidCenter ("ZZZ Eye Lid Center", Range(-0.5, 0.5)) = -0.13
        _ZzzEyeLidSoft ("ZZZ Eye Lid Softness", Range(0.02, 0.5)) = 0.19
        _ZzzEyeGlint2 ("ZZZ Eye Soft Glint 2", Range(0, 1)) = 0
        _WarmShadowStrength ("Warm Shadow Strength", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }

        // 统一在 SubShader 级声明完全一致的 UnityPerMaterial CBUFFER，满足 SRP Batcher 跨 Pass 布局一致要求（修复 D4）
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Common/ClothDelta.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half4 _ShadowColor;
            half _ShadowThreshold;
            half _ShadowSmooth;
            half _Cutoff;
            half _ZWrite;
            half _NormalStrength, _MaskStrength, _RampStrength, _RampIndiStrength;
            half _SpecStrength, _RimStrength, _RimPower;
            half4 _RimColor;
            half _BaseTiling, _DetailStrength;
            half _SpecialMode;
            half _EyeAddClipV;
            half _UseStockingFalloff;
            half _StockingMode;
            half _StockingFalloffPower;
            half4 _StockingCenterColor;
            half4 _StockingFalloffColor;
            half _StockingLegMask;
            half _ZzzTightsLift;
            half _ZzzTightsRegion;
            half _GlitterRimIntensity;
            half _GlitterRimFalloff;
            half _UseBlendTex;
            half _FaceShadowStrength;
            half _FaceShadowSmooth;
            half _FaceSpecStrength;
            half _HairSpecStrength;
            half _HairSpecViewShift;
            half _HairSpecLightWeight;
            half _UseSpecularUV2;
            half _ReceiveShadowStrength;
            half _FaceReceiveShadow;
            half _EnvReflStrength;
            half4 _EmissiveColor;
            half _EmissiveIntensity;
            half _FilmicShoulder;
            half _UseMatcapRef, _MatcapIntensity, _MatcapRimPower, _MatcapNormalStrength;
            half _ReflectionIntensity, _ReflectionFresnelF0;
            half _UseVolumetricEffect;
            half _InsideColorBias, _InsideColorContrast, _InsideHeightBias, _InsideHeightContrast;
            half4 _InsideBaseColor;
            half _BaseInsideLerp;
            half _UseDetailMap, _DetailAlbedoIntensity, _DetailNormalIntensity;
            half _UseGlitterMap, _GlitterSpecIntensity, _GlitterDensity;
            half _VeilTulleFloor, _VeilFresnelAlpha, _VeilTulleScale;
            half _WetGloss;
            float _OutlineWidth;
            half4 _OutlineColor;
            half _UseSmoothOutline;
            half _ForceOpaqueAlpha;
            half _SolidAlphaFix;
            half _AlphaOpacityGain;
            half _TailAlphaFloor, _TailFresnelGain, _TailFresnelPower;
            half _RampMode, _RampV, _RegionSmoothness;
            half _RegionSmoothness1, _RegionSmoothness2, _RegionSmoothness3, _RegionSmoothness4;
            half _RegionBias;
            half4 _ShadowColor0;
            half4 _ShadowColor1;
            half4 _ShadowColor2;
            half4 _ShadowColor3;
            half4 _ShadowColor4;
            half4 _ShallowColor0;
            half4 _ShallowColor1;
            half4 _ShallowColor2;
            half4 _ShallowColor3;
            half4 _ShallowColor4;
            half _ShadowLutSize, _ShadowLutFlipV, _ShadowLutStrength;
            half _EndfieldParamOn, _EndfieldEmissionOn, _EndfieldHairSplitOn, _EndfieldSatLift;
            half _FaceSdfMode;
            half _EndfieldTightsLift, _EndfieldPlasticSoften;
            half _ShadeMapStrength, _HighlightMapStrength;
            half _PaletteDecodeSrgb, _RegionSpecTint, _RegionRimTint, _EyeIrisDepth;
            half _ZzzEyeScleraFix, _ZzzEyeCyanMute;
            half _ZzzEyeHl, _ZzzEyeHlStrength, _ZzzEyeShadow, _ZzzEyeShadowStrength;
            half4 _ZzzEyeShadowTint;
            // v22.7 WS1: procedural hair angel ring + ZZZ tights 4-layer + ZZZ eye spirit + warm shadow.
            half _HairSpecAnisoSharpness;
            half _HairSpecAnisoHalo;
            half _HairSpecAnisoFlow;
            half4 _ZzzTightsCoolColor;
            half4 _ZzzTightsWarmColor;
            half _ZzzTightsWarmth;
            half _ZzzTightsWarmPower;
            half4 _ZzzTightsEdgeColor;
            half _ZzzTightsEdgeGain;
            half _ZzzTightsEdgePower;
            half4 _ZzzTightsNylonColor;
            half _ZzzTightsNylonStrength;
            half _ZzzTightsNylonCenter;
            half _ZzzTightsNylonSoftness;
            half _ZzzEyeArc;
            half _ZzzEyeLid;
            half _ZzzEyeLidCenter;
            half _ZzzEyeLidSoft;
            half _ZzzEyeGlint2;
            half _WarmShadowStrength;
        CBUFFER_END
        // P0-fix：Face SDF 朝向轴（C# PetCharacterManager 按 Head_M 骨朝向逐帧写世界空间向量；零向量回退原 root 轴）
        float4 _FaceHeadFwdWS;
        float4 _FaceHeadRightWS;
        // v22.4: 全局自发光开关（DesktopPrefs.SetEmission -> Shader.SetGlobalFloat）。默认 0=正常，
        // 1=关闭；若未初始化则为 0，保持既有渲染。不新增任何 sampler。
        float _PetEmissionOff;
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            // 透明桌宠窗口必须分离 Alpha 混合（修复 D5）：
            // 默认 RGB=SrcAlpha/OneMinusSrcAlpha、Alpha=One/OneMinusSrcAlpha；
            // 眼部叠加层可通过 _SrcBlend/_DstBlend 切到 Additive(One,One) 或 Multiply(DstColor,Zero) 同时 Alpha 保持 (Zero,One)。
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ USE_CLOTH_DELTA
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                float2 uv1        : TEXCOORD1;
                uint vertexID     : SV_VertexID;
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

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            TEXTURE2D(_BumpMap); SAMPLER(sampler_BumpMap);
            TEXTURE2D(_MaskMap); SAMPLER(sampler_MaskMap);
            TEXTURE2D(_RampMap); SAMPLER(sampler_RampMap);
            TEXTURE2D(_DetailMap); SAMPLER(sampler_DetailMap);
            TEXTURE2D(_DetailMask); SAMPLER(sampler_DetailMask);
            TEXTURE2D(_BlendTex); SAMPLER(sampler_BlendTex);
            TEXTURE2D(_MatcapTex); SAMPLER(sampler_MatcapTex);
            TEXTURE2D(_MatcapNormalTex); SAMPLER(sampler_MatcapNormalTex);
            TEXTURE2D(_DetailAlbedo); SAMPLER(sampler_DetailAlbedo);
            TEXTURE2D(_DetailNormalRM); SAMPLER(sampler_DetailNormalRM);
            TEXTURE2D(_GlitterMap); SAMPLER(sampler_GlitterMap);
            TEXTURE2D(_RegionMap); SAMPLER(sampler_RegionMap);
            TEXTURE2D(_ShadowLutTex); SAMPLER(sampler_ShadowLutTex);
            TEXTURE2D(_ShadeMap);
            TEXTURE2D(_HighlightMap);

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posOS = ApplyClothDelta(IN.vertexID, IN.positionOS.xyz);
                OUT.positionHCS = TransformObjectToHClip(posOS);
                OUT.positionWS = TransformObjectToWorld(posOS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.uv0 = IN.uv;
                OUT.uv1 = IN.uv1;
                return OUT;
            }

            // 轻量解析三灯棚拍环境反射（零 Cubemap 显存开销），模拟少前2整备室顶棚柔光箱 + 侧轮廓灯 + 暖补光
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

            // 透明窗无 HDR 后处理时的柔和高光肩部曲线（<=0.86 严格恒等，>=0.86 C1 连续防死白削波，零影响 Alpha）
            half3 ApplySoftFilmicShoulder(half3 col, half strength)
            {
                if (strength <= 0.001h) return col;
                const half knee = 0.86h;
                const half headroom = 0.14h;
                half3 over = max(col - knee, 0.0h);
                half3 rolled = min(col, knee) + (headroom * over) / (over + headroom);
                return lerp(col, rolled, strength);
            }

            // v20：逐通道 sRGB <-> Linear（避免向量 ternary 在部分 D3D 编译器上的问题）
            half AnimeSrgbToLinearChannel(half c)
            {
                c = saturate(c);
                return c <= 0.04045h ? (c / 12.92h) : pow((c + 0.055h) / 1.055h, 2.4h);
            }

            half3 AnimeSrgbToLinear(half3 c)
            {
                return half3(AnimeSrgbToLinearChannel(c.r), AnimeSrgbToLinearChannel(c.g), AnimeSrgbToLinearChannel(c.b));
            }

            half AnimeLinearToSrgbChannel(half c)
            {
                c = saturate(c);
                return c <= 0.0031308h ? (c * 12.92h) : (1.055h * pow(c, 1.0h / 2.4h) - 0.055h);
            }

            half3 AnimeLinearToSrgb(half3 c)
            {
                return half3(AnimeLinearToSrgbChannel(c.r), AnimeLinearToSrgbChannel(c.g), AnimeLinearToSrgbChannel(c.b));
            }

            // v20：ZZZ 5 区离散选择器（避免动态索引/数组）
            half3 AnimePick5(float idx, half3 c0, half3 c1, half3 c2, half3 c3, half3 c4)
            {
                if (idx < 0.5) return c0;
                if (idx < 1.5) return c1;
                if (idx < 2.5) return c2;
                if (idx < 3.5) return c3;
                return c4;
            }

            // v21 Endfield: _ShadowLutTex is a skin/cloth COLOUR LUT on BASE COLOUR (not a final-image grade).
            // Same 32^3 packing and flip convention as v20; caller applies the result to the shadow band only.
            half3 AnimeShadowLutAlbedo(half3 albedoLinear)
            {
                float n = max((float)_ShadowLutSize, 2.0);
                float3 enc = AnimeLinearToSrgb(saturate(albedoLinear)) * (n - 1.0);
                float b0 = floor(enc.b);
                float b1 = min(b0 + 1.0, n - 1.0);
                float v = (_ShadowLutFlipV > 0.5h) ? ((enc.g + 0.5) / n) : (1.0 - (enc.g + 0.5) / n);
                float3 l0 = SAMPLE_TEXTURE2D_LOD(_ShadowLutTex, sampler_ShadowLutTex, float2((b0 * n + enc.r + 0.5) / (n * n), v), 0).rgb;
                float3 l1 = SAMPLE_TEXTURE2D_LOD(_ShadowLutTex, sampler_ShadowLutTex, float2((b1 * n + enc.r + 0.5) / (n * n), v), 0).rgb;
                return AnimeSrgbToLinear(lerp(l0, l1, enc.b - b0));
            }

            half4 frag(Varyings IN, half facing : VFACE) : SV_Target
            {
                // _SpecialMode == 5: 婚纱薄纱/蕾丝模式（高倍平铺微网底纱 + 2048px 蕾丝刺绣 _DetailMap + 波浪边缘 _DetailMask + 双面柔光）
                if (_SpecialMode >= 4.5 && _SpecialMode < 5.5)
                {
                    float tiling = max(1.0, (float)_BaseTiling);
                    half4 tulle = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv * tiling) * _BaseColor;
                    half veilMask = 1.0;
                    half4 detail = half4(0.0, 0.0, 0.0, 0.0);
                    if (_DetailStrength > 0.5)
                    {
                        veilMask = SAMPLE_TEXTURE2D(_DetailMask, sampler_DetailMask, IN.uv).r;
                        detail = SAMPLE_TEXTURE2D(_DetailMap, sampler_DetailMap, IN.uv);
                    }

                    // 微网底纱柔化透明度（保持丝绸通透薄纱质感），叠加清晰白色刺绣蕾丝花边
                    half tulleAlpha = (_DetailStrength > 0.5 ? saturate(tulle.a * _VeilTulleScale + _VeilTulleFloor) : tulle.a) * veilMask;
                    half laceAlpha = detail.a * veilMask;
                    half outAlpha = saturate(max(tulleAlpha, laceAlpha));
                    clip(outAlpha - 0.012);

                    half3 baseRgb = lerp(tulle.rgb, detail.rgb, saturate(laceAlpha * 1.2));
                    float3 nVeil = SafeNormalize(IN.normalWS) * (facing < 0.0 ? -1.0 : 1.0);
                    Light lightVeil = GetMainLight();
                    float ndotlVeil = dot(nVeil, normalize(lightVeil.direction)) * 0.5 + 0.5;
                    float3 viewDir = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    float ndotv = saturate(abs(dot(nVeil, viewDir)));
                    // 通用薄纱明暗与边缘柔光：由材质自身颜色（baseRgb = _BaseMap * _BaseColor）驱动，同时兼容白婚纱、黑纱与彩色透明外套
                    half veilLuma = dot(baseRgb, half3(0.2126, 0.7152, 0.0722));
                    half3 veilDarkTint = lerp(half3(0.74, 0.75, 0.80), half3(0.91, 0.92, 0.96), saturate(veilLuma * 1.4));
                    half3 veilShade = lerp(veilDarkTint, half3(1.02, 1.02, 1.04), smoothstep(0.10, 0.90, ndotlVeil));
                    half fresnel = pow(1.0 - ndotv, 2.2);
                    half3 veilRimTint = lerp(baseRgb * 0.65, half3(0.96, 0.97, 1.0), saturate(veilLuma * 0.85));
                    half3 finalRgb = baseRgb * veilShade + veilRimTint * 0.10 * fresnel;
                    // P4：掠射角（头纱顶部贴头 / 与皇冠交界）不再叠白叠不透明，软边淡出避免硬白边
                    half finalAlpha = saturate(outAlpha + fresnel * _VeilFresnelAlpha * veilMask * (1.0 - outAlpha));
                    half veilEdgeSoft = smoothstep(0.0, 0.05, outAlpha);
                    finalRgb *= lerp(1.0, veilEdgeSoft, 0.6);
                    return half4(finalRgb, finalAlpha);
                }

                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;

                // v22.3 ZZZ eye overlay split (opt-in; default 0 => all legacy paths untouched).
                // _SpecialMode 6 = Eye Highlights: premultiplied-alpha gloss overlay (Blend One OneMinusSrcAlpha).
                // _SpecialMode 7 = Eye Shadow: semi-transparent dark upper-lid strip (Blend SrcAlpha OneMinusSrcAlpha).
                if (_SpecialMode > 5.5h && _SpecialMode < 6.5h && _ZzzEyeHl > 0.5h)
                {
                    // v22.5 ZZZ: drop the hard-white top-strip highlight island (same V semantics as the GFL2 mode-1 _EyeAddClipV).
                    // v22.6 WS4: soft 1.5%-V fade instead of hard discard. Only the 48 crossing tris flagged in v22.5
                    // (zzz_brujas Gun_Eye_Face 34 + zzz_rina Rina_Drusilla_Eye 14; both weapon part-group, default hidden)
                    // end on a razor V line. Fade band 0.545..0.575 sits in the measured gap (low-island max V 0.554,
                    // top-strip min V 0.597); V>0.575 still removed, V<0.545 untouched, default _EyeAddClipV=1.0 => factor 1.0.
                    half eyeHlClip = 1.0h;
                    if (_EyeAddClipV < 0.999h)
                        eyeHlClip = 1.0h - smoothstep(_EyeAddClipV - 0.015h, _EyeAddClipV + 0.015h, IN.uv.y);
                    half hlA = saturate(albedo.a * _ZzzEyeHlStrength) * eyeHlClip;
                    half3 hlCol = albedo.rgb * hlA;
                    return half4(hlCol, hlA);
                }
                if (_SpecialMode > 6.5h && _SpecialMode < 7.5h && _ZzzEyeShadow > 0.5h)
                {
                    half shL = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half shA = saturate(shL * _ZzzEyeShadowStrength * albedo.a);
                    return half4(_ZzzEyeShadowTint.rgb, shA);
                }

                // _SpecialMode == 1: 眼部加法高光层（eyeblend_add，Blend One One / Zero One）
                if (_SpecialMode > 0.5 && _SpecialMode < 1.5)
                {
                    half luma = dot(albedo.rgb, half3(0.299, 0.587, 0.114));
                    half minCh = min(albedo.r, min(albedo.g, albedo.b));
                    // 只把真正的亮斑作为高光加入（eyeblend 的大部分是灰阶底），避免整片加色把虹膜洗白
                    half highlightMask = smoothstep(0.42, 0.82, luma);
                    // 抑制共用 eyeblend 图集顶部（Unity V>0.56）给 multiply 留的纯白底边，只保留真实高光点
                    if (_EyeAddClipV < 0.999 && IN.uv.y > _EyeAddClipV && luma > 0.78 && minCh > 0.70)
                    {
                        highlightMask = 0.0;
                    }
                    return half4(albedo.rgb * highlightMask * 1.12, 1.0);
                }

                // _SpecialMode == 2: 眼部正片叠底阴影层（eyeblend_multiply，Blend DstColor Zero / Zero One）
                if (_SpecialMode >= 1.5 && _SpecialMode < 2.5)
                {
                    half3 mulCol = lerp(half3(1.0, 1.0, 1.0), albedo.rgb, 0.80);
                    return half4(mulCol, 1.0);
                }

                // v20 P0-2：仅当 manifest 显式开启、且最终状态确为不透明（ZWrite=1/Cutoff=0）时强制输出 alpha=1 并跳过 clip
                half forceOpaque = (_ForceOpaqueAlpha > 0.5h && _ZWrite > 0.5h && _Cutoff <= 0.001h) ? 1.0h : 0.0h;
                if (forceOpaque < 0.5h) clip(albedo.a - _Cutoff);
                // v22.1 WuWa P0: diffuse atlas alpha often stores a mask (0.40 etc.), not opacity. For opaque/
                // cutout non-GFL2 materials _SolidAlphaFix makes the final framebuffer alpha strictly 1.0
                // after the authored cutoff clip, so desktop text can never show through body/skin/stockings.
                half opaqueOutAlpha = (forceOpaque > 0.5h || _SolidAlphaFix > 0.5h) ? 1.0h : albedo.a;

                // P4：礼服细节提花层（原包 _DetailAlbedo = cloth6_dt_da，alpha 为提花覆盖度）
                if (_UseDetailMap > 0.5)
                {
                    half4 detailAlb = SAMPLE_TEXTURE2D(_DetailAlbedo, sampler_DetailAlbedo, IN.uv);
                    half detailMix = saturate(detailAlb.a * (float)_DetailAlbedoIntensity);
                    albedo.rgb = lerp(albedo.rgb, detailAlb.rgb, detailMix);
                }

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half rawShadow = mainLight.shadowAttenuation;
                float3 n = SafeNormalize(IN.normalWS) * (facing < 0.0 ? -1.0 : 1.0);

                // v22.4 ZZZ glasses: translucent lens + rim/frame highlight (opt-in _SpecialMode == 8).
                // _BaseMap.a is the authored lens density (t_D_2eaf...: 0.26-0.66). The manifest puts this
                // material in the Transparent queue (_ZWrite=0, SrcAlpha OneMinusSrcAlpha); the opaque body
                // materials are untouched and no _TransitionTex is added.
                if (_SpecialMode > 7.5h)
                {
                    float3 lensVWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    float3 lensLWS = normalize(mainLight.direction);
                    half lensFacing = saturate(abs(dot(n, lensVWS)));
                    half lensFres = pow(1.0h - lensFacing, 3.0h);
                    half lensGloss = pow(saturate(dot(n, SafeNormalize(lensLWS + lensVWS))), 72.0h);
                    half3 lensTint = lerp(half3(0.62h, 0.78h, 0.92h), half3(0.93h, 0.97h, 1.0h), lensFres);
                    half3 lensCol = lensTint * (0.70h + 0.30h * lensFacing);
                    lensCol += half3(0.92h, 0.96h, 1.0h) * lensFres * 0.50h;   // glass rim / frame edge highlight
                    lensCol += half3(1.0h, 1.0h, 1.0h) * lensGloss * 0.70h;    // glossy catch-light
                    half lensAlpha = saturate(albedo.a * _BaseColor.a);
                    lensAlpha = saturate(lensAlpha * (0.62h + 0.38h * lensFres) + lensGloss * 0.30h + lensFres * 0.08h);
                    return half4(lensCol, lensAlpha);
                }

                // _SpecialMode == 3: 眼球虹膜（eye / eyenew），通透晶亮 + 柔和下虹膜反光层次
                if (_SpecialMode >= 2.5 && _SpecialMode < 3.5)
                {
                    float ndotlEye = dot(n, normalize(mainLight.direction)) * 0.5 + 0.5;
                    half eyeShadow = lerp(0.92h, 1.0h, rawShadow);
                    half3 eyeShade = lerp(half3(0.93, 0.93, 0.97), half3(1.08, 1.08, 1.08), smoothstep(0.15, 0.85, ndotlEye)) * eyeShadow;
                    half lowerIrisBounce = 1.0h + 0.12h * saturate(1.0h - (half)IN.uv0.y * 1.35h);
                    half3 eyeCol = ApplySoftFilmicShoulder(albedo.rgb * eyeShade * lowerIrisBounce, _FilmicShoulder * 0.6h);
                    half eyeOutAlpha = opaqueOutAlpha;
                    if (_EyeIrisDepth > 0.001h)
                    {
                        // v21 ZZZ iris depth (opt-in): luma-shaped depth, limbal rim darkening and a real half-vector catchlight.
                        half eyeLumaV21 = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half irisDeepV21 = smoothstep(0.02h, 0.55h, eyeLumaV21);
                        // v22: v21's 0.76..1.04 depth curve measured -10..12% iris luma on ellen/evelyn/miyabi vs v20.1;
                        // add a 1.11 gain so the depth contrast / limbal ring is kept at the v20.1 brightness level.
                        half3 irisRichV21 = eyeCol * (lerp(0.76h, 1.04h, irisDeepV21) * 1.11h);
                        float3 eyeViewV21 = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                        float3 eyeHalfV21 = SafeNormalize(normalize(mainLight.direction) + eyeViewV21);
                        half eyeGlintV21 = pow(saturate(dot(n, eyeHalfV21)), 120.0h);
                        half eyeEdgeV21 = pow(1.0h - saturate(abs(dot(n, eyeViewV21))), 3.2h);
                        irisRichV21 *= lerp(1.0h, 0.78h, eyeEdgeV21);
                        // v22.7 WS1: when the ZZZ eye spirit double gate adds soft glint2, fade the old hard glint in sync.
                        irisRichV21 += half3(1.0, 0.97, 0.93) * (eyeGlintV21 * 0.55h * rawShadow * ((_ZzzEyeScleraFix > 0.5h) ? (1.0h - saturate(_ZzzEyeGlint2)) : 1.0h));
                        eyeCol = lerp(eyeCol, irisRichV21, saturate(_EyeIrisDepth));
                    }
                    // v22 ZZZ sclera (opt-in): the sclera lives in the same D-atlas / Eye primitive as the iris.
                    //  - many characters author it with alpha<<1 (corin .52, rina .57, miyabi .45, sanby .52, ...), so the
                    //    eye pass alpha-blends it over the face/skin behind and the white turns pink/grey;
                    //  - some author it lilac-grey (ellen 179/176/191) which renders as a dull (193,194,208) sclera.
                    // Low-chroma high-luma texels are the sclera: lift them to a clean white under the same eyeShade
                    // and make them opaque. Chroma test keeps iris colours / cyan glints untouched.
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
                    // v22 ZZZ cyan highlight mute (opt-in, ellen): the Eye primitive's D atlas contains an opaque
                    // cyan highlight band (153,247,255) that renders as a hard cyan bar across the iris top.
                    // Neutralise only bright cyan-cyan texels toward a neutral highlight; red/pink iris & blue shadows unaffected.
                    if (_ZzzEyeCyanMute > 0.001h)
                    {
                        half cyanBaseV22 = min(albedo.g, albedo.b);
                        half cyanMaskV22 = saturate((cyanBaseV22 - albedo.r) * 2.5h) * saturate((cyanBaseV22 - 0.30h) * 3.0h) * saturate((albedo.b - albedo.r) * 2.0h);
                        half cyanLumaV22 = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half3 cyanNeutralV22 = half3(cyanLumaV22, cyanLumaV22, cyanLumaV22) * (1.06h * eyeShade * lowerIrisBounce);
                        eyeCol = lerp(eyeCol, cyanNeutralV22, saturate(_ZzzEyeCyanMute) * cyanMaskV22);
                    }
                    // v22.7 WS1 ZZZ eye spirit (opt-in; exact double gate). Only eyeCol is touched here; eyeOutAlpha is never modified.
                    if (_ZzzEyeScleraFix > 0.5h && (_ZzzEyeLid > 0.001h || _ZzzEyeArc > 0.001h || _ZzzEyeGlint2 > 0.001h))
                    {
                        float3 eyeNVS227 = mul((float3x3)UNITY_MATRIX_V, n);
                        // upper-lid soft shadow: view-space NVS.y ramp through lidCenter +/- lidSoft (default -0.13 / 0.19).
                        half eyeLidMask227 = (half)smoothstep((float)_ZzzEyeLidCenter - (float)_ZzzEyeLidSoft, (float)_ZzzEyeLidCenter + (float)_ZzzEyeLidSoft, eyeNVS227.y);
                        half eyeLidK227 = saturate(_ZzzEyeLid) * eyeLidMask227;
                        eyeCol *= lerp(half3(1.0h, 1.0h, 1.0h), half3(0.58h, 0.55h, 0.65h), eyeLidK227);
                        // lower iris arc: chroma-gated (low-chroma sclera excluded), crescent across the lower rim.
                        half eyeChroma227 = max(albedo.r, max(albedo.g, albedo.b)) - min(albedo.r, min(albedo.g, albedo.b));
                        half eyeIrisGate227 = smoothstep(0.05h, 0.16h, eyeChroma227);
                        half eyeLower227 = saturate(-eyeNVS227.y);
                        half eyeArcBand227 = smoothstep(0.26h, 0.62h, eyeLower227) * (1.0h - smoothstep(0.82h, 0.98h, eyeLower227));
                        half eyeArcSide227 = 1.0h - smoothstep(0.55h, 0.95h, abs(eyeNVS227.x));
                        half eyeArcK227 = saturate(_ZzzEyeArc) * eyeIrisGate227 * eyeArcBand227 * eyeArcSide227;
                        half3 eyeArcTint227 = lerp(albedo.rgb, half3(0.93h, 0.96h, 1.0h), 0.30h);
                        eyeCol += eyeArcTint227 * (eyeArcK227 * (0.16h + 0.22h * eyeLower227));
                        // soft secondary catchlight: broad view-space half-vector lobe, offset from the old 120^ hard glint.
                        float3 eyeV227 = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                        float3 eyeLVS227 = mul((float3x3)UNITY_MATRIX_V, normalize(mainLight.direction));
                        float3 eyeVVS227 = mul((float3x3)UNITY_MATRIX_V, eyeV227);
                        float3 eyeH2VS227 = SafeNormalize(eyeLVS227 + eyeVVS227 + float3(-0.28, 0.22, 0.0));
                        half eyeGlint2Lobe227 = pow(saturate(dot(eyeNVS227, eyeH2VS227)), 22.0h) * rawShadow;
                        eyeCol += half3(1.0, 0.97, 0.93) * (eyeGlint2Lobe227 * saturate(_ZzzEyeGlint2) * 0.42h);
                    }
                    return half4(eyeCol, eyeOutAlpha);
                }

                // _SpecialMode == 4: 二次元面部平涂 + 原包 Face SDF + 柔和刘海投影 + 细微下颌边缘光
                if (_SpecialMode >= 3.5 && _SpecialMode < 4.5)
                {
                    float ndotlFace = dot(n, normalize(mainLight.direction)) * 0.5 + 0.5;
                    half faceSmooth = smoothstep(0.16, 0.88, ndotlFace);
                    // WS6 v22.6 optional guard: full-SDF face (_FaceShadowStrength=1) never takes the normal-band skin LUT.
                    // WS9 v22.6 merged after audit: 0 / 248 current face materials satisfy LUT>0 && FaceShadowStrength>=0.999
                    // (all 25 Endfield faces already have _ShadowLutStrength=0), so this is a zero-change safety guard.
                    if (_ShadowLutStrength > 0.001h && _FaceShadowStrength < 0.999h)
                    {
                        // v21 Endfield face: skin LUT applies to the shadow-side albedo (v20 graded final colour -> seam yanks).
                        half3 lutAlbedoF = AnimeShadowLutAlbedo(albedo.rgb);
                        albedo.rgb = lerp(lerp(albedo.rgb, lutAlbedoF, saturate(_ShadowLutStrength)), albedo.rgb, faceSmooth);
                    }
                    half3 faceShade = lerp(half3(0.940, 0.898, 0.882), half3(1.028, 1.018, 1.008), faceSmooth);
                    half3 faceCol = albedo.rgb * faceShade + half3(0.018, 0.007, 0.004) * faceSmooth;
                    // v21 Worker1: optional Gakumas native _ShadeMap on face (default 0 => zero effect; fce/fcp/ebs).
                    if (_ShadeMapStrength > 0.001h)
                    {
                        half3 gFaceShadeMap = SAMPLE_TEXTURE2D(_ShadeMap, sampler_BaseMap, IN.uv0).rgb;
                        half3 gFaceShaded = lerp(gFaceShadeMap, faceCol, faceSmooth);
                        faceCol = lerp(faceCol, gFaceShaded, saturate(_ShadeMapStrength));
                    }

                    if (_UseBlendTex > 0.5)
                    {
                        float3 faceFwdWS = normalize(TransformObjectToWorldDir(float3(0.0, 0.0, 1.0)));
                        float3 faceRightWS = normalize(TransformObjectToWorldDir(float3(1.0, 0.0, 0.0)));
                        // P0-fix：优先用 Head_M 骨朝向（歪头/转身时 SDF 阴影跟随头部）；全局向量为零时保留 root 轴回退
                        if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                        {
                            faceFwdWS = normalize(_FaceHeadFwdWS.xyz);
                            faceRightWS = normalize(_FaceHeadRightWS.xyz);
                        }
                        float3 toLightWS = normalize(mainLight.direction);
                        // 投影到水平面（XZ）计算脸部受光偏角，保证正脸通透明亮、仅在转头/侧脸时浮现柔和二次元轮廓影
                        float2 fwdXZ = faceFwdWS.xz;
                        float2 lightXZ = toLightWS.xz;
                        float fwdLen = length(fwdXZ);
                        float lightLen = length(lightXZ);
                        float horizDot = (fwdLen > 1e-4 && lightLen > 1e-4)
                            ? dot(lightXZ / lightLen, fwdXZ / fwdLen)
                            : dot(toLightWS, faceFwdWS);
                        float sdfThreshold = saturate((1.0 - horizDot) * 0.5 - 0.08);
                        float2 sdfUV = IN.uv0;
                        float side = dot(toLightWS.xz, faceRightWS.xz);
                        // v21: GFL2 legacy SDF keeps its light-side X mirror exactly; ZZZ native e021FaceRamp uses FIXED face UV.
                        if (_FaceSdfMode < 0.5h && side > 0.0) sdfUV.x = 1.0 - sdfUV.x;
                        // v21: mode 2 (fallback A/B) = fixed X-flipped alternate only; mode 1 is now truly un-mirrored.
                        if (_FaceSdfMode > 1.5h) sdfUV.x = 1.0 - sdfUV.x;
                        half4 sdfSample = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, sdfUV);
                        if (_FaceSdfMode > 2.5h)
                        {
                            // v22.2 Endfield native face SDF (reference A_51/A_41): RG lightmap from the mirrored
                            // face-plane light direction; SDFMask.g crossfades to NdotL; SDFMask.r drives the rim.
                            float efF = dot(toLightWS, faceFwdWS);
                            float efS = dot(toLightWS, faceRightWS);
                            float2 efL = float2(efS, efF) / max(length(float2(efS, efF)), 1e-4);
                            float efT = clamp(efL.y, -1.0, 1.0);
                            float2 efUV = (efS < 0.0) ? IN.uv0 : float2(1.0 - IN.uv0.x, IN.uv0.y);
                            half2 efRG = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, efUV).rg;
                            half4 efMask = SAMPLE_TEXTURE2D(_ShadeMap, sampler_BaseMap, IN.uv0);
                            float efSdf = 0.5 * (efRG.r + efRG.g);
                            float efE = clamp(0.5 - 0.5 * efT, 0.001, 0.999);
                            float efK = smoothstep(max(2.0 * efE - 1.0, 0.0), min(2.0 * efE, 1.0), efSdf);
                            float efX = 2.0 * efK - 1.0 + max(efT, 0.0);
                            float efNL = dot(n, toLightWS);
                            efX = lerp(efX, efNL - 0.4, saturate(efMask.g));
                            half efBand = saturate(efX * 0.5 + 0.5);
                            // v22.4 Endfield face warmth + soft terminator (was one hard 0.36..0.62 step).
                            // The native SDF shape is kept, but the lit/shadow border is feathered over a 2x wider band,
                            // the shadow side gets a peach bounce instead of neutral grey, and a rosy band peaks at the
                            // terminator. No new texture / sampler is used.
                            half efLit = smoothstep(0.30h, 0.70h, efBand);
                            half efLitCore = smoothstep(0.52h, 0.82h, efBand);
                            half3 efShadow = lerp(half3(0.958h, 0.858h, 0.800h), _ShadowColor.rgb, 0.22h);
                            half3 efShade = lerp(efShadow, half3(1.012h, 0.992h, 0.970h), efLit);
                            efShade = lerp(efShade, half3(1.0h, 1.0h, 1.0h), efLitCore * 0.35h);
                            half3 efSoftCol = albedo.rgb * efShade;
                            half efTerm = 4.0h * efLit * (1.0h - efLit);
                            efSoftCol += albedo.rgb * half3(0.085h, 0.030h, 0.014h) * efTerm;
                            faceCol = lerp(faceCol, efSoftCol, saturate(_FaceShadowStrength));
                            faceCol += albedo.rgb * half3(0.028h, 0.010h, 0.004h) * (1.0h - efLit) * saturate(_FaceShadowStrength * 0.6h);
                            float3 efViewWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                            half efNdotV = saturate(abs(dot(n, efViewWS)));
                            faceCol += half3(1.0h, 0.93h, 0.88h) * pow(1.0h - efNdotV, 2.6h) * saturate(efMask.r) * 0.075h;
                        }
                        else if (_FaceSdfMode > 0.5h)
                        {
                            // v21 ZZZ Face SDF: e021FaceArea = smoothstep(T-.5,T+.5,F.r*.9+.1) * mask(F.a).
                            // v20 blended SDF with faceSmooth via A (soft double contour) -> replaced by native mask multiply.
                            float zzzT = 1.0 - (horizDot * 0.5 + 0.5);
                            half zzzArea = smoothstep(zzzT - 0.5, zzzT + 0.5, sdfSample.r * 0.9h + 0.1h);
                            half zzzLit = saturate(zzzArea * saturate(sdfSample.a));
                            half3 zzzShadow = lerp(half3(0.92, 0.85, 0.84), _ShadowColor.rgb, 0.25h);
                            half3 zzzShade = lerp(zzzShadow, half3(1.0, 1.0, 1.0), zzzLit);
                            faceCol = lerp(faceCol, albedo.rgb * zzzShade, saturate(_FaceShadowStrength));
                        }
                        else
                        {
                            half sdfSmooth = max(0.14, _FaceShadowSmooth);
                            half sdfLit = smoothstep(sdfThreshold - sdfSmooth, sdfThreshold + sdfSmooth, sdfSample.r);
                            sdfLit = lerp(1.0, sdfLit, saturate(sdfSample.a));
                            half sdfStrength = saturate(_FaceShadowStrength) * 0.55;
                            // 提亮面部专属柔和暖肤阴影色，避免 Linear 空间下原始 _ShadowColor 过深发暗呈泥块感
                            half3 softFaceShadow = lerp(half3(0.92, 0.85, 0.84), _ShadowColor.rgb, 0.25);
                            half3 sdfShade = lerp(softFaceShadow, half3(1.0, 1.0, 1.0), sdfLit);
                            faceCol = lerp(faceCol, albedo.rgb * sdfShade, sdfStrength);

                            // G/B 通道给鼻尖/嘴唇高光提供随光旋转的阈值；对侧采样让高光与阴影反向移动
                            float2 specUV = float2(1.0 - sdfUV.x, sdfUV.y);
                            half4 faceSpecSdf = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, specUV);
                            half noseSpec = smoothstep(sdfThreshold - sdfSmooth, sdfThreshold + sdfSmooth, faceSpecSdf.g);
                            half mouthSpec = smoothstep((1.0 - sdfThreshold) - sdfSmooth, (1.0 - sdfThreshold) + sdfSmooth, faceSpecSdf.b);
                            half faceSpec = noseSpec * mouthSpec * _FaceSpecStrength;
                            faceCol = lerp(faceCol, albedo.rgb * 1.03h, saturate(faceSpec));
                        }
                    }

                    // 实时柔和刘海/帽檐投影：用通透暖桃红肤色染色而非灰黑压暗，兼顾刘海层次与帽檐下通透眼眸
                    if (_FaceReceiveShadow > 0.001)
                    {
                        half bangsLit = smoothstep(0.06h, 0.94h, rawShadow);
                        half3 bangsTint = lerp(half3(0.88, 0.77, 0.76), _ShadowColor.rgb, 0.24h);
                        faceCol *= lerp(lerp(half3(1.0, 1.0, 1.0), bangsTint, _FaceReceiveShadow), half3(1.0, 1.0, 1.0), bangsLit);
                    }

                    // 面部下颌与侧脸微弱棚拍轮廓光
                    float3 faceViewWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    half faceNdotV = saturate(abs(dot(n, faceViewWS)));
                    half faceRim = pow(1.0h - faceNdotV, 4.4h) * saturate(dot(n, normalize(float3(0.55, 0.35, 0.75))) * 0.5h + 0.5h);
                    faceCol += half3(1.0, 0.92, 0.86) * faceRim * 0.055h * rawShadow;

                    return half4(ApplySoftFilmicShoulder(faceCol, _FilmicShoulder * 0.7h), opaqueOutAlpha);
                }

                // The GLB has no tangents. Reconstruct the cotangent frame from UV gradients.
                if (_NormalStrength > 0)
                {
                    float3 u = cross(ddy(IN.positionWS), n);
                    float3 v = cross(n, ddx(IN.positionWS));
                    float2 dx = ddx(IN.uv), dy = ddy(IN.uv);
                    float3 t = u * dx.x + v * dy.x;
                    float3 b = u * dx.y + v * dy.y;
                    float inv = rsqrt(max(1e-20, max(dot(t,t), dot(b,b))));
                    float2 xy = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv).rg * 2 - 1;
                    if (_UseDetailMap > 0.5)
                    {
                        float2 dxy = SAMPLE_TEXTURE2D(_DetailNormalRM, sampler_DetailNormalRM, IN.uv).rg * 2 - 1;
                        xy += dxy * _DetailNormalIntensity;
                    }
                    if (_EndfieldHairSplitOn > 0.5h)
                    {
                        float2 hsxy = SAMPLE_TEXTURE2D(_DetailMap, sampler_DetailMap, IN.uv).rg * 2 - 1;
                        xy = lerp(xy, hsxy, 0.8h);
                    }
                    n = normalize(n + (xy.x*t + xy.y*b) * inv * _NormalStrength);
                }
                float3 l = normalize(mainLight.direction);
                float ndotlRaw = dot(n, l) * 0.5 + 0.5;
                // 实时自阴影直接送入 Band 0/1 RampMap，使下巴投脖、蝴蝶结/肩带/头发投影自动带出皮肤暖橘 SSS 而非脏灰暗块
                half castShadow = lerp(1.0h, smoothstep(0.05h, 0.95h, rawShadow), _ReceiveShadowStrength);
                float ndotl = min(ndotlRaw, lerp(ndotlRaw * 0.28 + 0.04, ndotlRaw, (float)castShadow));
                half ramp = smoothstep(_ShadowThreshold - _ShadowSmooth, _ShadowThreshold + _ShadowSmooth, ndotl);
                half3 v21RegionShallow = half3(1.0h, 1.0h, 1.0h);
                half3 v21RegionShadow = half3(1.0h, 1.0h, 1.0h);
                // v21 Endfield Shadow LUT: native semantic = LUT(base colour), then mix shadow->lit by the RD ramp alpha.
                // (v20 ran the LUT on the final lit colour, causing hard colour dislocations at shoulders/face.)
                if (_ShadowLutStrength > 0.001h && _RampMode < 0.5h)
                {
                    float lutRampU = clamp(ndotl, 0.02, 0.98);
                    half4 lutRd = SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(lutRampU, 2.0 / 16.0), 0);
                    half3 lutAlbedo = AnimeShadowLutAlbedo(albedo.rgb);
                    half3 lutShadowAlb = lerp(albedo.rgb, lutAlbedo, saturate(_ShadowLutStrength));
                    albedo.rgb = lerp(lutShadowAlb, albedo.rgb, saturate(lutRd.a));
                }
                half3 color = albedo.rgb * lerp(_ShadowColor.rgb, half3(1, 1, 1), ramp);
                if (_RampStrength > 0)
                {
                    if (_RampMode > 1.5h)
                    {
                        // v20 P1-1：ZZZ 5 区调色板（rr 为离散 region id；R-only 区域图由 binder 设为 Point）
                        half rr = SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, IN.uv0, 0).r;
                        half rid = rr >= 0.8h ? 0.0h : (rr >= 0.6h ? 1.0h : (rr >= 0.4h ? 2.0h : (rr >= 0.2h ? 3.0h : 4.0h)));
                        half nb = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv).b;
                        half biasB = lerp(0.5h, nb, saturate(_RegionBias));
                        float d = ((float)ndotlRaw * 2.0 - 1.0) + (4.0 * (float)biasB - 2.0);
                        float s = rr >= 0.8h ? (float)_RegionSmoothness
                                : (rr >= 0.6h ? (float)_RegionSmoothness1
                                : (rr >= 0.4h ? (float)_RegionSmoothness2
                                : (rr >= 0.2h ? (float)_RegionSmoothness3 : (float)_RegionSmoothness4)));
                        s = max(s, 0.00001);
                        float lo = -0.3333 - s;
                        float hi = 0.3333 + s;
                        half a = smoothstep(lo - s, lo + s, d);
                        half b = smoothstep(hi - s, hi + s, d);
                        half3 sh = AnimePick5((float)rid, _ShadowColor0.rgb, _ShadowColor1.rgb, _ShadowColor2.rgb, _ShadowColor3.rgb, _ShadowColor4.rgb);
                        half3 sl = AnimePick5((float)rid, _ShallowColor0.rgb, _ShallowColor1.rgb, _ShallowColor2.rgb, _ShallowColor3.rgb, _ShallowColor4.rgb);
                        // v21 ZZZ: native palette numbers are display-referred. Decoding them to linear removes the washed/grey sandwich.
                        if (_PaletteDecodeSrgb > 0.5h) { sh = AnimeSrgbToLinear(sh); sl = AnimeSrgbToLinear(sl); }
                        v21RegionShadow = sh;
                        v21RegionShallow = sl;
                        half3 palette = sh * (1.0h - a) + sl * (a * (1.0h - b)) + half3(b, b, b);
                        color = lerp(color, albedo.rgb * palette, _RampStrength);
                    }
                    else
                    {
                        float rampU = clamp(ndotl, 0.02, 0.98);
                        half3 rampSample;
                        if (_RampMode > 0.5h)
                        {
                            // v20 capability：WuWa 5-row 单行 Ramp（源 sRGB；本轮不启用，仅 mode 1）
                            half3 wuwaSample = SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(rampU, clamp(_RampV, 0.02h, 0.98h)), 0).rgb;
                            rampSample = AnimeSrgbToLinear(wuwaSample);
                        }
                        else
                        {
                            // Stage A：改采原包每材质专属 RampMap 的 Band 0（V=2/16=0.125，主光漫反射 / 皮肤暖红橘 SSS 带）
                            // 及可选 Band 1（V=6/16=0.375，间接光 / 次级染色带）
                            half3 rampMain = SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(rampU, 2.0 / 16.0), 0).rgb;
                            rampSample = rampMain;
                            if (_RampIndiStrength > 0.001)
                            {
                                half3 rampIndi = SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(rampU, 6.0 / 16.0), 0).rgb;
                                rampSample = lerp(rampMain, rampMain * 0.62 + rampIndi * 0.38, _RampIndiStrength);
                            }
                        }
                        // 适度收紧暗部托底（0.52→0.38）并加入半球天光微调，拉开锁骨/腰腹/大腿立体明暗层次
                        half hemiMod = lerp(0.93h, 1.07h, saturate((half)n.y * 0.5h + 0.5h));
                        half3 ambientFloor = _ShadowColor.rgb * 0.38h * hemiMod;
                        half3 rampLit = saturate(rampSample + (1.0 - rampSample) * ambientFloor);
                        color = lerp(color, albedo.rgb * rampLit, _RampStrength);
                    }
                }
                // v21 Worker1: optional Gakumas native _ShadeMap (default 0 => zero effect). Native *_sdw RGB is the authored shadow-band colour; blend shadow->lit by the existing ramp.
                if (_ShadeMapStrength > 0.001h && _SpecialMode < 0.5h)
                {
                    half3 shadeMapCol = SAMPLE_TEXTURE2D(_ShadeMap, sampler_BaseMap, IN.uv0).rgb;
                    half3 gShadeOut = lerp(shadeMapCol, albedo.rgb, ramp);
                    color = lerp(color, gShadeOut, saturate(_ShadeMapStrength));
                }
                // v21 Worker1: optional Gakumas native _HighlightMap (default 0 => zero effect): additive lit hair highlight lobe.
                if (_HighlightMapStrength > 0.001h && _SpecialMode < 0.5h)
                {
                    half3 hiMapCol = SAMPLE_TEXTURE2D(_HighlightMap, sampler_BaseMap, IN.uv0).rgb;
                    float3 viewDirHi = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    half hiLobe = pow(saturate(dot(n, SafeNormalize(l + viewDirHi))), 28.0h);
                    color += hiMapCol * (hiLobe * 0.40h * _HighlightMapStrength * saturate(ndotl * 1.3h));
                }
                // v22.7 WS1: opt-in warm shadow - post-ramp, dark-only multiplicative tint. Default 0 => block skipped
                // (pixel-identical). Applied before specular / rim / sheen so highlights stay neutral; alpha untouched.
                if (_WarmShadowStrength > 0.001h)
                {
                    half wsLuma227 = dot(color, half3(0.2126h, 0.7152h, 0.0722h));
                    half wsDark227 = 1.0h - smoothstep(0.035h, 0.30h, wsLuma227);
                    half wsShade227 = 1.0h - 0.80h * saturate(ramp);
                    half wsK227 = saturate(_WarmShadowStrength) * wsDark227 * wsShade227;
                    color *= lerp(half3(1.0h, 1.0h, 1.0h), half3(1.18h, 0.99h, 0.85h), wsK227);
                }
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                // 深色黑丝高光/环境反射阻尼（仅作用于 _StockingMode==1 且暗边缘色，零影响皮革/涂油/白丝）
                half darkStockDamp = 1.0h;
                if (_UseStockingFalloff > 0.5 && _StockingMode > 0.5 && _StockingMode <= 1.5)
                {
                    half stockFallLumaPre = dot(_StockingFalloffColor.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half isDarkStockPre = 1.0h - smoothstep(0.18h, 0.42h, stockFallLumaPre);
                    darkStockDamp = lerp(1.0h, 0.28h, isDarkStockPre);
                }
                half3 rmo = half3(0.65, 0.0, 1.0);
                // v22.1 Endfield native spec-ramp (Lead): reference A_55 L292-298. _MaskMap is rebound to native _p
                // (MetallicGlossMap/HairParamMap), _DetailAlbedo to native _rs (SpecRampMap); _MaskStrength stays 0 so
                // the legacy PBR-RMO block never runs for Endfield. _SpecStrength = native _Specular; net light 0.9.
                if (_EndfieldParamOn > 0.5h)
                {
                    half4 ep = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, IN.uv);
                    half glossE = ep.a;
                    float ndothE = saturate(dot(n, SafeNormalize(l + viewDirWS)));
                    half lobeRawE = pow(ndothE, exp2(lerp(3.0h, 9.0h, glossE))) * glossE;
                    half lobeE = smoothstep(0.35h, 0.60h, lobeRawE) * step(0.0h, dot(n, l));
                    half3 rampE = SAMPLE_TEXTURE2D(_DetailAlbedo, sampler_DetailAlbedo, float2(ndothE, 1.0h - glossE)).rgb;
                    rampE = lerp(rampE, rampE * albedo.rgb * 2.0h, ep.r);
                    // v22.4 endfield plastic-highlight softening (opt-in): the native smoothstep() lobe is a
                    // flat-topped 0/1 cutout that reads as a pasted-on plastic patch. Rebuild it as a soft
                    // shoulder (peaked falloff, no binary edge) and cap its energy when _EndfieldPlasticSoften=1.
                    half psE = saturate(_EndfieldPlasticSoften);
                    half3 specE = lobeE * rampE;
                    half lobeSoftE = lobeRawE * (0.58h + 0.42h * saturate(lobeRawE));
                    lobeSoftE = min(lobeSoftE, 0.86h);
                    specE = lerp(specE, lobeSoftE * rampE, psE);
                    color += specE * (_SpecStrength * 0.9h) * mainLight.color.rgb;
                }
                if (_MaskStrength > 0)
                {
                    rmo = SAMPLE_TEXTURE2D(_MaskMap, sampler_MaskMap, IN.uv).rgb;
                    float3 h = SafeNormalize(l + viewDirWS);
                    half gloss = saturate(1.0 - rmo.r);
                    half ndoth = saturate(dot(n, h));
                    half ndotvSpec = saturate(abs(dot(n, viewDirWS)));
                    // 双叶 PBR-NPR 混合高光（锐利中心 + 柔宽光晕）+ 金属能量衰减
                    half specSharpExp = lerp(12.0h, 128.0h, gloss * gloss);
                    half specBroadExp = lerp(4.0h, 24.0h, gloss);
                    half spec = pow(ndoth, specSharpExp) * lerp(0.22h, 1.15h, gloss)
                              + pow(ndoth, specBroadExp) * lerp(0.04h, 0.22h, gloss * gloss);
                    half3 f0 = lerp(half3(0.05, 0.05, 0.055), albedo.rgb, rmo.g);
                    half3 specTint = lerp(half3(0.24, 0.24, 0.25) * _SpecStrength, albedo.rgb * (1.05 * _SpecStrength), rmo.g);
                    if (_RegionSpecTint > 0.001h)
                        specTint = lerp(specTint, v21RegionShallow * (1.05h * _SpecStrength), saturate(_RegionSpecTint));
                    color *= lerp(1.0, rmo.b, 0.50 * _MaskStrength);
                    // 金属表面适度压低漫反射并由棚拍 IBL + 镜面高光主导（贴近实机金饰/机甲/皮夹克反光质感）
                    // v22.5 WS5: PBR diffuse energy conservation, diffuse *= (1 - metallic) (was fixed 0.72 floor at metallic=1).
                    // v22.6 WS9: G-channel gate. Full GFL2 audit (1,847 mats / 923 RMO maps, 1,211 per-char RMO decodes) shows
                    // rmo.g is the authored metallic channel (RMO=Roughness/Metallic/AO), but the 0.30..0.76 mid band is
                    // satin / lame / body atlases (e.g. c_HelenSSR0101_slg_P1_body_uber G=0.68 flat, c_FaelynnSSR0101_slg_P2_body1_uber
                    // G=0.68, c_LiushihSSR0101_slg_P3_body_uber G=0.75) which v22.5 darkened 18..25% vs the old 0.72-floor curve.
                    // Gate: only solid-metal texels (G>=0.78, full at 0.94) take the (1-metallic) curve; below that blend back
                    // to the v22.4 lerp(1, 0.72, g*_MaskStrength) curve. specTint / f0 / studio IBL are untouched => metallic
                    // highlights are preserved. ZZZ derived RMO g=0 and Endfield (_MaskStrength=0) are unaffected. No new prop/sampler.
                    half pbrMetalGate = smoothstep(0.78h, 0.94h, saturate(rmo.g));
                    half pbrDiffuseOld = lerp(1.0h, 0.72h, saturate(rmo.g) * saturate(_MaskStrength));
                    half pbrDiffuseNew = saturate(1.0h - saturate(rmo.g) * saturate(_MaskStrength));
                    color *= lerp(pbrDiffuseOld, pbrDiffuseNew, pbrMetalGate);
                    color += spec * specTint * _MaskStrength * darkStockDamp * saturate(ndotl * 1.35) * lerp(0.25h, 1.0h, castShadow);

                    // 棚拍解析环境反射（皮革/漆皮/紧身衣/金属/金饰高光反射，哑光布料因 gloss² 极小自动隐身）
                    if (_EnvReflStrength > 0.001)
                    {
                        float3 reflDirWS = reflect(-viewDirWS, n);
                        half3 studioEnv = EvalStudioEnv(reflDirWS, rmo.r);
                        half envFres = pow(1.0h - ndotvSpec, 4.0h);
                        half3 envF = f0 + (max(half3(gloss, gloss, gloss), f0) - f0) * envFres;
                        half envWeight = gloss * gloss * lerp(0.28h, 0.92h, rmo.g) * rmo.b * _EnvReflStrength * _MaskStrength * darkStockDamp;
                        color += studioEnv * envF * envWeight * lerp(0.45h, 1.0h, castShadow);
                    }
                }

                // 涉水 / 防晒涂油高光清漆层（仅 _WetGloss > 0 启用，默认 0 对其余皮肤零影响）
                if (_WetGloss > 0.001)
                {
                    float3 hMain = SafeNormalize(l + viewDirWS);
                    float3 lFill = normalize(float3(-0.45, 0.72, 0.52));
                    float3 hFill = SafeNormalize(lFill + viewDirWS);
                    half wetRoughMask = saturate(1.15 - rmo.r * 0.65);
                    // 油光收紧：提高次幂把大片泛白收成细条水光，主/副高光权重合计下调约 28%
                    half sharpExp = lerp(56.0, 140.0, saturate(_WetGloss));
                    half broadExp = lerp(16.0, 36.0, saturate(_WetGloss));
                    half ccMain = pow(saturate(dot(n, hMain)), sharpExp) * 0.49 + pow(saturate(dot(n, hMain)), broadExp) * 0.08;
                    half ccFill = pow(saturate(dot(n, hFill)), sharpExp * 0.85) * 0.23;
                    half wetFres = pow(1.0 - saturate(abs(dot(n, viewDirWS))), 3.0) * 0.16;
                    half3 wetTint = lerp(half3(0.95, 0.98, 1.0), half3(1.0, 0.95, 0.88), smoothstep(0.65, 1.0, _WetGloss));
                    // 涉水/涂油后底色微增饱和对比 + 清晰清漆高光带（锁骨/腰腹/大腿油润感）
                    color = lerp(color, color * lerp(half3(0.93, 0.92, 0.94), half3(1.0, 0.93, 0.87), smoothstep(0.65, 1.0, _WetGloss)), saturate(_WetGloss * 0.35));
                    color += wetTint * ((ccMain + ccFill) * wetRoughMask + wetFres) * _WetGloss * saturate(ndotl * 1.35 + 0.15);
                }

                float ndotv = saturate(abs(dot(n, viewDirWS)));
                half outAlphaFinal = opaqueOutAlpha;
                // 丝袜 / 通用菲涅尔着色：
                // _StockingMode == 0：通用菲涅尔（金属/珍珠/绸缎/宝石），纯中心-边缘色插值，绝不误伤
                // _StockingMode == 1：真黑丝/彩色丝袜（保袜口/脚尖厚区不透肉 + 圆柱丝光带）
                // _StockingMode == 2：真白丝/浅色薄丝袜（中心透暖肤 + 边缘丝纤维 + 袜口厚度保护 + 丝光带）
                if (_UseStockingFalloff > 0.5)
                {
                    float stockPow = max(0.15, (float)_StockingFalloffPower);
                    float stockF = pow(1.0 - ndotv, stockPow);
                    const half3 kLinearLuma = half3(0.2126, 0.7152, 0.0722);
                    half baseLuma = dot(albedo.rgb, kLinearLuma);
                    half glossStock = saturate(1.0 - rmo.r);

                    if (_StockingMode > 1.5)
                    {
                        // v22.6 WS4 (zzz_corin): optional leg-only gate. _StockingLegMask=1 + _DetailMask.r = baked leg-bone
                        // weight mask (1024px, linear). MAT_Corin_Body is one material for skin + apron + stockings, so the
                        // white-stocking branch previously sheened/tinted the whole light body. gate=0 => no-op (original
                        // colour kept); gate=1 => v22.5 result. Absent/unbound _DetailMask defaults to white => gate=1.
                        half stockLegGate = 1.0h;
                        if (_StockingLegMask > 0.5h)
                            stockLegGate = smoothstep(0.10h, 0.65h, SAMPLE_TEXTURE2D(_DetailMask, sampler_DetailMask, IN.uv0).r);
                        // 真白丝 / 浅色透明丝袜（如芙洛伦 P2、可露凯婚纱白丝）
                        // 厚度遮罩：透明丝袜（_da）高 Alpha 区域（袜口防滑带/蕾丝边）保持扎实不透肉
                        half cuffThick = smoothstep(0.86, 0.99, albedo.a) * (1.0 - smoothstep(0.75, 0.95, baseLuma) * 0.35);
                        float whiteSilkF = pow(1.0 - ndotv, max(1.15, stockPow * 1.45));
                        half3 warmSkinHint = half3(1.0, 0.93, 0.89);
                        half3 centerRgb = color * lerp(_StockingCenterColor.rgb * warmSkinHint, _StockingCenterColor.rgb, cuffThick);
                        half falloffMax = max(_StockingFalloffColor.r, max(_StockingFalloffColor.g, _StockingFalloffColor.b));
                        half3 falloffTint = lerp(half3(0.95, 0.96, 0.99), _StockingFalloffColor.rgb / max(0.001h, falloffMax), 0.55);
                        half3 edgeRgb = lerp(color * falloffTint, color * _StockingFalloffColor.rgb * 1.04, 0.55);
                        half3 whiteColor = lerp(centerRgb, edgeRgb, saturate(whiteSilkF * 0.76));
                        // 圆柱丝光带（亮部更通透，随粗糙度自适应）
                        half silkSheen = pow(saturate(1.0 - abs(ndotv - 0.55) * 2.15), 2.8) * lerp(0.65, 1.35, glossStock);
                        whiteColor += half3(0.085, 0.082, 0.090) * silkSheen * (0.40 + 0.60 * ramp);
                        // 蕾丝/暗纹边界平滑过渡，防止硬接缝
                        half whiteMask = smoothstep(0.25h, 0.48h, baseLuma);
                        half3 fallbackCol = lerp(color * _StockingCenterColor.rgb, color * _StockingFalloffColor.rgb, saturate(stockF * 0.78));
                        half3 stockCol = lerp(fallbackCol, whiteColor, whiteMask);
                        color = lerp(color, stockCol, stockLegGate);
                        // 半透丝袜掠射角微增厚（正面透肉、腿部轮廓更实）
                        if (outAlphaFinal < 0.98)
                            outAlphaFinal = saturate(outAlphaFinal + pow(1.0 - ndotv, 2.1) * 0.24 * (1.0 - outAlphaFinal) * stockLegGate);
                    }
                    else if (_StockingMode > 0.5)
                    {
                        // 真黑丝 / 彩色丝袜（如休息室常服黑丝、芙洛伦 P1 蓝丝袜、克罗丽科/可露凯黑丝）
                        // 暗部厚区（袜口/脚尖/绑带）保护，避免透肉过头；掠射角收深至天鹅绒质感
                        half thickZone = smoothstep(0.88, 0.995, albedo.a) * (1.0 - smoothstep(0.08, 0.28, baseLuma));
                        half fWeight = saturate(stockF * lerp(0.94, 0.52, thickZone));
                        half3 darkEdgeCol = color * _StockingFalloffColor.rgb;
                        // 深色黑丝在掠射边缘额外压实天鹅绒炭黑深度（匹配实机休息室/整备室黑丝对比度）
                        half isDarkStock = 1.0h - smoothstep(0.18h, 0.42h, dot(_StockingFalloffColor.rgb, kLinearLuma));
                        darkEdgeCol *= lerp(1.0h, 0.76h, isDarkStock * saturate(stockF));
                        color = lerp(color * _StockingCenterColor.rgb, darkEdgeCol, fWeight);
                        // 圆柱尼龙丝光带（深色黑丝压低 Linear 泛白油光并收窄波瓣，保留哑光天鹅绒微绒质感）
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
                        // 通用菲涅尔（金属/珍珠/绸缎/晶体，不掺丝袜启发式）
                        color = lerp(color * _StockingCenterColor.rgb, color * _StockingFalloffColor.rgb, saturate(stockF * 0.80));
                    }
                }

                // v22.4 ZZZ dark-tights upgrade (opt-in _ZzzTightsLift > 0).
                //  * _ZzzTightsRegion >= 0 selects the actual stocking region from the ZZZ five-region map instead
                //    of a global albedo threshold, so dark leather / hair / other dark cloth cannot be recoloured.
                //    (_ZzzTightsRegion < 0 keeps the albedo-luma fallback for outfits without a region map.)
                //  * Skin-through: the native per-region palette (v21RegionShadow/Shallow, already sRGB-decoded
                //    to linear) is the warm under-skin response. A view-Fresnel term keeps it at the front of
                //    the leg and fades to the deep stocking colour at grazing angles (same intent as the reference
                //    e03Refract matcap lobe: strongest at the front-facing thigh centre).
                //  * Fine nylon sheen: a narrow cool band at ndotv ~0.54, low energy (no broad white block).
                //  * No alpha / queue change, no additive _TransitionTex, albedo stays linear (never decoded twice).
                if (_ZzzTightsLift > 0.001h)
                {
                    half tLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half tLumaMask = 1.0h - smoothstep(0.004h, 0.100h, tLuma);
                    half tRegion = 1.0h;
                    if (_ZzzTightsRegion >= 0.0h)
                    {
                        half tr = SAMPLE_TEXTURE2D_LOD(_RegionMap, sampler_RegionMap, IN.uv0, 0).r;
                        half tid = tr >= 0.8h ? 0.0h : (tr >= 0.6h ? 1.0h : (tr >= 0.4h ? 2.0h : (tr >= 0.2h ? 3.0h : 4.0h)));
                        tRegion = 1.0h - step(0.5h, abs(tid - _ZzzTightsRegion));
                    }
                    half tMask = (_ZzzTightsRegion >= 0.0h ? tRegion : tLumaMask) * saturate(_ZzzTightsLift);
                    if (tMask > 0.001h)
                    {
                        half tFacing = saturate(ndotv);
                        half tRamp = saturate(ramp);
                        // v22.7 WS1 ZZZ tights: four-layer parametric look (gate / region / luma / tMask above unchanged).
                        //   L1 cool fabric base -> L2 warm skin-through -> L3 deep velvet edge -> L4 cool nylon sheen.
                        // L1: cool charcoal fabric body, ramp-graded.
                        half3 tTights227 = _ZzzTightsCoolColor.rgb * lerp(0.58h, 1.0h, tRamp);
                        // L2: restrained warm skin-through at the view-facing core; WarmPower shapes the falloff.
                        half tWarmFacing227 = pow(max(tFacing, 0.0001h), max(0.5h, (half)_ZzzTightsWarmPower));
                        half tWarmK227 = saturate(tWarmFacing227 * _ZzzTightsWarmth * lerp(0.55h, 1.0h, tRamp) * 0.85h);
                        tTights227 = lerp(tTights227, _ZzzTightsWarmColor.rgb * lerp(0.72h, 1.0h, tRamp), tWarmK227);
                        // L3: grazing-angle velvet edge toward the deep edge colour (EdgeGain / EdgePower).
                        half tEdgeF227 = pow(saturate(1.0h - tFacing), max(0.5h, (half)_ZzzTightsEdgePower));
                        half tEdgeK227 = saturate(tEdgeF227 * _ZzzTightsEdgeGain);
                        tTights227 = lerp(tTights227, _ZzzTightsEdgeColor.rgb * lerp(0.55h, 1.0h, tRamp), tEdgeK227);
                        // L4: soft cool nylon ridge - squared bell band around NylonCenter, half-width = NylonSoftness.
                        half tNylonX227 = (tFacing - _ZzzTightsNylonCenter) / max(0.05h, _ZzzTightsNylonSoftness);
                        half tNylonBand227 = saturate(1.0h - tNylonX227 * tNylonX227);
                        tNylonBand227 *= tNylonBand227;
                        half tNylonK227 = tNylonBand227 * _ZzzTightsNylonStrength * (0.50h + 0.50h * saturate(ndotl * 1.15h)) * lerp(0.55h, 1.0h, castShadow);
                        tTights227 += _ZzzTightsNylonColor.rgb * tNylonK227;
                        color = lerp(color, tTights227, saturate(tMask));
                    }
                }

                // v22.4 Endfield black-tights rebuild (opt-in: _EndfieldTightsLift=1 + _DetailMask = leg-bone UV mask).
                // Endfield tights are authored as near-black / low-chroma albedo inside shared cloth atlases; the
                // old toon path left them a flat dead grey. Recognition = UV-space leg mask baked from the LOD0
                // JOINTS_0/WEIGHTS_0 leg-bone weights (stored in the existing _DetailMask slot, which Endfield
                // does not use and MaterialBinder loads as linear 512px DXT1). The lift only fires on dark,
                // low-chroma texels inside that mask. No new texture / sampler is added.
                if (_EndfieldTightsLift > 0.001h)
                {
                    half etMask = saturate(_EndfieldTightsLift) * SAMPLE_TEXTURE2D(_DetailMask, sampler_DetailMask, IN.uv0).r;
                    // v22.5 WS5: luma gate removed; the leg-bone UV mask is the sole recognition gate.
                    if (etMask > 0.001h)
                    {
                        half etFacing = saturate(ndotv);
                        half etView = pow(etFacing, 1.35h);                    // facing centre sees skin through
                        half etRampK = lerp(0.55h, 1.0h, saturate(ramp));
                        half3 etSkin = half3(0.560h, 0.345h, 0.250h);          // warm linear flesh bounce
                        half etLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half3 etTint = etSkin * lerp(half3(1.0h, 1.0h, 1.0h), albedo.rgb / max(etLuma, 0.03h), 0.25h);
                        // view-dependent skin-through mix (strong at facing angles, charcoal at the silhouette)
                        color += etTint * (etMask * (0.055h + 0.125h * etView) * etRampK);
                        // soft nylon fabric sheen: a wide band around the cylinder mid-angle plus a grazing fuzz
                        half etBand = pow(saturate(1.0h - abs(etFacing - 0.56h) * 1.90h), 2.2h);
                        half etFuzz = pow(1.0h - etFacing, 3.6h);
                        half etSheen = (etBand * 0.62h + etFuzz * 0.38h) * lerp(0.45h, 1.0h, saturate(ramp));
                        half etLight = 0.045h + 0.055h * saturate(ndotl * 1.25h);
                        color += half3(0.44h, 0.41h, 0.43h) * (etSheen * etLight * etMask);
                    }
                }

                // 棚拍背侧方向性 Fresnel 边缘光（贴近少前2整备室侧逆光勾勒发丝/肩臂/大腿外廓，零 Alpha 穿帮）
                if (_RimStrength > 0.001)
                {
                    half rimF = pow(1.0 - ndotv, max(0.8, (float)_RimPower));
                    float3 rimStudioDir = normalize(float3(0.58, 0.46, 0.67));
                    half rimDirMask = saturate(dot(n, rimStudioDir) * 0.52h + 0.58h) * saturate((half)n.y * 0.25h + 0.82h);
                    half rimLightMask = saturate(dot(n, l) * 0.35h + 0.72h) * lerp(0.45h, 1.0h, castShadow);
                    half3 rimTintV21 = _RimColor.rgb;
                    if (_RegionRimTint > 0.001h)
                        rimTintV21 = lerp(rimTintV21, v21RegionShallow * 1.15h, saturate(_RegionRimTint));
                    color += rimTintV21 * rimF * rimDirMask * rimLightMask * _RimStrength * lerp(0.75, 1.25, saturate(1.0 - rmo.r));
                }

                // 通用丝绸/珠光边缘柔光（由原包 _GlitterRimIntensity / _GlitterRimFalloff 驱动）
                if (_GlitterRimIntensity > 0.001)
                {
                    half gRim = pow(1.0 - ndotv, max(0.5, (float)_GlitterRimFalloff));
                    color += half3(0.96, 0.97, 1.0) * gRim * _GlitterRimIntensity;
                }

                // P4：原包 _GlitterMap 星闪（cloth6_gitter_da，alpha=闪点遮罩），视角空间法线微移 + 闪烁
                if (_UseGlitterMap > 0.5)
                {
                    float3 glitNVS = mul((float3x3)UNITY_MATRIX_V, n);
                    float2 glitUV = IN.uv + glitNVS.xy * 0.004;
                    half glitA = SAMPLE_TEXTURE2D(_GlitterMap, sampler_GlitterMap, glitUV).a;
                    half glitMask = smoothstep(0.03, 0.72, glitA * (0.55 + 0.45 * _GlitterDensity));
                    half glitFacing = saturate(dot(n, viewDirWS));
                    half glitTwinkle = lerp(0.35, 1.0, pow(glitFacing, 2.0));
                    color += half3(1.0, 0.985, 0.955) * glitMask * _GlitterSpecIntensity * glitTwinkle * (0.2 + 0.8 * ramp) * 0.075;
                }

                // P4：原包晶体宝石（_UseMatcapRef=1）—— 视角空间 MatCap 折射反光 + _BlendTex(vol_d) 内部体积光晕
                if (_UseMatcapRef > 0.5)
                {
                    float3 gemViewWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    float3 gemNVS = mul((float3x3)UNITY_MATRIX_V, n);
                    float2 gemMatcapUV = gemNVS.xy * 0.5 + 0.5;
                    if (_MatcapNormalStrength > 0.001)
                    {
                        half3 gemNrmTex = SAMPLE_TEXTURE2D(_MatcapNormalTex, sampler_MatcapNormalTex, IN.uv).rgb * 2.0 - 1.0;
                        gemMatcapUV += gemNrmTex.xy * _MatcapNormalStrength;
                    }
                    half3 gemMatcap = SAMPLE_TEXTURE2D(_MatcapTex, sampler_MatcapTex, saturate(gemMatcapUV)).rgb;
                    half gemNdotV = saturate(abs(dot(n, gemViewWS)));
                    half gemFres = pow(1.0 - gemNdotV, max(0.05, (float)_MatcapRimPower));
                    half gemGain = saturate((float)_MatcapIntensity * 0.10) * (0.55 + 0.85 * gemFres * (float)_ReflectionIntensity * (float)_ReflectionFresnelF0);

                    half3 gemColor = color;
                    if (_UseVolumetricEffect > 0.5)
                    {
                        // _BlendTex = *_vol_d：中心=0（晶体内部）→ 轮廓=1
                        half gemVol = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, IN.uv).r;
                        half gemInside = 1.0 - gemVol;
                        half gemCore = pow(saturate((gemInside - _InsideColorBias) * _InsideColorContrast + 0.5), 0.65);
                        half gemHeight = saturate((gemInside - _InsideHeightBias) * _InsideHeightContrast);
                        float2 gemRefrUV = IN.uv + gemNVS.xy * gemHeight * 0.045;
                        half gemRefr = 1.0 - SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, saturate(gemRefrUV)).r;
                        half gemRefrCore = pow(saturate((gemRefr - _InsideColorBias) * _InsideColorContrast + 0.5), 0.65);
                        half gemBand = saturate(abs(gemRefrCore - gemCore) * 1.6);
                        // manifest schema 颜色限定 [0,1]：_InsideBaseColor 以原包 HDR 值 /2.9961 归一化存储，这里 ×3 还原
                        half3 gemInsideCol = min(_InsideBaseColor.rgb * 3.0, half3(2.0, 2.0, 2.0)) * 0.45;
                        // 内部折射层：核心透亮 + 随视角游动的折射亮带
                        gemColor = lerp(gemColor, gemColor * 0.42 + gemInsideCol * 0.58, saturate(gemCore * 0.72));
                        gemColor += gemInsideCol * gemBand * 0.28;
                        gemColor += gemMatcap * gemGain * (0.62 + 0.55 * gemCore);
                    }
                    else
                    {
                        gemColor += gemMatcap * gemGain;
                    }
                    // 晶体边缘晶光：由原包 _StockingFalloffColor（蓝 / 白）驱动的窄菲涅尔边缘光
                    gemColor += _StockingFalloffColor.rgb * pow(1.0 - gemNdotV, 2.6) * 0.55;
                    return half4(gemColor, opaqueOutAlpha);
                }

                // 原包头发天使环高光：_BlendTex = *_hair_spc.png；当 _UseSpecularUV2 > 0.5 时采样原厂 UV2（TEXCOORD1）
                // 使水平天使环精准环绕刘海与头顶，按发色染色并叠加柔和发丝次级丝光
                if (_UseBlendTex > 0.5 && _HairSpecStrength > 0.001)
                {
                    float3 hairViewDir = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    float2 hairBaseUV = (_UseSpecularUV2 > 0.5) ? IN.uv1 : IN.uv0;
                    float hairShift = clamp((hairViewDir.y - n.y * 0.25) * (float)_HairSpecViewShift, -0.18, 0.18);
                    float2 hairSpecUV = float2(hairBaseUV.x, saturate(hairBaseUV.y + hairShift));
                    half3 hairSpecTex = SAMPLE_TEXTURE2D(_BlendTex, sampler_BlendTex, hairSpecUV).rgb;
                    half hairSpecMask = max(hairSpecTex.r, max(hairSpecTex.g, hairSpecTex.b));
                    half hairNoV = pow(saturate(dot(n, hairViewDir)), 0.65h);
                    half hairNoL = saturate(dot(n, l));
                    half hairDrive = hairNoV * lerp(1.0h, hairNoL * 0.85h + 0.15h, (half)_HairSpecLightWeight) * lerp(0.35h, 1.0h, castShadow);
                    half3 hairRingTint = lerp(albedo.rgb * 1.55h + half3(0.14, 0.14, 0.16), mainLight.color.rgb, 0.52h);
                    color += hairRingTint * hairSpecMask * hairDrive * _HairSpecStrength;
                    // 发丝次级柔和丝光（丰富编发与长发层次）
                    float3 hairH = SafeNormalize(l + hairViewDir);
                    half hairSecondary = pow(saturate(dot(n, hairH)), 26.0h) * saturate(ndotl * 1.2h) * lerp(0.35h, 1.0h, castShadow);
                    color += hairRingTint * hairSecondary * (_HairSpecStrength * 0.16h);
                }

                // v22.7 WS1: non-GFL2 procedural double-lobe Kajiya-Kay angel ring. Mutually exclusive with the GFL2
                // _BlendTex ring above (_UseBlendTex < 0.5); no new sampler/texture. The strand tangent is rebuilt from
                // the UV gradients of TEXCOORD0 (v follows the strand); a degenerate gradient falls back to WorldDown.
                if (_UseBlendTex < 0.5 && _HairSpecStrength > 0.001 && _SpecialMode < 0.5)
                {
                    float3 hairV227 = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                    float3 hairH227 = SafeNormalize(l + hairV227);
                    float2 hairDUdx227 = ddx(IN.uv0);
                    float2 hairDUdy227 = ddy(IN.uv0);
                    float3 hairDPdx227 = ddx(IN.positionWS);
                    float3 hairDPdy227 = ddy(IN.positionWS);
                    float3 hairTanRaw227 = hairDPdx227 * hairDUdy227.y - hairDPdy227 * hairDUdx227.y;
                    float hairTanLen227 = length(hairTanRaw227);
                    float3 hairT227 = (hairTanLen227 > 1e-6) ? (hairTanRaw227 / hairTanLen227) : float3(0.0, -1.0, 0.0);
                    float hairSharp227 = clamp((float)_HairSpecAnisoSharpness, 4.0, 256.0);
                    half hairHalo227 = saturate(_HairSpecAnisoHalo);
                    half hairFlow227 = clamp((float)_HairSpecAnisoFlow, -1.0, 1.0);
                    // Existing knobs: _HairSpecViewShift -> tangent tilt, _HairSpecLightWeight -> NoL blend, _HairSpecStrength -> gain.
                    half hairShiftBase227 = clamp(_HairSpecViewShift, -1.0h, 1.0h) * 0.30h;
                    half hairFlowWave227 = sin((IN.uv0.x + IN.uv0.y * 0.5h) * 12.56637h) * hairFlow227 * 0.10h;
                    half hairShiftA227 = hairShiftBase227 + hairFlowWave227;
                    half hairShiftB227 = hairShiftBase227 * 0.35h - hairFlowWave227 * 0.65h - 0.06h;
                    float3 hairTA227 = SafeNormalize(hairT227 + n * hairShiftA227);
                    float3 hairTB227 = SafeNormalize(hairT227 + n * hairShiftB227);
                    float hairDotA227 = dot(hairTA227, hairH227);
                    float hairDotB227 = dot(hairTB227, hairH227);
                    float hairSinA227 = sqrt(saturate(1.0 - hairDotA227 * hairDotA227));
                    float hairSinB227 = sqrt(saturate(1.0 - hairDotB227 * hairDotB227));
                    float hairDirA227 = smoothstep(-0.25, 0.10, hairDotA227);
                    float hairDirB227 = smoothstep(-0.40, 0.10, hairDotB227);
                    // Sharp primary lobe + broad secondary halo lobe (double-lobe Kajiya-Kay, sin(T,H)^n with dir attenuation).
                    float hairLobeA227 = pow(hairSinA227, hairSharp227) * hairDirA227;
                    float hairLobeB227 = pow(hairSinB227, max(4.0, hairSharp227 * 0.16)) * hairDirB227;
                    half hairDrive227 = pow(saturate(dot(n, hairV227)), 0.65h)
                                      * lerp(1.0h, saturate(dot(n, l)) * 0.85h + 0.15h, (half)_HairSpecLightWeight)
                                      * lerp(0.35h, 1.0h, castShadow) * lerp(0.30h, 1.0h, saturate(ramp));
                    half3 hairRingTint227 = lerp(albedo.rgb * 1.55h + half3(0.14, 0.14, 0.16), mainLight.color.rgb, 0.52h);
                    half3 hairHaloTint227 = lerp(albedo.rgb * 1.20h + half3(0.06, 0.06, 0.07), mainLight.color.rgb, 0.30h);
                    color += hairRingTint227 * (hairLobeA227 * hairDrive227 * _HairSpecStrength);
                    color += hairHaloTint227 * (hairLobeB227 * hairDrive227 * _HairSpecStrength * hairHalo227 * 0.60h);
                }

                // 原包自发光（战术灯条 / 科技饰品）
                // v22.4: 外观「自发光」开关关闭时（_PetEmissionOff=1）跳过，其余渲染完全不变。
                if (_EmissiveIntensity > 0.001 && _PetEmissionOff < 0.5)
                {
                    if (_EndfieldEmissionOn > 0.5h)
                        color += SAMPLE_TEXTURE2D(_HighlightMap, sampler_BaseMap, IN.uv).rgb * _EmissiveColor.rgb * _EmissiveIntensity;
                    else
                        color += _EmissiveColor.rgb * _EmissiveIntensity;
                }

                color = ApplySoftFilmicShoulder(color, _FilmicShoulder);
                if (_EndfieldPlasticSoften > 0.001h)
                {
                    // v22.4 Endfield plastic-highlight compression (opt-in). The translucent-window shoulder
                    // only rolls off >0.86; a hot specular still reads as a flat white plastic dot. This second,
                    // luminance-only shoulder compresses the top 30% and tugs blown peaks slightly toward their
                    // own luma (kills the pure-white "plastic" core) without touching any colour below 0.70.
                    half psK = saturate(_EndfieldPlasticSoften);
                    half3 psCol = ApplySoftFilmicShoulder(color, psK);
                    float psL = dot(psCol, float3(0.2126, 0.7152, 0.0722));
                    float psPeak = smoothstep(0.70h, 1.02h, psL) * psK;
                    psCol = lerp(psCol, psL.xxx, 0.16h * psPeak);
                    psCol *= 1.0h - 0.10h * psPeak;
                    color = psCol;
                }
                if (_EndfieldSatLift > 0.5h)
                {
                    float eL = dot(color, float3(0.212673, 0.715152, 0.072175));
                    float eQ = clamp(eL - 0.5, 0.0, 0.5);
                    color = eL + (color - eL) * (eQ * eQ + 1.0);
                }
                // v22.5 WuWa 1311 tail finish: optional alpha floor + Fresnel edge thickening on top of the linear
                // _AlphaOpacityGain. Opt-in: _TailAlphaFloor/_TailFresnelGain default 0 => byte-identical legacy output.
                // tailCov gates both terms by the raw texture alpha so the 9.6% alpha==0 card texels stay fully clear
                // (an un-gated floor would recreate the hard grey cards v22.3 removed).
                half tailA = saturate(outAlphaFinal * _AlphaOpacityGain);
                half tailCov = smoothstep(0.004h, 0.060h, outAlphaFinal);
                tailA = max(tailA, saturate(_TailAlphaFloor) * tailCov);
                half tailEdge = pow(1.0 - saturate(ndotv), max(0.5, (float)_TailFresnelPower));
                tailA = saturate(tailA + tailEdge * _TailFresnelGain * tailCov * (1.0 - tailA));
                return half4(color, tailA);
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
            #pragma multi_compile _ USE_CLOTH_DELTA
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            struct ShadowAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                uint vertexID     : SV_VertexID;
            };

            struct ShadowVaryings
            {
                float4 positionCS : SV_POSITION;
                float2 uv         : TEXCOORD0;
            };

            ShadowVaryings ShadowPassVertex(ShadowAttributes IN)
            {
                ShadowVaryings OUT;
                float3 posOS = ApplyClothDelta(IN.vertexID, IN.positionOS.xyz);
                float3 posWS = TransformObjectToWorld(posOS);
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
                // 跳过眼部叠层（1/2）与透明薄纱（5），避免薄纱/叠层在脸部或身体投下实心黑块
                if ((_SpecialMode > 0.5 && _SpecialMode < 2.5) || (_SpecialMode >= 4.5 && _SpecialMode < 5.5))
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
            #pragma multi_compile _ USE_CLOTH_DELTA

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                half4  color      : COLOR;
                uint vertexID     : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                half   outlineMask : TEXCOORD0;
            };

            Varyings vertOutline(Attributes IN)
            {
                Varyings OUT;
                float3 posOS = ApplyClothDelta(IN.vertexID, IN.positionOS.xyz);
                float3 nOS = SafeNormalize(IN.normalOS);
                float3 extrudeN = nOS;
                float vertMask = 1.0;

                if (_UseSmoothOutline > 0.5)
                {
                    float3 tOS = SafeNormalize(IN.tangentOS.xyz);
                    tOS = SafeNormalize(tOS - nOS * dot(nOS, tOS));
                    float3 bOS = cross(nOS, tOS) * (IN.tangentOS.w < 0.0 ? -1.0 : 1.0);
                    float3 smoothTS = float3(IN.color.rgb) * 2.0 - 1.0;
                    float sLen = length(smoothTS);
                    if (sLen > 0.2)
                    {
                        smoothTS /= sLen;
                        extrudeN = SafeNormalize(tOS * smoothTS.x + bOS * smoothTS.y + nOS * smoothTS.z);
                    }
                    vertMask = saturate((float)IN.color.a);
                }

                // 相机距离自适应描边宽度：全身距 2.2m=1.0x，特写自动收细防粗黑边
                float3 posWS = TransformObjectToWorld(posOS);
                float camDist = length(_WorldSpaceCameraPos.xyz - posWS);
                float distScale = (_UseSmoothOutline > 0.5) ? clamp(camDist / 2.2, 0.48, 1.55) : 1.0;
                float width = _OutlineWidth * distScale * vertMask;

                posOS += extrudeN * width;
                OUT.positionHCS = TransformObjectToHClip(posOS);
                if (_UseSmoothOutline > 0.5 && width > 0.0)
                {
                    float zBias = 0.00012 * OUT.positionHCS.w;
                    #if defined(UNITY_REVERSED_Z)
                        OUT.positionHCS.z -= zBias;
                    #else
                        OUT.positionHCS.z += zBias;
                    #endif
                }

                // v22.7 WS1: non-GFL2 legacy outline only (the smooth branch above is untouched). With the authored
                // object-space _OutlineWidth the outline drops below one pixel at normal viewing distance, so add:
                //   * camera-distance compensation around the 2.2 m reference framing,
                //   * a ~1.4 px screen-space floor along the projected extrusion direction,
                //   * a small zBias (same 0.00012*w convention as the smooth branch).
                if (_UseSmoothOutline <= 0.5 && _OutlineWidth > 0.0)
                {
                    float4 legacyCenterHCS = TransformObjectToHClip(posOS - extrudeN * width);
                    float2 legacyCenterUV = legacyCenterHCS.xy / max(legacyCenterHCS.w, 1e-5);
                    float2 legacyEdgeUV = OUT.positionHCS.xy / max(OUT.positionHCS.w, 1e-5);
                    float2 legacyDeltaPx = (legacyEdgeUV - legacyCenterUV) * _ScaledScreenParams.xy * 0.5;
                    float legacyPxLen = length(legacyDeltaPx);
                    float legacyDistComp = clamp(camDist / 2.2, 0.48, 1.55);
                    float legacyTargetPx = max(legacyPxLen * legacyDistComp, 1.4);
                    float2 legacyDirPx = (legacyPxLen > 1e-4) ? (legacyDeltaPx / legacyPxLen) : float2(0.0, 1.0);
                    OUT.positionHCS.xy += legacyDirPx * ((legacyTargetPx - legacyPxLen) * 2.0 * OUT.positionHCS.w / max(_ScaledScreenParams.y, 1.0));
                    float legacyZBias = 0.00012 * OUT.positionHCS.w;
                    #if defined(UNITY_REVERSED_Z)
                        OUT.positionHCS.z -= legacyZBias;
                    #else
                        OUT.positionHCS.z += legacyZBias;
                    #endif
                }
                OUT.outlineMask = (_UseSmoothOutline > 0.5) ? (half)vertMask : 1.0h;
                return OUT;
            }

            half4 fragOutline(Varyings IN) : SV_Target
            {
                // v22.5 WS8: analytic AA for the interpolated smooth-normal/alpha outline mask.
                // Replaces hard clip(mask - 0.02): the transition is clamped to ~1 screen pixel via fwidth,
                // so partial-width masks (0<alpha<1) and mask borders no longer stair-step. Solid interior
                // (mask >= 1) still returns edge = 1 -> unchanged. Alpha output = coverage (the Outline pass
                // writes alpha with One OneMinusSrcAlpha, so the window alpha edge matches the RGB edge).
                half aa   = max(fwidth(IN.outlineMask), 1e-4h);
                half edge = smoothstep(0.02h - aa, 0.02h + aa, IN.outlineMask);
                clip(edge - 0.001h);
                return half4(_OutlineColor.rgb, _OutlineColor.a * edge);
            }
            ENDHLSL
        }
    }
}
