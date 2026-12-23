// DeskPet/AnimeToon_Endfield - independent Endfield-only hybrid PBR+NPR toon shader (v22.13).
// Unity 6000.0.8f1 / URP 17.0.3. Passes: ForwardLit, ShadowCaster, Outline, EyeThroughHair.
// Single UnityPerMaterial CBUFFER (SRP Batcher). 8 unique SAMPLER declarations (budget <= 16).
// Zero custom multi_compile keywords (no variant explosion). Zero HDR/Bloom dependency.
// v22.13: calibrated Endfield studio exposure + crevice-remapped _ParamMap.B AO (crisp white cloth,
// luminous face preserved) + unified opt-in 4-layer tightsProfile aligned with live TightsTuner UI.
// Material families (_EndfieldFamily):
//   0 = Cloth / Techwear / Armor (native _ParamMap RGBA: R=Metallic, G=SpecScale, B=AO, A=Smoothness)
//   1 = Body Skin (native 32^3 Shadow LUT + DiffRamp + warm peach terminator SSS + soft skin spec)
//   2 = Hair (native _HairSplitNormalMap RGBA + _ParamMap RGBA + dual-lobe Kajiya-Kay anisotropy)
//   3 = Eye / Iris (corneal _EyeMatcapMap + lower-iris translucency + clean sclera + soft lid depth)
//   4 = Face (Head_Local-aligned native RG _FaceSdfMap + _FaceMaskMap + _FaceHlMap + warm skin LUT)
//   5 = Brow / Eyelash (clean tinted cutout/opaque with optional Stencil brow-through-hair)
//   6 = Translucent / Blend Cloth (soft semi-transparent techwear with clean Fresnel + zero black/white fringe)
Shader "DeskPet/AnimeToon_Endfield"
{
    Properties
    {
        // ---- Textures (13 slots sharing 8 unique SAMPLERs; budget <= 16) ----
        _BaseMap ("Base Map (sRGB)", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1,1,1,1)
        _BumpMap ("Normal Map (Linear RG)", 2D) = "bump" {}
        _HairSplitNormalMap ("Hair Split Normal (Linear RGBA: RG=Strand, BA=Aniso)", 2D) = "bump" {}
        _ParamMap ("Native Param Map _p/_m (Linear RGBA: R=Metal/Flip, G=Spec/Aniso, B=AO, A=Smooth)", 2D) = "white" {}
        _RampMap ("Diff Ramp Map _rd (Linear Clamp 256x1 RGBA)", 2D) = "white" {}
        _SpecRampMap ("Spec Ramp Map _rs (sRGB Clamp 256x256)", 2D) = "white" {}
        _ShadowLutTex ("Shadow 3D LUT 32^3 (Linear Clamp 1024x32)", 2D) = "white" {}
        _FaceSdfMap ("Face SDF Map _sdf (Linear RG)", 2D) = "white" {}
        _FaceMaskMap ("Face Mask Map _cm_m (Linear RGBA)", 2D) = "white" {}
        _FaceHlMap ("Face Highlight Map _hl_m (sRGB)", 2D) = "black" {}
        _EmissionMap ("Emission Map _e (sRGB)", 2D) = "black" {}
        _EyeMatcapMap ("Eye Corneal MatCap (sRGB Clamp RGBA)", 2D) = "black" {}
        _HairlineMask ("Hairline Strand Breakup Mask (Linear)", 2D) = "white" {}
        _TightsMask ("Leg-Bone Black Tights UV Mask (Linear)", 2D) = "black" {}

        // ---- Render state ----
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendAlpha ("Dst Blend Alpha", Float) = 10
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _ForceOpaqueAlpha ("Force Opaque Alpha", Float) = 0
        _SolidAlphaFix ("Solid Alpha Fix", Float) = 0

        // ---- Stencil / Brow-Through-Hair (default OFF) ----
        _EndfieldStencilRef ("Stencil Ref (16=Hair)", Float) = 0
        _EndfieldStencilPass ("Stencil Pass (0=Keep, 2=Replace)", Float) = 0
        _EyeThroughAlpha ("Brow/Eye-Through-Hair Opacity", Range(0, 1)) = 0
        _EyeThroughDesat ("Sclera Suppress", Range(0, 1)) = 0.70

        // ---- Family & Feature Gates ----
        _EndfieldFamily ("Family (0=Cloth,1=Skin,2=Hair,3=Eye,4=Face,5=Brow,6=BlendCloth)", Float) = 0
        _SpecialMode ("Legacy Compat Mode (0=Default,3=Eye,4=Face)", Float) = 0
        _HasParamMap ("Has Native Param Map _p/_m", Float) = 0
        _HasSpecRamp ("Has Native Spec Ramp _rs", Float) = 0
        _HasDiffRamp ("Has Native Diff Ramp _rd", Float) = 0
        _HasHairSplitNormal ("Has Hair Split Normal _hn", Float) = 0
        _HasHairlineMask ("Has Hairline Mask", Float) = 0
        _HasEyeMatcap ("Has Eye MatCap", Float) = 0
        _HasFaceSdf ("Has Face SDF + Mask", Float) = 0
        _HasFaceHl ("Has Face Highlight Map", Float) = 0
        _HasEmissionMap ("Has Emission Map _e", Float) = 0

        // ---- Normals & Diffuse / Shadow ----
        _NormalStrength ("Normal Strength", Range(0, 1.5)) = 0.0
        _HairSplitNormalStrength ("Hair Aniso Split Normal Strength", Range(0, 1.5)) = 0.85
        _ShadowColor ("Shadow Tint Color", Color) = (0.78, 0.80, 0.88, 1)
        _ShadowOffset ("Shadow NdotL Offset", Range(-0.5, 0.6)) = 0.16
        _ShadowSmooth ("Shadow Feather Smoothness", Range(0.02, 0.5)) = 0.14
        _ShadowFloor ("Shadow Brightness Floor", Range(0.35, 1.0)) = 0.68
        _RampStrength ("Diff Ramp Strength", Range(0, 1)) = 0.65
        _AoStrength ("Param.B Crevice AO Strength", Range(0, 1)) = 0.42
        _ReceiveShadowStrength ("Cast Shadow Strength", Range(0, 1)) = 0.55
        _ShadowLutSize ("Shadow 3D LUT Size", Float) = 32
        _ShadowLutFlipV ("Shadow 3D LUT Flip V", Float) = 1
        _ShadowLutStrength ("Shadow 3D LUT Strength", Range(0, 1)) = 0.0
        _SkinSssStrength ("Skin Terminator SSS Warmth", Range(0, 1)) = 0.45
        _SkinSssColor ("Skin SSS Tint", Color) = (0.98, 0.48, 0.32, 1)

        // ---- PBR-NPR Cloth / Metal / Leather Specular & Studio IBL ----
        _SpecStrength ("Specular Strength", Range(0, 2.5)) = 1.0
        _MetallicScale ("Metallic Scale (_p.r)", Range(0, 1.5)) = 1.0
        _SmoothnessScale ("Smoothness Scale (_p.a)", Range(0, 1.5)) = 1.0
        _DefaultSmoothness ("Fallback Smoothness (no _p)", Range(0, 1)) = 0.28
        _DefaultMetallic ("Fallback Metallic (no _p)", Range(0, 1)) = 0.0
        _EnvReflStrength ("Studio IBL Reflection Strength", Range(0, 2.0)) = 0.85
        _FabricSheenStrength ("Matte Fabric Micro-Velvet Sheen", Range(0, 0.5)) = 0.10
        _SpecRampWeight ("Spec Ramp Tint Weight", Range(0, 1)) = 0.45
        _RimStrength ("Rim Light Strength", Range(0, 1)) = 0.14
        _RimPower ("Rim Light Power", Range(1.0, 10.0)) = 4.2
        _RimColor ("Rim Light Color", Color) = (0.96, 0.97, 1.0, 1)

        // ---- Hair Dual-Lobe Anisotropic Angel Ring ----
        _HairAnisoStrength ("Hair Aniso Ring Strength", Range(0, 2.0)) = 0.85
        _HairShift1 ("Hair Primary Shift", Range(-1, 1)) = -0.10
        _HairShift2 ("Hair Secondary Halo Shift", Range(-1, 1)) = 0.16
        _HairExp1 ("Hair Primary Sharpness", Range(8, 200)) = 64.0
        _HairExp2 ("Hair Halo Sharpness", Range(4, 64)) = 14.0
        _HairStrandBreakup ("Hair Strand Breakup Strength", Range(0, 1)) = 0.35
        _HairAnisoColor ("Hair Aniso Tint", Color) = (1.0, 0.99, 0.97, 1)

        // ---- Face SDF & Eye ----
        _FaceShadowStrength ("Face SDF Shadow Strength", Range(0, 1)) = 0.72
        _FaceShadowSmooth ("Face SDF Feather", Range(0.05, 0.5)) = 0.22
        _FaceReceiveShadow ("Face Bangs Cast Shadow", Range(0, 1)) = 0.22
        _FaceHlStrength ("Face Highlight Strength", Range(0, 1)) = 0.35
        _EyeMatcapStrength ("Eye MatCap Corneal Strength", Range(0, 1.5)) = 0.65
        _EyeLowerBounce ("Eye Lower Iris Translucency", Range(0, 0.6)) = 0.22
        _EyeUpperLidShadow ("Eye Upper Lid Depth", Range(0, 0.5)) = 0.20

        // ---- Unified Tights Profile (v22.13, aligned with AnimeToon_ZZZ + TightsTuner live UI; default OFF) ----
        _TightsEnabled ("Tights Profile Enabled", Float) = 0
        _HasTightsMask ("Use _TightsMask UV Gate (0=Full Mesh, 1=Masked)", Float) = 0
        _TightsTransmitStrength ("Tights Transmit Strength", Range(0, 1)) = 0.44
        _TightsTransmitPower ("Tights Transmit Power", Range(0.25, 8)) = 1.35
        _TightsTransmitColor ("Tights Transmit Color", Color) = (0.46, 0.33, 0.28, 1)
        _TightsEdgeStrength ("Tights Edge Strength", Range(0, 1)) = 0.78
        _TightsEdgePower ("Tights Edge Power", Range(0.25, 8)) = 2.65
        _TightsEdgeColor ("Tights Velvet Edge Color", Color) = (0.007, 0.008, 0.012, 1)
        _TightsSheenStrength ("Tights Fine Nylon Sheen", Range(0, 1)) = 0.085
        _TightsSheenColor ("Tights Sheen Color", Color) = (0.52, 0.56, 0.66, 1)
        _TightsSheenCenter ("Tights Sheen Center", Range(0, 1)) = 0.53
        _TightsSheenWidth ("Tights Sheen Width", Range(0.05, 1)) = 0.36
        _TightsBasePreserve ("Tights Base Preserve", Range(0, 1)) = 0.72
        // Legacy v22.10 tights properties (default OFF, kept for manifest backward compat)
        _EndfieldTightsLift ("Legacy Black Tights Skin-Through Strength", Range(0, 1)) = 0.0
        _TightsSkinColor ("Legacy Tights Warm Flesh Tint", Color) = (0.64, 0.42, 0.32, 1)

        // ---- Emissive & Post ----
        _EmissiveColor ("Emissive Color", Color) = (1, 1, 1, 1)
        _EmissiveIntensity ("Emissive Intensity", Range(0, 5)) = 0.0
        _FilmicShoulder ("LDR Filmic Shoulder", Range(0, 1)) = 0.85
        _EndfieldSatLift ("Endfield Saturation Lift", Range(0, 1)) = 0.35

        // ---- Adaptive Restraint Outline ----
        _OutlineWidth ("Outline Width", Range(0, 0.01)) = 0.00065
        _OutlineColor ("Outline Fallback Color", Color) = (0.16, 0.14, 0.17, 1)
        _OutlineMinPixels ("Outline Min Screen Pixels", Range(0, 3)) = 0.65
        _OutlineMaxPixels ("Outline Max Screen Pixels", Range(0.5, 5)) = 1.65
        _OutlineSoftEdge ("Outline Soft Grazing AA", Range(0.05, 1)) = 0.30
        _OutlineAlbedoBlend ("Outline Adaptive BaseColor Blend", Range(0, 1)) = 0.82
    }

    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _Cutoff;
            half _ZWrite;
            half _ForceOpaqueAlpha, _SolidAlphaFix;
            half _EndfieldStencilRef, _EndfieldStencilPass;
            half _EyeThroughAlpha, _EyeThroughDesat;
            half _EndfieldFamily, _SpecialMode;
            half _HasParamMap, _HasSpecRamp, _HasDiffRamp;
            half _HasHairSplitNormal, _HasHairlineMask;
            half _HasEyeMatcap, _HasFaceSdf, _HasFaceHl, _HasEmissionMap;
            half _NormalStrength, _HairSplitNormalStrength;
            half4 _ShadowColor;
            half _ShadowOffset, _ShadowSmooth, _ShadowFloor;
            half _RampStrength, _AoStrength, _ReceiveShadowStrength;
            half _ShadowLutSize, _ShadowLutFlipV, _ShadowLutStrength;
            half _SkinSssStrength;
            half4 _SkinSssColor;
            half _SpecStrength, _MetallicScale, _SmoothnessScale;
            half _DefaultSmoothness, _DefaultMetallic;
            half _EnvReflStrength, _FabricSheenStrength, _SpecRampWeight;
            half _RimStrength, _RimPower;
            half4 _RimColor;
            half _HairAnisoStrength, _HairShift1, _HairShift2;
            half _HairExp1, _HairExp2, _HairStrandBreakup;
            half4 _HairAnisoColor;
            half _FaceShadowStrength, _FaceShadowSmooth, _FaceReceiveShadow, _FaceHlStrength;
            half _EyeMatcapStrength, _EyeLowerBounce, _EyeUpperLidShadow;
            half _TightsEnabled, _HasTightsMask;
            half _TightsTransmitStrength, _TightsTransmitPower;
            half4 _TightsTransmitColor;
            half _TightsEdgeStrength, _TightsEdgePower;
            half4 _TightsEdgeColor;
            half _TightsSheenStrength, _TightsSheenCenter, _TightsSheenWidth;
            half4 _TightsSheenColor;
            half _TightsBasePreserve;
            half _EndfieldTightsLift;
            half4 _TightsSkinColor;
            half4 _EmissiveColor;
            half _EmissiveIntensity, _FilmicShoulder, _EndfieldSatLift;
            float _OutlineWidth;
            half4 _OutlineColor;
            half _OutlineMinPixels, _OutlineMaxPixels, _OutlineSoftEdge, _OutlineAlbedoBlend;
        CBUFFER_END

        // Global frame vectors populated by PetCharacterManager (Head_Local for Endfield).
        float4 _FaceHeadFwdWS;
        float4 _FaceHeadRightWS;
        float4 _FaceHeadPosWS;
        float4 _FaceHeadUpWS;
        float _PetEmissionOff;

        // 8 unique SAMPLER declarations (budget <= 16).
        TEXTURE2D(_BaseMap);            SAMPLER(sampler_BaseMap);
        TEXTURE2D(_FaceHlMap);
        TEXTURE2D(_EmissionMap);

        TEXTURE2D(_BumpMap);            SAMPLER(sampler_BumpMap);
        TEXTURE2D(_HairSplitNormalMap);

        TEXTURE2D(_ParamMap);           SAMPLER(sampler_ParamMap);
        TEXTURE2D(_HairlineMask);
        TEXTURE2D(_TightsMask);

        TEXTURE2D(_RampMap);            SAMPLER(sampler_RampMap);
        TEXTURE2D(_SpecRampMap);        SAMPLER(sampler_SpecRampMap);
        TEXTURE2D(_ShadowLutTex);       SAMPLER(sampler_ShadowLutTex);

        TEXTURE2D(_FaceSdfMap);         SAMPLER(sampler_FaceSdfMap);
        TEXTURE2D(_FaceMaskMap);

        TEXTURE2D(_EyeMatcapMap);       SAMPLER(sampler_EyeMatcapMap);

        // ---- Color Space & Tone Helpers ----
        half EfSrgbToLinearCh(half c)
        {
            c = saturate(c);
            return c <= 0.04045h ? (c / 12.92h) : pow((c + 0.055h) / 1.055h, 2.4h);
        }

        half3 EfSrgbToLinear(half3 c)
        {
            return half3(EfSrgbToLinearCh(c.r), EfSrgbToLinearCh(c.g), EfSrgbToLinearCh(c.b));
        }

        half EfLinearToSrgbCh(half c)
        {
            c = saturate(c);
            return c <= 0.0031308h ? (c * 12.92h) : (1.055h * pow(c, 1.0h / 2.4h) - 0.055h);
        }

        half3 EfLinearToSrgb(half3 c)
        {
            return half3(EfLinearToSrgbCh(c.r), EfLinearToSrgbCh(c.g), EfLinearToSrgbCh(c.b));
        }

        half3 EfRgbToHsv(half3 c)
        {
            half4 K = half4(0.0h, -1.0h / 3.0h, 2.0h / 3.0h, -1.0h);
            half4 p = lerp(half4(c.bg, K.wz), half4(c.gb, K.xy), step(c.b, c.g));
            half4 q = lerp(half4(p.xyw, c.r), half4(c.r, p.yzx), step(p.x, c.r));
            half d = q.x - min(q.w, q.y);
            half e = 1.0e-4h;
            return half3(abs(q.z + (q.w - q.y) / (6.0h * d + e)), d / (q.x + e), q.x);
        }

        half3 EfHsvToRgb(half3 c)
        {
            half4 K = half4(1.0h, 2.0h / 3.0h, 1.0h / 3.0h, 3.0h);
            half3 p = abs(frac(c.xxx + K.xyz) * 6.0h - K.www);
            return c.z * lerp(K.xxx, saturate(p - K.xxx), c.y);
        }

        // LDR C1 filmic highlight shoulder (strictly identity <= 0.86, prevents dead-white clipping while letting crisp whites breathe).
        half3 EfFilmicShoulder(half3 col, half strength)
        {
            if (strength <= 0.001h) return col;
            const half knee = 0.86h;
            const half headroom = 0.14h;
            half3 over = max(col - knee, 0.0h);
            half3 rolled = min(col, knee) + (headroom * over) / (over + headroom);
            return lerp(col, rolled, strength);
        }

        // Endfield 32^3 packed 1024x32 Shadow Color LUT (on linear base albedo).
        half3 EfSampleShadowLut(half3 albedoLinear)
        {
            float n = max((float)_ShadowLutSize, 2.0);
            float3 enc = EfLinearToSrgb(saturate(albedoLinear)) * (n - 1.0);
            float b0 = floor(enc.b);
            float b1 = min(b0 + 1.0, n - 1.0);
            float v = (_ShadowLutFlipV > 0.5h) ? ((enc.g + 0.5) / n) : (1.0 - (enc.g + 0.5) / n);
            float3 l0 = SAMPLE_TEXTURE2D_LOD(_ShadowLutTex, sampler_ShadowLutTex, float2((b0 * n + enc.r + 0.5) / (n * n), v), 0).rgb;
            float3 l1 = SAMPLE_TEXTURE2D_LOD(_ShadowLutTex, sampler_ShadowLutTex, float2((b1 * n + enc.r + 0.5) / (n * n), v), 0).rgb;
            return EfSrgbToLinear(lerp(l0, l1, enc.b - b0));
        }

        // Toksvig-style screen-space normal variance specular AA (prevents zipper/buckle aliasing).
        half EfSpecularAA(float3 nWS, half a)
        {
            float3 dndx = ddx(nWS);
            float3 dndy = ddy(nWS);
            float variance = 0.18 * (dot(dndx, dndx) + dot(dndy, dndy));
            float kernelRough2 = min(2.0 * variance, 0.18);
            return (half)sqrt(min((float)a * (float)a + kernelRough2, 1.0));
        }

        // GGX Normal Distribution + Smith-Schlick Visibility (energy-conserving PBR core).
        half EfGGXSpec(half ndoth, half ndotv, half ndotl, half a)
        {
            half a2 = max(a * a, 0.002h);
            half denom = (ndoth * ndoth) * (a2 - 1.0h) + 1.0h;
            half D = a2 / max(3.14159265h * denom * denom, 1.0e-4h);
            half k = (a + 1.0h) * (a + 1.0h) * 0.125h;
            half gv = ndotv / max(ndotv * (1.0h - k) + k, 1.0e-4h);
            half gl = ndotl / max(ndotl * (1.0h - k) + k, 1.0e-4h);
            return min(D * gv * gl / max(4.0h * ndotv * ndotl, 0.05h), 12.0h);
        }

        // Analytic EnvBRDF approximation (Lazarov / Endfield Qz0g style) for clean studio IBL.
        half3 EfEnvBRDF(half3 f0, half roughness, half ndotv)
        {
            half gloss = 1.0h - roughness;
            half fres = pow(1.0h - saturate(ndotv), 5.0h);
            half3 maxF = max(half3(gloss, gloss, gloss), f0);
            return f0 + (maxF - f0) * fres;
        }

        // Analytic Endfield tactical studio environment (overhead cool-white softbox + side rim strip + warm floor bounce).
        half3 EfEvalStudioEnv(float3 reflDirWS, half roughness)
        {
            half gloss = saturate(1.0h - roughness);
            half sharpExp = lerp(4.0h, 64.0h, gloss * gloss);
            half broadExp = lerp(1.8h, 10.0h, gloss);

            float3 keyPanel  = normalize(float3(-0.32, 0.82, -0.47));
            float3 rimPanel  = normalize(float3( 0.74, 0.38,  0.55));
            float3 fillPanel = normalize(float3(-0.62, 0.22, -0.75));

            half keyPeak  = pow(saturate(dot(reflDirWS, keyPanel)),  sharpExp) * 1.22h
                          + pow(saturate(dot(reflDirWS, keyPanel)),  broadExp) * 0.26h;
            half rimPeak  = pow(saturate(dot(reflDirWS, rimPanel)),  sharpExp * 0.85h) * 0.88h
                          + pow(saturate(dot(reflDirWS, rimPanel)),  broadExp) * 0.18h;
            half fillPeak = pow(saturate(dot(reflDirWS, fillPanel)), broadExp) * 0.22h;

            // Crisp horizon contrast band gives brushed metal realistic sci-fi reflections.
            half skyBand = smoothstep(-0.22h, 0.58h, (half)reflDirWS.y);
            half3 envBase = lerp(half3(0.13h, 0.14h, 0.18h), half3(0.50h, 0.53h, 0.60h), skyBand);
            return envBase * 0.52h
                 + half3(1.00h, 0.99h, 0.97h) * keyPeak
                 + half3(0.84h, 0.92h, 1.00h) * rimPeak
                 + half3(1.00h, 0.95h, 0.90h) * fillPeak;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
            Stencil
            {
                Ref [_EndfieldStencilRef]
                WriteMask 16
                Comp Always
                Pass [_EndfieldStencilPass]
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
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
                float2 uv1        : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 normalWS    : TEXCOORD0;
                float4 tangentWS   : TEXCOORD1;
                float3 positionWS  : TEXCOORD2;
                float2 uv          : TEXCOORD3;
                float2 uv0         : TEXCOORD4;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posOS = IN.positionOS.xyz;
                OUT.positionHCS = TransformObjectToHClip(posOS);
                OUT.positionWS = TransformObjectToWorld(posOS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                float tLen = length(IN.tangentOS.xyz);
                float3 tanWS = (tLen > 1e-4) ? TransformObjectToWorldDir(IN.tangentOS.xyz) : float3(0.0, 0.0, 0.0);
                float tanSign = (IN.tangentOS.w < 0.0) ? -1.0 : 1.0;
                OUT.tangentWS = float4(tanWS, (tLen > 1e-4) ? (tanSign * GetOddNegativeScale()) : 0.0);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.uv0 = IN.uv;
                return OUT;
            }

            void BuildTBN(float3 nWS, float4 tangentWS, float3 posWS, float2 uv, out float3 tWS, out float3 bWS)
            {
                if (abs(tangentWS.w) > 0.5 && dot(tangentWS.xyz, tangentWS.xyz) > 1e-5)
                {
                    tWS = SafeNormalize(tangentWS.xyz - nWS * dot(tangentWS.xyz, nWS));
                    bWS = SafeNormalize(cross(nWS, tWS) * tangentWS.w);
                }
                else
                {
                    float3 u = cross(ddy(posWS), nWS);
                    float3 v = cross(nWS, ddx(posWS));
                    float2 dx = ddx(uv), dy = ddy(uv);
                    float3 t = u * dx.x + v * dy.x;
                    float3 b = u * dx.y + v * dy.y;
                    float inv = rsqrt(max(1e-20, max(dot(t, t), dot(b, b))));
                    tWS = t * inv;
                    bWS = b * inv;
                }
            }

            half4 frag(Varyings IN, half facing : VFACE) : SV_Target
            {
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;

                // Alpha contract: honor _Cutoff, guarantee solid 1.0 alpha on opaque/cutout desktop surfaces.
                half forceOpaque = (_ForceOpaqueAlpha > 0.5h && _ZWrite > 0.5h && _Cutoff <= 0.001h) ? 1.0h : 0.0h;
                if (forceOpaque < 0.5h) clip(albedo.a - _Cutoff);
                half outAlpha = (forceOpaque > 0.5h || _SolidAlphaFix > 0.5h) ? 1.0h : albedo.a;

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half rawShadow = mainLight.shadowAttenuation;
                float3 l = normalize(mainLight.direction);
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                float3 geomN = SafeNormalize(IN.normalWS) * (facing < 0.0 ? -1.0 : 1.0);
                float3 n = geomN;

                // Effective family (supports both _EndfieldFamily and legacy _SpecialMode compatibility).
                int fam = (int)round(_EndfieldFamily);
                if (fam == 0 && _SpecialMode >= 2.5h && _SpecialMode < 3.5h) fam = 3;
                if (fam == 0 && _SpecialMode >= 3.5h && _SpecialMode < 4.5h) fam = 4;

                // =========================================================================
                // FAMILY 3: EYE / IRIS (Corneal MatCap + Lower-Iris Caustic + Clean Sclera)
                // =========================================================================
                if (fam == 3)
                {
                    float ndotlEye = dot(n, l) * 0.5 + 0.5;
                    half eyeShadow = lerp(0.94h, 1.0h, rawShadow);
                    half3 eyeShade = lerp(half3(0.96h, 0.96h, 0.99h), half3(1.09h, 1.09h, 1.09h), smoothstep(0.15, 0.85, ndotlEye)) * eyeShadow;
                    half3 eyeCol = albedo.rgb * eyeShade;

                    // Separate chroma-bearing iris from clean white sclera.
                    half maxC = max(albedo.r, max(albedo.g, albedo.b));
                    half minC = min(albedo.r, min(albedo.g, albedo.b));
                    half chroma = maxC - minC;
                    half luma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half irisMask = saturate(smoothstep(0.05h, 0.16h, chroma) + (1.0h - smoothstep(0.30h, 0.65h, luma)) * 0.65h);

                    // Subtle upper-lid curved depth shadow (view-space normal Y) & translucent lower-iris glow.
                    float3 nVS = SafeNormalize(mul((float3x3)UNITY_MATRIX_V, n));
                    half upperLid = smoothstep(0.05h, 0.55h, (half)nVS.y);
                    eyeCol *= lerp(half3(1.0h, 1.0h, 1.0h), half3(0.76h, 0.74h, 0.82h), upperLid * _EyeUpperLidShadow);

                    half lowerArc = saturate(-nVS.y * 0.85h + 0.25h) * (1.0h - upperLid);
                    half3 irisBounce = lerp(albedo.rgb, half3(0.95h, 0.97h, 1.0h), 0.25h);
                    eyeCol += irisBounce * (lowerArc * irisMask * _EyeLowerBounce * 0.55h);

                    // Native Endfield Corneal MatCap (t_actor_common_matcap_*_d.png).
                    if (_HasEyeMatcap > 0.5h && _EyeMatcapStrength > 0.001h)
                    {
                        float2 mcUV = saturate(nVS.xy * 0.48 + 0.5);
                        mcUV.y = 1.0 - mcUV.y;
                        half4 mc = SAMPLE_TEXTURE2D(_EyeMatcapMap, sampler_EyeMatcapMap, mcUV);
                        half mcMask = lerp(0.18h, 1.0h, irisMask);
                        half3 mcAdd = (mc.rgb * 0.85h + mc.a * half3(0.95h, 0.97h, 1.0h) * 0.45h) * _EyeMatcapStrength * mcMask;
                        eyeCol += mcAdd * lerp(0.55h, 1.0h, rawShadow);
                    }

                    // Crisp subtle corneal catchlight.
                    float3 eyeH = SafeNormalize(l + viewDirWS);
                    half eyeGlint = pow(saturate(dot(n, eyeH)), 96.0h) * rawShadow * irisMask;
                    eyeCol += half3(1.0h, 0.99h, 0.97h) * (eyeGlint * 0.22h);

                    eyeCol = EfFilmicShoulder(eyeCol, _FilmicShoulder * 0.65h);
                    return half4(eyeCol, outAlpha);
                }

                // =========================================================================
                // FAMILY 4: FACE (Head_Local Native RG SDF + CM_M Mask + Warm Skin LUT + HL)
                // =========================================================================
                if (fam == 4)
                {
                    float ndotlFace = dot(n, l) * 0.5 + 0.5;
                    half faceSmooth = smoothstep(0.18, 0.88, ndotlFace);

                    // Clean luminous front-lit base skin (no grey muddiness).
                    half3 shadowAlb = albedo.rgb;
                    if (_ShadowLutStrength > 0.001h)
                    {
                        half3 lutAlb = EfSampleShadowLut(albedo.rgb);
                        shadowAlb = lerp(albedo.rgb, lutAlb, saturate(_ShadowLutStrength));
                    }
                    half3 warmShadowTint = lerp(half3(0.965h, 0.888h, 0.855h), _ShadowColor.rgb, 0.16h);
                    half3 faceShadowCol = shadowAlb * (warmShadowTint * 1.025h);
                    half3 faceLitCol = albedo.rgb * half3(1.055h, 1.045h, 1.035h);

                    half faceLit = faceSmooth;
                    half cmRimMask = 0.0h;

                    if (_HasFaceSdf > 0.5h)
                    {
                        float3 faceFwdWS = normalize(TransformObjectToWorldDir(float3(0.0, 0.0, 1.0)));
                        float3 faceRightWS = normalize(TransformObjectToWorldDir(float3(1.0, 0.0, 0.0)));
                        if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                        {
                            faceFwdWS = normalize(_FaceHeadFwdWS.xyz);
                            faceRightWS = normalize(_FaceHeadRightWS.xyz);
                        }

                        // Project main light onto head horizontal plane (using true Head_Local fwd/right!).
                        float efF = dot(l, faceFwdWS);
                        float efS = dot(l, faceRightWS);
                        float2 efL = float2(efS, efF) / max(length(float2(efS, efF)), 1e-4);
                        float efT = clamp(efL.y, -1.0, 1.0);
                        float2 efUV = (efS < 0.0) ? IN.uv0 : float2(1.0 - IN.uv0.x, IN.uv0.y);

                        half2 sdfRG = SAMPLE_TEXTURE2D(_FaceSdfMap, sampler_FaceSdfMap, efUV).rg;
                        half4 cmMask = SAMPLE_TEXTURE2D(_FaceMaskMap, sampler_FaceSdfMap, IN.uv0);
                        cmRimMask = saturate(cmMask.r);

                        float sdfVal = 0.5 * (sdfRG.r + sdfRG.g);
                        // Gentle forward-bias (+0.12) keeps frontal desktop view bright and luminous while
                        // turning cleanly into sculptural anime cheek/nose shadows as the head turns!
                        float efE = clamp(0.5 - 0.5 * clamp(efT + 0.12, -1.0, 1.0), 0.001, 0.999);
                        float efK = smoothstep(max(2.0 * efE - 1.0, 0.0), min(2.0 * efE, 1.0), sdfVal);
                        float efX = 2.0 * efK - 1.0 + max(efT, 0.0);
                        // cmMask.g blends SDF cleanly to NdotL on ears/neck/jaw transitions.
                        efX = lerp(efX, dot(n, l) - 0.22, saturate(cmMask.g));
                        half efBand = saturate(efX * 0.5 + 0.5);
                        half fHalf = max(0.08h, _FaceShadowSmooth);
                        half sdfLit = smoothstep(0.5h - fHalf, 0.5h + fHalf, efBand);
                        faceLit = lerp(faceSmooth, sdfLit, saturate(_FaceShadowStrength));
                    }

                    half3 faceCol = lerp(faceShadowCol, faceLitCol, faceLit);

                    // Subtle rosy peach subsurface band right on the lit/shadow terminator.
                    half faceTerm = 4.0h * faceLit * (1.0h - faceLit);
                    faceCol += albedo.rgb * _SkinSssColor.rgb * (faceTerm * _SkinSssStrength * 0.16h);

                    // Native face highlight (_hl_m.png) with subtle view parallax (nose tip / cheek / lip).
                    if (_HasFaceHl > 0.5h && _FaceHlStrength > 0.001h)
                    {
                        float3 fRight = (dot(_FaceHeadRightWS.xyz, _FaceHeadRightWS.xyz) > 0.25)
                            ? normalize(_FaceHeadRightWS.xyz)
                            : normalize(TransformObjectToWorldDir(float3(1.0, 0.0, 0.0)));
                        float2 hlUV = IN.uv0 + float2(-dot(viewDirWS, fRight) * 0.012, 0.0);
                        half3 hlTex = SAMPLE_TEXTURE2D(_FaceHlMap, sampler_BaseMap, saturate(hlUV)).rgb;
                        faceCol += hlTex * (_FaceHlStrength * lerp(0.45h, 1.0h, faceLit) * lerp(0.55h, 1.0h, rawShadow));
                    }

                    // Soft warm peach bangs cast shadow (never muddy grey).
                    if (_FaceReceiveShadow > 0.001h)
                    {
                        half bangsLit = smoothstep(0.08h, 0.94h, rawShadow);
                        half3 bangsTint = lerp(half3(0.90h, 0.80h, 0.78h), _ShadowColor.rgb, 0.18h);
                        faceCol *= lerp(lerp(half3(1.0h, 1.0h, 1.0h), bangsTint, _FaceReceiveShadow), half3(1.0h, 1.0h, 1.0h), bangsLit);
                    }

                    // Subtle cheek/jaw studio rim light.
                    half faceNdotV = saturate(abs(dot(n, viewDirWS)));
                    half faceRim = pow(1.0h - faceNdotV, 3.6h) * lerp(0.45h, 1.0h, cmRimMask);
                    faceCol += half3(1.0h, 0.94h, 0.89h) * (faceRim * 0.055h * lerp(0.5h, 1.0h, rawShadow));

                    faceCol = EfFilmicShoulder(faceCol, _FilmicShoulder * 0.75h);
                    return half4(faceCol, outAlpha);
                }

                // =========================================================================
                // FAMILY 5: BROW / EYELASH (Clean crisp tinted shading matching face tone)
                // =========================================================================
                if (fam == 5)
                {
                    float ndotlBrow = dot(n, l) * 0.5 + 0.5;
                    half browLit = smoothstep(0.20, 0.85, ndotlBrow);
                    half3 browCol = albedo.rgb * lerp(half3(0.88h, 0.84h, 0.85h), half3(1.02h, 1.01h, 1.01h), browLit);
                    browCol = EfFilmicShoulder(browCol, _FilmicShoulder * 0.7h);
                    return half4(browCol, outAlpha);
                }

                // =========================================================================
                // SHARED TBN & NORMAL RECONSTRUCTION (Cloth / Skin / Hair / BlendCloth)
                // =========================================================================
                float3 tWS, bWS;
                BuildTBN(geomN, IN.tangentWS, IN.positionWS, IN.uv, tWS, bWS);
                float3 anisoN = geomN;

                if (fam == 2 && _HasHairSplitNormal > 0.5h)
                {
                    // Native Endfield hair split normal (_hn.png, LINEAR RGBA):
                    // RG = strand micro-normal N; BA = macro smooth normal anisoN (Q47p) for clean angel ring!
                    half4 split = SAMPLE_TEXTURE2D(_HairSplitNormalMap, sampler_BumpMap, IN.uv) * 2.0h - 1.0h;
                    float2 microXY = split.xy * (float)_NormalStrength;
                    float microZ = sqrt(saturate(1.0 - dot(split.xy, split.xy)));
                    n = SafeNormalize(microXY.x * tWS + microXY.y * bWS + microZ * geomN);

                    float2 macroXY = split.zw * (float)_HairSplitNormalStrength;
                    float macroZ = sqrt(saturate(1.0 - dot(split.zw, split.zw)));
                    anisoN = SafeNormalize(macroXY.x * tWS + macroXY.y * bWS + macroZ * geomN);
                }
                else if (_NormalStrength > 0.001h)
                {
                    half2 nXY = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv).rg * 2.0h - 1.0h;
                    float nZ = sqrt(saturate(1.0 - dot(nXY, nXY)));
                    n = SafeNormalize((nXY.x * (float)_NormalStrength) * tWS + (nXY.y * (float)_NormalStrength) * bWS + nZ * geomN);
                    anisoN = n;
                }

                // Sample native RGBA _ParamMap (*_p.png / *_m.png) intact (NO alpha stripping!).
                half4 ep = half4(_DefaultMetallic, 1.0h, 1.0h, _DefaultSmoothness);
                if (_HasParamMap > 0.5h)
                {
                    ep = SAMPLE_TEXTURE2D(_ParamMap, sampler_ParamMap, IN.uv);
                }

                float ndotlRaw = dot(n, l);
                float ndotlHalf = ndotlRaw * 0.5 + 0.5;
                half castShadow = lerp(1.0h, smoothstep(0.06h, 0.94h, rawShadow), _ReceiveShadowStrength);
                half ndotv = saturate(abs(dot(n, viewDirWS)));

                // =========================================================================
                // BASE HYBRID NPR-PBR DIFFUSE (v22.13 Studio Exposure + Crevice AO + Shadow Clarity)
                // =========================================================================
                // Gentle frontal studio key shift (-0.07) keeps front-facing light garments luminous
                // while preserving crisp 3D shadow modeling across turns and folds.
                float shiftedNdotL = clamp(ndotlRaw - ((float)_ShadowOffset - 0.07), -1.0, 1.0);
                float rampU = clamp(shiftedNdotL * 0.5 + 0.5, 0.01, 0.99);

                // Smooth feather prevents normal-mapped knitwear from fracturing into harsh blotches!
                half smoothLit = smoothstep(0.5h - _ShadowSmooth, 0.5h + _ShadowSmooth, (half)rampU);
                half rampBand = smoothLit;
                half3 rampChromaTint = half3(1.0h, 1.0h, 1.0h);

                if (_HasDiffRamp > 0.5h && _RampStrength > 0.001h)
                {
                    half4 rd = SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(rampU, 0.5), 0);
                    // Blend native ramp alpha gently with smoothLit so fabric stays clean while preserving anime step.
                    rampBand = lerp(smoothLit, saturate(rd.a), _RampStrength * 0.55h);
                    half rdChroma = max(rd.r, max(rd.g, rd.b)) - min(rd.r, min(rd.g, rd.b));
                    rampChromaTint = lerp(half3(1.0h, 1.0h, 1.0h), rd.rgb, saturate(rdChroma * _RampStrength * 0.55h));
                }

                // Apply cast shadow cleanly into the lit band (lifted floor 0.42 avoids muddy grey wash on white cloth).
                half litBand = rampBand * lerp(0.42h, 1.0h, castShadow);

                half baseLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                half lightClothMask = smoothstep(0.20h, 0.60h, baseLuma);

                // Shadow-side albedo: native 32^3 Shadow LUT when present, otherwise clean luminous shadow tint.
                half3 shadowAlb = albedo.rgb;
                if (_ShadowLutStrength > 0.001h)
                {
                    half3 lutAlb = EfSampleShadowLut(albedo.rgb);
                    shadowAlb = lerp(albedo.rgb, lutAlb, saturate(_ShadowLutStrength));
                }
                else
                {
                    half3 cleanShadowTint = lerp(_ShadowColor.rgb, half3(0.89h, 0.91h, 0.97h), lightClothMask * 0.44h);
                    shadowAlb = albedo.rgb * lerp(half3(1.0h, 1.0h, 1.0h), cleanShadowTint, 0.48h);
                }

                // Endfield high-key studio exposure calibration:
                // PBR white cloth textures sit around 0.57-0.64 linear; lift lit diffuse & light-cloth bounce
                // so white dresses/coats read crisp and airy while dark techwear keeps grounded contrast.
                half hemiMod = lerp(0.95h, 1.09h, saturate((half)n.y * 0.5h + 0.5h));
                half effShadowFloor = min(0.92h, _ShadowFloor + ((fam == 0 || fam == 6) ? lerp(0.04h, 0.11h, lightClothMask) : 0.04h));
                half litExposure = (fam == 1)
                    ? 1.06h
                    : ((fam == 2) ? lerp(1.10h, 1.04h, smoothstep(0.45h, 0.75h, baseLuma)) : lerp(1.10h, 1.24h, lightClothMask));
                half3 shadowCol = shadowAlb * (effShadowFloor * hemiMod * lerp(1.02h, 1.09h, lightClothMask));
                half3 litCol = albedo.rgb * (hemiMod * litExposure * lerp(half3(1.0h, 1.0h, 1.0h), mainLight.color.rgb, 0.45h));

                half3 color = lerp(shadowCol, litCol, litBand) * rampChromaTint;

                // Crevice / fold AO from native _p.b:
                // Endfield _ParamMap.B median on open white cloth is ~0.55..0.62 (not 1.0); remap via smoothstep
                // so open lit surfaces keep 100% crisp brightness while deep seams/folds preserve tactile AO depth!
                half aoRaw = (_HasParamMap > 0.5h) ? saturate(ep.b) : 1.0h;
                half aoCrevice = smoothstep(0.06h, 0.58h, aoRaw);
                half aoMul = lerp(1.0h - saturate(_AoStrength) * 0.72h, 1.0h, aoCrevice);
                color *= aoMul;

                // =========================================================================
                // FAMILY 1: BODY SKIN (Warm Peach Terminator SSS + Ultra-Soft Skin Sheen)
                // =========================================================================
                if (fam == 1)
                {
                    half skinTerm = 4.0h * litBand * (1.0h - litBand);
                    color += albedo.rgb * _SkinSssColor.rgb * (skinTerm * _SkinSssStrength * 0.24h * lerp(0.5h, 1.0h, castShadow));

                    // Ultra-soft dielectric skin sheen (roughness 0.72, low F0 -> silky luminous skin, 0 oil).
                    float3 skinH = SafeNormalize(l + viewDirWS);
                    half skinNdotH = saturate(dot(n, skinH));
                    half skinNdotL = saturate(ndotlRaw);
                    half skinSpec = EfGGXSpec(skinNdotH, ndotv, skinNdotL, 0.52h) * 0.028h * skinNdotL * castShadow;
                    color += half3(1.0h, 0.94h, 0.90h) * (skinSpec * _SpecStrength);

                    // Gentle warm studio rim.
                    if (_RimStrength > 0.001h)
                    {
                        half rimF = pow(1.0h - ndotv, max(2.0h, _RimPower));
                        half rimDir = saturate(dot(n, normalize(float3(0.55, 0.42, 0.72))) * 0.5h + 0.55h);
                        color += _RimColor.rgb * (rimF * rimDir * _RimStrength * 0.65h * lerp(0.45h, 1.0h, castShadow));
                    }

                    color = EfFilmicShoulder(color, _FilmicShoulder);
                    return half4(color, outAlpha);
                }

                // =========================================================================
                // FAMILY 2: HAIR (Native Split Normal _hn + Dual-Lobe Kajiya-Kay Angel Ring)
                // =========================================================================
                if (fam == 2)
                {
                    if (_HairAnisoStrength > 0.001h)
                    {
                        float3 headUp = (dot(_FaceHeadUpWS.xyz, _FaceHeadUpWS.xyz) > 0.25)
                            ? normalize(_FaceHeadUpWS.xyz)
                            : float3(0.0, 1.0, 0.0);

                        // Build strand-aligned tangent on the smooth macro normal anisoN (Q47p).
                        float3 sideDir = cross(anisoN, headUp);
                        float sideLen = length(sideDir);
                        float3 strandT = (sideLen > 1e-4)
                            ? SafeNormalize(cross(anisoN, sideDir / sideLen))
                            : bWS;
                        // Blend slightly with real mesh bitangent where _p.r directs strand flow.
                        if (_HasParamMap > 0.5h)
                        {
                            float3 meshFlow = (dot(bWS, strandT) >= 0.0) ? bWS : -bWS;
                            strandT = SafeNormalize(lerp(strandT, meshFlow, saturate(ep.r) * 0.35));
                        }

                        // Pitch-damped half-vector so angel ring stays poised gracefully on the crown/bangs
                        // while shimmering naturally as the character turns or sways!
                        float3 vDamp = SafeNormalize(viewDirWS - headUp * (dot(viewDirWS, headUp) * 0.45));
                        float3 lDamp = SafeNormalize(l - headUp * (dot(l, headUp) * 0.35));
                        float3 hHair = SafeNormalize(vDamp + lDamp);

                        // Native strand breakup from _HairlineMask (fine silk strands, zero noisy blobs!).
                        half strandNoise = 0.5h;
                        if (_HasHairlineMask > 0.5h)
                        {
                            strandNoise = SAMPLE_TEXTURE2D(_HairlineMask, sampler_ParamMap, IN.uv0 * float2(2.0, 1.0)).r;
                        }
                        half strandJitter = (strandNoise - 0.5h) * _HairStrandBreakup * 0.32h;

                        // Primary crisp Kajiya-Kay ribbon + secondary broad silk halo.
                        float3 t1 = SafeNormalize(strandT + anisoN * ((float)_HairShift1 + (float)strandJitter));
                        float3 t2 = SafeNormalize(strandT + anisoN * ((float)_HairShift2 + (float)strandJitter * 0.5));
                        float dotT1H = dot(t1, hHair);
                        float dotT2H = dot(t2, hHair);
                        float sinT1H = sqrt(saturate(1.0 - dotT1H * dotT1H));
                        float sinT2H = sqrt(saturate(1.0 - dotT2H * dotT2H));

                        half lobe1 = (half)pow(sinT1H, clamp((float)_HairExp1, 8.0, 200.0));
                        // Crisp anime-silk shaping: focused ribbon peak with smooth feathered edges (0 plastic block).
                        lobe1 = smoothstep(0.14h, 0.78h, lobe1) * (0.55h + 0.45h * lobe1);
                        half lobe2 = (half)pow(sinT2H, clamp((float)_HairExp2, 4.0, 64.0));

                        // Native _p masks: G = primary aniso mask, A = secondary gloss mask.
                        // Safe fallback max(G, A*0.85) covers characters like endminf where G=0 and A carries the mask!
                        half mask1 = (_HasParamMap > 0.5h) ? max(ep.g, ep.a * 0.82h) : 0.65h;
                        half mask2 = (_HasParamMap > 0.5h) ? max(ep.a, ep.g * 0.55h) : 0.45h;
                        half strandMod = lerp(1.0h, 0.65h + 0.70h * strandNoise, _HairStrandBreakup);

                        // View-facing & light gate so back-facing / deep shadow hair never glows unnaturally.
                        half hairFacing = pow(saturate(dot(anisoN, viewDirWS)), 0.75h);
                        half hairLitGate = lerp(0.28h, 1.0h, smoothstep(0.10h, 0.85h, (half)ndotlHalf)) * lerp(0.45h, 1.0h, castShadow);

                        // Hair-luminance adaptive silk palette (dark hair -> sleek cool steel; warm/red -> champagne gold; silver/white -> pearl + subtle dark framing).
                        half hairLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half isDarkHair = 1.0h - smoothstep(0.08h, 0.28h, hairLuma);
                        half isLightHair = smoothstep(0.42h, 0.72h, hairLuma);

                        half3 specRampCol = half3(1.0h, 1.0h, 1.0h);
                        if (_HasSpecRamp > 0.5h)
                        {
                            half3 rsH = SAMPLE_TEXTURE2D_LOD(_SpecRampMap, sampler_SpecRampMap, float2(saturate(sinT1H), 0.5), 0).rgb;
                            specRampCol = lerp(half3(1.0h, 1.0h, 1.0h), rsH * 1.15h + half3(0.15h, 0.15h, 0.15h), 0.35h);
                        }

                        // Subtle contrast framing on bright silver/white hair (Pelica) so the pearl ribbon reads clearly.
                        if (isLightHair > 0.05h)
                        {
                            half haloFrame = smoothstep(0.22h, 0.65h, lobe2) * (1.0h - lobe1) * mask2;
                            color *= lerp(half3(1.0h, 1.0h, 1.0h), half3(0.84h, 0.86h, 0.92h), haloFrame * isLightHair * hairFacing * 0.45h);
                        }

                        half3 darkSilk  = lerp(albedo.rgb * 1.15h + half3(0.10h, 0.12h, 0.16h), half3(0.42h, 0.46h, 0.54h), 0.35h);
                        half3 midSilk   = lerp(albedo.rgb * 1.35h + half3(0.14h, 0.12h, 0.11h), half3(0.98h, 0.94h, 0.90h), 0.38h);
                        half3 lightSilk = lerp(albedo.rgb * 0.80h + half3(0.24h, 0.24h, 0.26h), half3(1.00h, 0.99h, 1.00h), 0.62h);
                        half3 primaryCol = lerp(lerp(midSilk, darkSilk, isDarkHair), lightSilk, isLightHair) * _HairAnisoColor.rgb * specRampCol;
                        half3 haloCol = lerp(albedo.rgb * 1.10h + half3(0.04h, 0.04h, 0.05h), primaryCol, 0.45h);

                        half ringEnergy = (lobe1 * mask1 * strandMod * 0.52h) * hairFacing * hairLitGate * _HairAnisoStrength;
                        half haloEnergy = (lobe2 * mask2 * 0.14h) * hairFacing * hairLitGate * _HairAnisoStrength;
                        color += primaryCol * ringEnergy + haloCol * haloEnergy;
                    }

                    // Clean hair rim light.
                    if (_RimStrength > 0.001h)
                    {
                        half rimF = pow(1.0h - ndotv, max(2.2h, _RimPower));
                        half rimDir = saturate(dot(anisoN, normalize(float3(0.58, 0.45, 0.68))) * 0.5h + 0.55h);
                        color += lerp(albedo.rgb * 0.7h + half3(0.25h, 0.25h, 0.28h), _RimColor.rgb, 0.55h) * (rimF * rimDir * _RimStrength * 0.75h * lerp(0.45h, 1.0h, castShadow));
                    }

                    color = EfFilmicShoulder(color, _FilmicShoulder);
                    if (_EndfieldSatLift > 0.001h)
                    {
                        half eL = dot(color, half3(0.212673h, 0.715152h, 0.072175h));
                        half eQ = clamp(eL - 0.5h, 0.0h, 0.5h);
                        color = lerp(color, eL + (color - eL) * (eQ * eQ + 1.0h), _EndfieldSatLift);
                    }
                    return half4(color, outAlpha);
                }

                // =========================================================================
                // FAMILY 0 & 6: CLOTH / TECHWEAR / LEATHER / METAL / BLEND COAT
                // =========================================================================
                half metallic = saturate((_HasParamMap > 0.5h ? ep.r : _DefaultMetallic) * _MetallicScale);
                half specScale = (_HasParamMap > 0.5h) ? ep.g : 1.0h;
                half smoothness = saturate((_HasParamMap > 0.5h ? ep.a : _DefaultSmoothness) * _SmoothnessScale);
                half roughness = clamp(1.0h - smoothness, 0.10h, 0.94h);

                // Tights mask (strict opt-in via _TightsEnabled or legacy _EndfieldTightsLift).
                // Dedicated tights meshes set _HasTightsMask=0 (full mesh); shared atlases set _HasTightsMask=1 (_TightsMask UV gate).
                half tightsMask = 0.0h;
                if (_TightsEnabled > 0.5h)
                {
                    tightsMask = (_HasTightsMask > 0.5h)
                        ? SAMPLE_TEXTURE2D(_TightsMask, sampler_ParamMap, IN.uv0).r
                        : 1.0h;
                }
                else if (_EndfieldTightsLift > 0.001h)
                {
                    tightsMask = saturate(_EndfieldTightsLift) * SAMPLE_TEXTURE2D(_TightsMask, sampler_ParamMap, IN.uv0).r;
                }
                half nonTights = 1.0h - tightsMask;

                // PBR Energy Conservation: true metallic texels deepen diffuse so specular + studio IBL gleams!
                // Matte cloth (metallic ~ 0) stays 100% intact.
                half solidMetal = smoothstep(0.25h, 0.82h, metallic) * nonTights;
                color *= lerp(1.0h, 0.26h, solidMetal * 0.90h);

                // Physically-guided Stylized GGX Direct Specular (with normal-variance AA, 0 plastic blotches!).
                float3 hVec = SafeNormalize(l + viewDirWS);
                half ndoth = saturate(dot(n, hVec));
                half ndotlClamped = saturate(ndotlRaw);
                half aSpec = EfSpecularAA(n, max(roughness * roughness, 0.018h));

                half3 f0 = lerp(half3(0.04h, 0.04h, 0.042h) * specScale, albedo.rgb * 1.08h + half3(0.03h, 0.03h, 0.03h), metallic);
                half fresSpec = pow(1.0h - saturate(dot(hVec, viewDirWS)), 5.0h);
                half3 F = f0 + (1.0h - f0) * fresSpec;

                half ggxTerm = EfGGXSpec(ndoth, ndotv, ndotlClamped, aSpec);

                // Optional subtle _SpecRampMap chromatic tint ONLY on smooth leather/metal (gated off matte knit!).
                half3 specRampTint = half3(1.0h, 1.0h, 1.0h);
                if (_HasSpecRamp > 0.5h && _SpecRampWeight > 0.001h)
                {
                    half smoothGate = smoothstep(0.32h, 0.72h, smoothness);
                    half3 rsCol = SAMPLE_TEXTURE2D_LOD(_SpecRampMap, sampler_SpecRampMap, float2(clamp(ndoth, 0.01, 0.99), clamp(1.0 - smoothness, 0.01, 0.99)), 0).rgb;
                    specRampTint = lerp(half3(1.0h, 1.0h, 1.0h), rsCol, _SpecRampWeight * max(smoothGate, solidMetal));
                }

                // Matte fabric suppression: roughness > 0.72 naturally has tiny GGX energy; scale cleanly so knitwear never looks plastic!
                half specEnergyGate = lerp(smoothstep(0.18h, 0.58h, smoothness), 1.0h, solidMetal);
                half specGain = lerp(0.76h, 1.42h, solidMetal) * specEnergyGate * nonTights * _SpecStrength;
                half3 directSpec = ggxTerm * F * specRampTint * mainLight.color.rgb * (ndotlClamped * lerp(0.30h, 1.0h, castShadow) * aoMul * specGain);
                color += directSpec;

                // Analytic Studio IBL Reflection (makes metal buckles/armor/leather gleam; invisible on matte cotton/knit!).
                if (_EnvReflStrength > 0.001h)
                {
                    float3 reflDirWS = reflect(-viewDirWS, n);
                    half3 studioEnv = EfEvalStudioEnv(reflDirWS, roughness);
                    half3 envF = EfEnvBRDF(f0, roughness, ndotv);
                    // Matte dielectric (metallic=0, smoothness<0.4) gets near-zero IBL; leather & metal get crisp studio reflection!
                    half envGate = lerp(pow(smoothstep(0.28h, 0.82h, smoothness), 1.6h) * 0.45h, 1.05h, solidMetal);
                    color += studioEnv * envF * (envGate * aoMul * _EnvReflStrength * nonTights * lerp(0.55h, 1.0h, castShadow));
                }

                // Matte Techwear Micro-Velvet Sheen (grazing soft cloth scatter ONLY on rough non-metallic fabric!).
                if (_FabricSheenStrength > 0.001h)
                {
                    half matteClothMask = (1.0h - solidMetal) * (1.0h - smoothstep(0.30h, 0.62h, smoothness)) * nonTights;
                    half sheenFres = pow(1.0h - ndotv, 3.2h);
                    half3 sheenCol = lerp(albedo.rgb * 0.75h + half3(0.14h, 0.14h, 0.16h), half3(0.85h, 0.87h, 0.92h), 0.35h);
                    color += sheenCol * (sheenFres * matteClothMask * _FabricSheenStrength * lerp(0.35h, 1.0h, litBand) * aoMul);
                }

                // Unified 4-Layer Tights Profile (v22.13, aligned with AnimeToon_ZZZ + TightsTuner live UI).
                if (_TightsEnabled > 0.5h && tightsMask > 0.001h)
                {
                    half tFacing = saturate(ndotv);
                    half tLightK = lerp(0.55h, 1.04h, litBand) * lerp(0.65h, 1.0h, castShadow);
                    // Preserve authored weave/fold/pattern detail around 1.0 without blowing up lighter Endfield albedos.
                    half tPattern = lerp(1.0h, clamp(baseLuma / 0.09h, 0.42h, 1.50h), saturate(_TightsBasePreserve));
                    // L1: Deep nylon fabric body anchored to _TightsEdgeColor (clears muddy grey-brown cast)
                    // while retaining subtle authored hue/pattern via _TightsBasePreserve.
                    half3 tBodyFabric = (_TightsEdgeColor.rgb * 1.40h + half3(0.008h, 0.009h, 0.012h)) * tLightK;
                    half3 tAuthoredBase = color * lerp(0.28h, 0.48h, saturate(_TightsBasePreserve));
                    half3 tCol = lerp(tBodyFabric, tAuthoredBase, saturate(_TightsBasePreserve) * 0.42h) * tPattern;
                    // L2: View-driven warm/cool flesh transmission at front-facing thigh/calf core.
                    half tTransmit = pow(max(tFacing, 0.0001h), max(0.25h, _TightsTransmitPower)) * saturate(_TightsTransmitStrength);
                    tCol += _TightsTransmitColor.rgb * (tTransmit * lerp(0.46h, 0.94h, litBand) * lerp(0.65h, 1.0h, castShadow) * lerp(0.86h, 1.06h, tPattern * 0.5h));
                    // L3: Deep matte charcoal velvet grazing edge (optical fiber stacking at silhouette).
                    half tEdge = saturate(pow(1.0h - tFacing, max(0.25h, _TightsEdgePower)) * saturate(_TightsEdgeStrength));
                    tCol = lerp(tCol, _TightsEdgeColor.rgb * lerp(0.42h, 0.90h, litBand), tEdge);
                    // L4: Vertical fine-nylon specular highlight ridge (squared bell centered at _TightsSheenCenter).
                    half tSheenX = (tFacing - _TightsSheenCenter) / max(0.05h, _TightsSheenWidth);
                    half tSheenBell = saturate(1.0h - tSheenX * tSheenX);
                    tSheenBell *= tSheenBell;
                    half tSheen = tSheenBell * saturate(_TightsSheenStrength) * (0.48h + 0.52h * saturate((half)ndotlHalf * 1.20h)) * lerp(0.62h, 1.0h, castShadow);
                    tCol += _TightsSheenColor.rgb * (tSheen * 1.35h * lerp(0.82h, 1.14h, tPattern * 0.5h));
                    color = lerp(color, tCol, tightsMask);
                }
                else if (tightsMask > 0.001h)
                {
                    // Legacy fallback for any older manifest using _EndfieldTightsLift without tightsProfile.
                    half tFacing = saturate(ndotv);
                    half tRampK = lerp(0.58h, 1.0h, litBand);
                    half3 tCol = color;
                    half tSkinF = pow(max(tFacing, 0.0001h), 1.40h);
                    tCol = lerp(tCol, tCol * 0.65h + _TightsSkinColor.rgb * (0.34h * tRampK), saturate(tSkinF * 0.58h));
                    half tEdgeF = pow(1.0h - tFacing, 2.5h);
                    tCol = lerp(tCol, _TightsEdgeColor.rgb * lerp(0.55h, 1.0h, tRampK), saturate(tEdgeF * 0.72h));
                    half tBandX = (tFacing - 0.54h) / 0.30h;
                    half tBand = saturate(1.0h - tBandX * tBandX);
                    tBand *= tBand;
                    tCol += half3(0.52h, 0.50h, 0.54h) * (tBand * _TightsSheenStrength * (0.45h + 0.55h * litBand) * lerp(0.55h, 1.0h, castShadow));
                    color = lerp(color, tCol, tightsMask);
                }

                // Clean Directional Studio Rim Light.
                if (_RimStrength > 0.001h)
                {
                    half rimF = pow(1.0h - ndotv, max(1.5h, _RimPower));
                    float3 rimDirWS = normalize(float3(0.58, 0.44, 0.68));
                    half rimDirMask = saturate(dot(n, rimDirWS) * 0.52h + 0.54h) * saturate((half)n.y * 0.25h + 0.80h);
                    half rimLightMask = saturate(ndotlRaw * 0.35h + 0.72h) * lerp(0.45h, 1.0h, castShadow);
                    half3 rimCol = lerp(_RimColor.rgb, albedo.rgb * 1.15h + half3(0.15h, 0.15h, 0.18h), solidMetal * 0.65h);
                    color += rimCol * (rimF * rimDirMask * rimLightMask * _RimStrength * lerp(0.55h, 1.25h, max(smoothness, solidMetal)) * nonTights);
                }

                // Translucent Techwear Coat Fresnel Polish (Family 6: clean glass/PVC edge, 0 dirty halo).
                if (fam == 6)
                {
                    half coatFres = pow(1.0h - ndotv, 2.6h);
                    color += half3(0.88h, 0.92h, 0.98h) * (coatFres * 0.14h);
                    outAlpha = saturate(outAlpha + coatFres * 0.16h * (1.0h - outAlpha) * smoothstep(0.02h, 0.15h, outAlpha));
                }

                // Native Emissive Tech Strips (_e.png), honoring global _PetEmissionOff toggle.
                if (_EmissiveIntensity > 0.001h && _PetEmissionOff < 0.5)
                {
                    if (_HasEmissionMap > 0.5h)
                        color += SAMPLE_TEXTURE2D(_EmissionMap, sampler_BaseMap, IN.uv).rgb * _EmissiveColor.rgb * _EmissiveIntensity;
                    else
                        color += _EmissiveColor.rgb * _EmissiveIntensity;
                }

                // LDR Soft Filmic Shoulder + Controlled Endfield Saturation Lift.
                color = EfFilmicShoulder(color, _FilmicShoulder);
                if (_EndfieldSatLift > 0.001h)
                {
                    half eL = dot(color, half3(0.212673h, 0.715152h, 0.072175h));
                    half eQ = clamp(eL - 0.5h, 0.0h, 0.5h);
                    color = lerp(color, eL + (color - eL) * (eQ * eQ + 1.0h), _EndfieldSatLift);
                }

                return half4(color, outAlpha);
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
                if (_ZWrite < 0.5h || _Cutoff > 0.001h)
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

                if (_OutlineWidth > 0.0)
                {
                    float4 centerHCS = TransformObjectToHClip(posOS - extrudeN * width);
                    float2 centerUV = centerHCS.xy / max(centerHCS.w, 1e-5);
                    float2 edgeUV = OUT.positionHCS.xy / max(OUT.positionHCS.w, 1e-5);
                    float2 deltaPx = (edgeUV - centerUV) * _ScaledScreenParams.xy * 0.5;
                    float pxLen = length(deltaPx);
                    float distComp = clamp(camDist / 2.2, 0.45, 1.40);
                    float maxPx = max(_OutlineMinPixels, (float)_OutlineMaxPixels);
                    float targetPx = clamp(max(pxLen * distComp, _OutlineMinPixels), _OutlineMinPixels, maxPx);
                    float2 dirPx = (pxLen > 1e-4) ? (deltaPx / pxLen) : float2(0.0, 1.0);
                    float2 expandPx = (targetPx - pxLen) * dirPx;
                    OUT.positionHCS.xy += expandPx * (2.0 * OUT.positionHCS.w / max(_ScaledScreenParams.xy, float2(1.0, 1.0)));
                    float zBias = 0.00014 * OUT.positionHCS.w;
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
                if (_Cutoff > 0.001h)
                {
                    half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, TRANSFORM_TEX(IN.uv, _BaseMap)).a * _BaseColor.a;
                    clip(a - _Cutoff);
                }

                // Restrained BaseColor-derived HSV ink outline (harmonizes with Endfield semi-realistic palette).
                half3 baseCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, TRANSFORM_TEX(IN.uv, _BaseMap)).rgb * _BaseColor.rgb;
                half3 hsv = EfRgbToHsv(baseCol);
                hsv.y = saturate(hsv.y * 1.28h + 0.08h * step(0.06h, hsv.y));
                hsv.z = clamp(hsv.z * 0.30h + 0.025h, 0.035h, 0.38h);
                half3 adaptiveInk = EfHsvToRgb(hsv);
                half isAchromaticLight = (1.0h - smoothstep(0.05h, 0.18h, hsv.y)) * smoothstep(0.45h, 0.85h, max(baseCol.r, max(baseCol.g, baseCol.b)));
                adaptiveInk = lerp(adaptiveInk, half3(0.24h, 0.25h, 0.31h), isAchromaticLight * 0.50h);
                half3 outlineRGB = lerp(_OutlineColor.rgb, adaptiveInk, saturate(_OutlineAlbedoBlend));

                // Soft grazing outer fringe AA for transparent desktop edges (0 jagged stair-steps).
                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half outlineNdotV = saturate(abs(dot(nWS, vWS)));
                half softEdge = smoothstep(0.0h, max(0.05h, (half)_OutlineSoftEdge), outlineNdotV);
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
            // RGB blends softly over bangs; Alpha strictly Zero One so transparent desktop Alpha is 100% protected!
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

                // Strictly front-facing guard using Head_Local forward & surface normal so back_yaw140 NEVER bleeds through!
                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half headFront = 1.0h;
                if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                    headFront = smoothstep(0.15h, 0.42h, (half)dot(normalize(_FaceHeadFwdWS.xyz), vWS));
                half frontFacing = smoothstep(0.15h, 0.42h, (half)dot(nWS, vWS)) * headFront;
                if (frontFacing <= 0.001h) clip(-1.0);

                half4 texCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;
                clip(texCol.a - 0.15h);

                half outAlpha = saturate(texCol.a) * saturate(_EyeThroughAlpha) * frontFacing;
                return half4(texCol.rgb, outAlpha);
            }
            ENDHLSL
        }
    }
}
