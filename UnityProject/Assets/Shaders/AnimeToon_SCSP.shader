// DeskPet/AnimeToon_SCSP - dedicated SHINY COLORS Song for Prism (SCSP) idol toon shader (v22.15 Phase 1).
// Unity 6000.0.8f1 / URP 17.0.3.
// Passes: VeilBack (SRPDefaultUnlit), ForwardLit (UniversalForward), ShadowCaster, Outline (OutlinePass), EyeThroughHair (ZzzEyeThroughHair).
// Single UnityPerMaterial CBUFFER (SRP Batcher). 7 material textures sharing 3 SAMPLERs (total samplers <= 12 <= 16).
// Minimal multi_compile: 2 in ForwardLit + 1 in ShadowCaster = 3 (<= 4 hard cap). Zero HDR / Zero Bloom.
// Algorithm attributions (100% MIT / in-house, 0 GPL):
//   - Porcelain warm-pink terminator SSS, Backlight scattering, Two-Pass translucent veil sorting, Aniso hair lobe: lilToon (MIT)
//   - Dual-mode White/Black tights Fresnel skin-through & grazing sheen, Distance-compensated adaptive outline: LcL-SilkAndShade (MIT)
//   - Native SCSP Anim2D3D channel pipeline: Hair_RingMask.A * Rnoise angel ring, 4-map parallax eye, SPmap R/G/B glitter, face_sd + face_Rmask + face_Lmask.
// Material families (_ScspFamily):
//   0 = Stage Dress / Cloth / Metal / Glitter (_ShadeMap=bs_b, _SpecMap=SPmap R=Spec G=Rough B=Glitter, _RimMaskMap=Rmask, _OutlineMaskMap=ot)
//   1 = Body Skin (Porcelain warm-pink SSS + Backlight + bodyskin_Skirt_Rmask occlusion, 0 seam color diff with face)
//   2 = Hair (Writes Stencil 16 + Native Hair_RingMask.A * Rnoise.R angel ring + soft Kajiya-Kay sheen + Hair_LineMask outline)
//   3 = Eye (Native 4-map shader synthesis: _BaseMap=sclera, _ShadeMap=eye_col RGBA iris, _SpecMap=eye_high.A catchlight, _RimMaskMap=eye_plx parallax)
//   4 = Face (Softened face normal + <=0.03 real shadow + face_sd shadow guide + face_Rmask nose/cheek glow + warm-pink SSS + face_Lmask warm-brown outline)
//   5 = Tights / Hosiery (Dual-mode White/Black + Fresnel skin-through + SPmap.B glitter sparkle + live TightsTuner protocol)
//   6 = Sheer Veil / Lace / Wedding Tulle (_TwoPassTrans front/back sorting + Grazing Fresnel alpha lift + LDR Filmic white protection)
//   7 = Cheek / FaceLine Overlay (RGB luminance-keyed blush for alpha=255 face_cheek_01 + BlendAlpha Zero One desktop alpha guard)
Shader "DeskPet/AnimeToon_SCSP"
{
    Properties
    {
        // ---- 7 Material Textures sharing 3 SAMPLERs (budget <= 7 textures, <= 16 total samplers) ----
        _BaseMap ("Base Map *_col / eye_sclera (sRGB RGBA)", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _ShadeMap ("Shade / Hair_RingMask(A) / Eye_Iris(RGBA) Map", 2D) = "white" {}
        _SpecMap ("SPmap (R=Spec,G=Rough,B=Glitter) / Hair_Rnoise / Eye_High(A)", 2D) = "gray" {}
        _RimMaskMap ("Rmask / face_Rmask / Skirt_Rmask / Eye_Parallax", 2D) = "white" {}
        _OutlineMaskMap ("Outline Mask *_ot / face_Lmask / Hair_LineMask", 2D) = "white" {}
        _NormalMap ("Optional Tangent Normal Map (Linear)", 2D) = "bump" {}
        _RimFalloffMap ("Rim Falloff LUT FO_RIM1/2 (Linear Clamp)", 2D) = "white" {}

        // ---- Render State ----
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendAlpha ("Dst Blend Alpha", Float) = 10
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _TwoPassTrans ("Enable Two-Pass Transparent Veil Backface", Float) = 0
        _OpacityScale ("Translucent Opacity Scale", Range(0, 1.5)) = 1.0
        _VeilFresnelAlpha ("Veil Grazing Fresnel Alpha Lift", Range(0, 0.8)) = 0.24
        _ForceOpaqueAlpha ("Force Opaque Alpha", Float) = 0
        _SolidAlphaFix ("Solid Alpha Fix", Float) = 1

        // ---- Eye-Through-Hair Stencil (Bit 16) ----
        _HairStencilRef ("Hair Stencil Write Ref (16 on Hair, 0 else)", Float) = 0
        _EyeThroughAlpha ("Eye/Brow Through Hair Alpha (0=off)", Range(0, 0.85)) = 0.0

        // ---- Family & Feature Gates ----
        _ScspFamily ("Family (0=Dress,1=Skin,2=Hair,3=Eye,4=Face,5=Tights,6=Veil,7=Cheek)", Float) = 0
        _HasShadeMap ("Has Shade/Ring/Iris Map", Float) = 0
        _HasSpecMap ("Has SPmap/Rnoise/EyeHigh Map", Float) = 0
        _HasRimMaskMap ("Has Rmask/FaceRmask/EyePlx Map", Float) = 0
        _HasOutlineMaskMap ("Has Outline Mask Map", Float) = 0
        _HasNormalMap ("Has Normal Map", Float) = 0
        _HasRimFalloffMap ("Has FO_RIM Falloff Map", Float) = 0

        // ---- Core Toon Lighting & Shade ----
        _NormalStrength ("Normal Strength", Range(0, 1.5)) = 0.55
        _BaseColorScale ("Base Albedo Brightness Scale", Range(0.6, 1.4)) = 1.0
        _ShadowColor ("Toon Shadow Tint (Linear)", Color) = (0.86, 0.78, 0.80, 1)
        _ShadowOffset ("Shadow NdotL Offset", Range(-0.4, 0.5)) = 0.14
        _ShadowSmooth ("Shadow Smoothness", Range(0.02, 0.5)) = 0.16
        _ShadowFloor ("Shadow Brightness Floor", Range(0.45, 1.0)) = 0.78
        _ShadeMapStrength ("ShadeMap (bs_b / face_sd) Influence", Range(0, 1)) = 0.42
        _ReceiveShadowStrength ("Real Cast Shadow Strength", Range(0, 1)) = 0.28

        // ---- Porcelain Warm-Pink Skin & Face SSS (lilToon MIT) ----
        _SkinSssStrength ("Skin Terminator Warm-Pink SSS", Range(0, 1)) = 0.46
        _ShadowBorderColor ("Skin Terminator SSS Color", Color) = (1.0, 0.58, 0.54, 1)
        _ShadowBorderRange ("Skin Terminator Band Width", Range(0.03, 0.45)) = 0.20
        _BacklightStrength ("Skin Backlight Scattering", Range(0, 0.6)) = 0.20
        _BacklightColor ("Skin Backlight Color", Color) = (1.0, 0.76, 0.72, 1)
        _FaceCheekGlow ("Face Rmask Cheek/Nose Soft Glow", Range(0, 0.6)) = 0.16
        _FaceNormalSoften ("Face Spherical Normal Soften", Range(0, 1)) = 0.55

        // ---- Stage Dress Specular / Glitter (Native SPmap R/G/B) ----
        _SpecularScale ("SPmap Specular Scale", Range(0, 2.0)) = 0.85
        _RoughnessScale ("SPmap Roughness Scale", Range(0.2, 2.0)) = 1.0
        _GlitterStrength ("SPmap.B Glitter & Sparkle Strength", Range(0, 2.0)) = 0.85
        _GlitterDensity ("Glitter Micro-Facet Density", Range(12, 160)) = 64.0
        _GlitterColor ("Glitter Tint", Color) = (1.0, 0.96, 1.0, 1)
        _RimStrength ("Stage Rim Light Strength", Range(0, 1)) = 0.22
        _RimPower ("Stage Rim Power", Range(1.2, 10.0)) = 3.6
        _RimColor ("Stage Rim Color", Color) = (1.0, 0.98, 0.97, 1)

        // ---- Hair Angel Ring (Native Hair_RingMask.A * Rnoise.R + lilToon Aniso) ----
        _AngelRingColor ("Hair Angel Ring Color", Color) = (1.0, 0.97, 0.96, 1)
        _AngelRingStrength ("Hair Angel Ring Strength", Range(0, 1.5)) = 0.58
        _AngelRingNoiseScale ("Hair Rnoise Breakup Strength", Range(0, 1.5)) = 0.72
        _AngelRingPitchShift ("Angel Ring View-Pitch Flow", Range(-0.3, 0.3)) = 0.08
        _HairAnisoStrength ("Hair Secondary Aniso Sheen", Range(0, 1.0)) = 0.28

        // ---- Native 4-Map Parallax Eye ----
        _EyeParallaxScale ("Eye Iris Parallax Depth", Range(0, 0.08)) = 0.022
        _EyeHighlightStrength ("Eye Catchlight Strength", Range(0, 1.5)) = 0.92
        _EyeHighlightShift ("Eye Catchlight View Shift", Range(0, 0.06)) = 0.014
        _EyeScleraBright ("Eye Sclera Clean Brightness", Range(0.8, 1.25)) = 1.02

        // ---- Dual-Mode Tights + TightsTuner Live Protocol (LcL-SilkAndShade MIT) ----
        _TightsMode ("Tights Mode (0=Black/Dark, 1=White/Pastel)", Float) = 0
        _TightsEnabled ("Tights Profile Enabled", Float) = 0
        _TightsTransmitStrength ("Tights Transmit Strength", Range(0, 1)) = 0.48
        _TightsTransmitPower ("Tights Transmit Power", Range(0.25, 8)) = 1.30
        _TightsTransmitColor ("Tights Transmit Color", Color) = (0.56, 0.41, 0.38, 1)
        _TightsEdgeStrength ("Tights Edge Strength", Range(0, 1)) = 0.62
        _TightsEdgePower ("Tights Edge Power", Range(0.25, 8)) = 2.85
        _TightsEdgeColor ("Tights Edge Color", Color) = (0.012, 0.014, 0.022, 1)
        _TightsSheenStrength ("Tights Grazing Sheen Strength", Range(0, 1)) = 0.12
        _TightsSheenColor ("Tights Sheen Color", Color) = (0.72, 0.76, 0.86, 1)
        _TightsSheenCenter ("Tights Sheen Center", Range(0, 1)) = 0.52
        _TightsSheenWidth ("Tights Sheen Width", Range(0.05, 1)) = 0.35
        _TightsBasePreserve ("Tights Base Preserve", Range(0, 1)) = 0.72

        // ---- Cheek / Overlay ----
        _CheekStrength ("Cheek Blush Strength", Range(0, 1.5)) = 0.68

        // ---- Emissive & LDR Filmic Shoulder (0 HDR / 0 Bloom) ----
        _EmissiveColor ("Emissive Color", Color) = (1, 1, 1, 1)
        _EmissiveIntensity ("Emissive Intensity (LDR Capped)", Range(0, 1.0)) = 0.0
        _FilmicShoulder ("LDR Filmic Shoulder", Range(0, 1)) = 0.82

        // ---- Distance-Compensated Adaptive Outline (LcL ToonOutlineCore MIT) ----
        _OutlineWidth ("Outline Width", Range(0, 0.01)) = 0.00055
        _OutlineColor ("Outline Fallback Color", Color) = (0.38, 0.30, 0.28, 1)
        _OutlineMinPixels ("Outline Min Screen Pixels", Range(0, 3)) = 0.45
        _OutlineMaxPixels ("Outline Max Screen Pixels", Range(0.5, 4)) = 1.35
        _OutlineSoftEdge ("Outline Soft Grazing AA", Range(0.05, 1)) = 0.32
        _OutlineAlbedoBlend ("Outline Adaptive BaseColor Blend", Range(0, 1)) = 0.78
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
            half _TwoPassTrans;
            half _OpacityScale;
            half _VeilFresnelAlpha;
            half _ForceOpaqueAlpha;
            half _SolidAlphaFix;

            half _HairStencilRef;
            half _EyeThroughAlpha;

            half _ScspFamily;
            half _HasShadeMap;
            half _HasSpecMap;
            half _HasRimMaskMap;
            half _HasOutlineMaskMap;
            half _HasNormalMap;
            half _HasRimFalloffMap;

            half _NormalStrength;
            half _BaseColorScale;
            half4 _ShadowColor;
            half _ShadowOffset;
            half _ShadowSmooth;
            half _ShadowFloor;
            half _ShadeMapStrength;
            half _ReceiveShadowStrength;

            half _SkinSssStrength;
            half4 _ShadowBorderColor;
            half _ShadowBorderRange;
            half _BacklightStrength;
            half4 _BacklightColor;
            half _FaceCheekGlow;
            half _FaceNormalSoften;

            half _SpecularScale;
            half _RoughnessScale;
            half _GlitterStrength;
            half _GlitterDensity;
            half4 _GlitterColor;
            half _RimStrength;
            half _RimPower;
            half4 _RimColor;

            half4 _AngelRingColor;
            half _AngelRingStrength;
            half _AngelRingNoiseScale;
            half _AngelRingPitchShift;
            half _HairAnisoStrength;

            half _EyeParallaxScale;
            half _EyeHighlightStrength;
            half _EyeHighlightShift;
            half _EyeScleraBright;

            half _TightsMode;
            half _TightsEnabled;
            half _TightsTransmitStrength;
            half _TightsTransmitPower;
            half4 _TightsTransmitColor;
            half _TightsEdgeStrength;
            half _TightsEdgePower;
            half4 _TightsEdgeColor;
            half _TightsSheenStrength;
            half4 _TightsSheenColor;
            half _TightsSheenCenter;
            half _TightsSheenWidth;
            half _TightsBasePreserve;

            half _CheekStrength;

            half4 _EmissiveColor;
            half _EmissiveIntensity;
            half _FilmicShoulder;

            float _OutlineWidth;
            half4 _OutlineColor;
            half _OutlineMinPixels;
            half _OutlineMaxPixels;
            half _OutlineSoftEdge;
            half _OutlineAlbedoBlend;
        CBUFFER_END

        // Global face-head orientation set by PetCharacterManager each frame (zero when unavailable)
        float4 _FaceHeadFwdWS;
        float4 _FaceHeadRightWS;
        float4 _FaceHeadPosWS;
        float4 _FaceHeadUpWS;
        float _PetEmissionOff;

        // 7 Textures sharing 3 SAMPLER declarations (ForwardLit total samplers <= 12 <= 16)
        TEXTURE2D(_BaseMap);        SAMPLER(sampler_BaseMap);
        TEXTURE2D(_ShadeMap);       SAMPLER(sampler_ShadeMap);
        TEXTURE2D(_SpecMap);        SAMPLER(sampler_SpecMap);
        TEXTURE2D(_RimMaskMap);
        TEXTURE2D(_OutlineMaskMap);
        TEXTURE2D(_NormalMap);
        TEXTURE2D(_RimFalloffMap);

        half3 ScspRgbToHsv(half3 c)
        {
            half4 K = half4(0.0h, -1.0h / 3.0h, 2.0h / 3.0h, -1.0h);
            half4 p = lerp(half4(c.bg, K.wz), half4(c.gb, K.xy), step(c.b, c.g));
            half4 q = lerp(half4(p.xyw, c.r), half4(c.r, p.yzx), step(p.x, c.r));
            half d = q.x - min(q.w, q.y);
            half e = 1e-4h;
            return half3(abs(q.z + (q.w - q.y) / (6.0h * d + e)), d / (q.x + e), q.x);
        }

        half3 ScspHsvToRgb(half3 c)
        {
            half4 K = half4(1.0h, 2.0h / 3.0h, 1.0h / 3.0h, 3.0h);
            half3 p = abs(frac(c.xxx + K.xyz) * 6.0h - K.www);
            return c.z * lerp(K.xxx, saturate(p - K.xxx), c.y);
        }

        // Smooth LDR filmic shoulder preventing pure-white bridal tulle/dress overexposure (0 HDR / 0 Bloom)
        half3 ScspFilmicShoulder(half3 col, half shoulder)
        {
            half k = saturate(shoulder);
            half3 compressed = col / (1.0h + max(col - 0.80h, 0.0h) * (0.65h + 0.55h * k));
            return lerp(col, compressed, k);
        }

        // Procedural starlight glitter sparkle for SCSP SPmap.B (stage sequins / Madoka glitter tights)
        half ScspGlitterSparkle(float2 uv, float3 viewDirWS, float3 normalWS, half density)
        {
            float2 cell = floor(uv * density);
            float2 f = frac(uv * density) - 0.5;
            float h1 = frac(sin(dot(cell, float2(127.1, 311.7))) * 43758.5453);
            float h2 = frac(sin(dot(cell, float2(269.5, 183.3))) * 43758.5453);
            float dist = length(f - (float2(h1, h2) - 0.5) * 0.45);
            float dotShape = smoothstep(0.28, 0.04, dist);
            float viewPhase = dot(viewDirWS, normalize(normalWS + float3(h1 - 0.5, h2 - 0.5, 0.35)));
            float twinkle = pow(saturate(sin(viewPhase * 18.0 + h1 * 6.2831) * 0.5 + 0.5), 4.0);
            return (half)(dotShape * (0.35 + 0.65 * twinkle));
        }
        ENDHLSL

        // ============================================================================================
        // PASS 0: VeilBack (SRPDefaultUnlit) - Two-Pass translucent veil backface sorting (lilToon MIT)
        // Enabled ONLY when _TwoPassTrans > 0.5 via MaterialBinder (0 extra draw calls on opaque mats)
        // ============================================================================================
        Pass
        {
            Name "VeilBack"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            ZWrite Off
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vertVeilBack
            #pragma fragment fragVeilBack

            struct VeilAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct VeilVaryings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float3 positionWS  : TEXCOORD2;
            };

            VeilVaryings vertVeilBack(VeilAttributes IN)
            {
                VeilVaryings OUT;
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.positionHCS = TransformWorldToHClip(OUT.positionWS);
                OUT.normalWS = TransformObjectToWorldNormal(-IN.normalOS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            half4 fragVeilBack(VeilVaryings IN) : SV_Target
            {
                if (_TwoPassTrans < 0.5h) clip(-1.0);
                half4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv);
                half rawA = baseSample.a * _BaseColor.a;
                if (_Cutoff > 0.001h) clip(rawA - _Cutoff);
                half3 vWS = (half3)SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half3 nWS = (half3)SafeNormalize(IN.normalWS);
                half ndotv = saturate(abs(dot(nWS, vWS)));
                half fres = pow(1.0h - ndotv, 2.2h);
                half3 col = baseSample.rgb * _BaseColor.rgb * _BaseColorScale * 0.90h;
                col = ScspFilmicShoulder(col, _FilmicShoulder);
                half a = saturate(rawA * _OpacityScale * (0.72h + 0.28h * fres));
                if (a < 0.01h) clip(-1.0);
                return half4(col, a);
            }
            ENDHLSL
        }

        // ============================================================================================
        // PASS 1: ForwardLit (UniversalForward) - 8 SCSP Material Families
        // ============================================================================================
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]

            // Hair writes Stencil bit 16 so EyeThroughHair pass can softly reveal eyes/brows behind bangs
            Stencil
            {
                Ref [_HairStencilRef]
                WriteMask 16
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 tangentOS  : TANGENT;
                float2 uv         : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv          : TEXCOORD0;
                float3 positionWS  : TEXCOORD1;
                float3 normalWS    : TEXCOORD2;
                float4 tangentWS   : TEXCOORD3;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(IN.normalOS, IN.tangentOS);
                OUT.positionHCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = normInputs.normalWS;
                OUT.tangentWS = float4(normInputs.tangentWS, IN.tangentOS.w);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            half4 frag(Varyings IN, half facing : VFACE) : SV_Target
            {
                int fam = (int)(_ScspFamily + 0.5h);
                float2 uv = IN.uv;
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                float3 geoN = SafeNormalize(IN.normalWS) * (facing < 0.0h ? -1.0 : 1.0);
                float3 tWS = SafeNormalize(IN.tangentWS.xyz);
                float3 bWS = SafeNormalize(cross(geoN, tWS) * IN.tangentWS.w);

                // ---- Family 7: Cheek / FaceLine Overlay (handles alpha=255 face_cheek_01 cleanly) ----
                if (fam == 7)
                {
                    half4 ck = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
                    // For RGB blush textures with opaque alpha=1 (face_cheek_01.png), extract soft blush weight from chroma/darkness
                    half luma = dot(ck.rgb, half3(0.299h, 0.587h, 0.114h));
                    half chroma = max(ck.r, max(ck.g, ck.b)) - min(ck.r, min(ck.g, ck.b));
                    half rgbKey = saturate(chroma * 2.2h + (1.0h - luma) * 1.4h);
                    half effectiveA = (ck.a > 0.98h) ? saturate(rgbKey * _CheekStrength) : saturate(ck.a * _CheekStrength);
                    if (effectiveA < 0.008h) clip(-1.0);
                    return half4(ck.rgb, effectiveA);
                }

                // ---- Family 3: Native 4-Map Parallax Eye (Sclera + Parallax Iris + Catchlight) ----
                // Completely eliminates eye_blended black-sclera regression!
                if (fam == 3)
                {
                    half4 scleraSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
                    half3 scleraCol = scleraSample.rgb * _BaseColor.rgb * _EyeScleraBright;

                    // View vector in tangent space for radial iris parallax & gentle catchlight shift
                    float3 vTS = float3(dot(vWS, tWS), dot(vWS, bWS), max(0.25, abs(dot(vWS, geoN))));
                    float plxDepth = (_HasRimMaskMap > 0.5h) ? SAMPLE_TEXTURE2D(_RimMaskMap, sampler_SpecMap, uv).r : 0.0;
                    float2 irisUV = uv - (vTS.xy / vTS.z) * (plxDepth * (float)_EyeParallaxScale);

                    half3 eyeCol = scleraCol;
                    if (_HasShadeMap > 0.5h)
                    {
                        half4 irisSample = SAMPLE_TEXTURE2D(_ShadeMap, sampler_ShadeMap, irisUV);
                        // Smooth anti-aliased iris composite over clean opaque sclera (never clip sclera!)
                        eyeCol = lerp(scleraCol, irisSample.rgb * _BaseColor.rgb, saturate(irisSample.a));
                    }

                    // Gentle studio lighting on eyeball (never murky)
                    Light eyeLight = GetMainLight();
                    half eyeNdotL = saturate((half)dot(geoN, eyeLight.direction) * 0.5h + 0.5h);
                    half3 eyeShade = lerp(half3(0.90h, 0.88h, 0.92h), half3(1.03h, 1.02h, 1.02h), eyeNdotL);
                    eyeCol *= eyeShade;

                    // Native eye_high.A starlight catchlight dots (screen-blend in LDR)
                    if (_HasSpecMap > 0.5h && _EyeHighlightStrength > 0.001h)
                    {
                        float2 hiUV = uv + vTS.xy * (float)_EyeHighlightShift;
                        half4 hiSample = SAMPLE_TEXTURE2D(_SpecMap, sampler_ShadeMap, hiUV);
                        half hiMask = hiSample.a * _EyeHighlightStrength;
                        half3 hiCol = hiSample.rgb * hiMask;
                        eyeCol = 1.0h - (1.0h - saturate(eyeCol)) * (1.0h - saturate(hiCol));
                    }

                    eyeCol = ScspFilmicShoulder(eyeCol, _FilmicShoulder * 0.65h);
                    return half4(eyeCol, 1.0h);
                }

                // ---- Standard Base Albedo + Alpha Gate ----
                half4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
                half3 albedo = baseSample.rgb * _BaseColor.rgb * _BaseColorScale;
                half rawAlpha = baseSample.a * _BaseColor.a;
                if (_Cutoff > 0.001h)
                {
                    clip(rawAlpha - _Cutoff);
                }
                half outAlpha = (_ZWrite > 0.5h || _ForceOpaqueAlpha > 0.5h)
                    ? 1.0h
                    : saturate(rawAlpha * _OpacityScale);
                if (_SolidAlphaFix > 0.5h && _ZWrite > 0.5h) outAlpha = 1.0h;

                // Optional Tangent Normal
                float3 n = geoN;
                if (_HasNormalMap > 0.5h && _NormalStrength > 0.001h && fam != 4)
                {
                    half4 nSample = SAMPLE_TEXTURE2D(_NormalMap, sampler_SpecMap, uv);
                    half3 nTS = UnpackNormalScale(nSample, _NormalStrength);
                    n = SafeNormalize(tWS * nTS.x + bWS * nTS.y + geoN * nTS.z);
                }

                // Soften facial normal toward spherical head forward so real NdotL never creates dirty nose/cheek smudges
                float3 lightN = n;
                if (fam == 4)
                {
                    float3 sphN = geoN;
                    if (dot(_FaceHeadPosWS.xyz, _FaceHeadPosWS.xyz) > 1e-4)
                    {
                        float3 fromHead = IN.positionWS - _FaceHeadPosWS.xyz;
                        if (dot(fromHead, fromHead) > 1e-6) sphN = normalize(fromHead);
                    }
                    else if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                    {
                        sphN = SafeNormalize(lerp(geoN, normalize(_FaceHeadFwdWS.xyz), 0.55));
                    }
                    lightN = SafeNormalize(lerp(geoN, sphN, _FaceNormalSoften));
                }

                // Main Light + Real Shadow (strictly damped on Face <= 0.03 to prevent harsh nose/bangs dirt!)
                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half3 lightDir = (half3)mainLight.direction;
                half3 lightCol = min((half3)mainLight.color, half3(1.15h, 1.15h, 1.15h));
                half rawShadowAtten = mainLight.shadowAttenuation;
                half shadowWeight = (fam == 4) ? min(_ReceiveShadowStrength, 0.03h) : _ReceiveShadowStrength;
                half shadowAtten = lerp(1.0h, rawShadowAtten, shadowWeight);

                half ndotlRaw = (half)dot(lightN, (float3)lightDir);
                half halfLambert = ndotlRaw * 0.5h + 0.5h;
                half ndotv = saturate((half)dot(n, vWS));

                // Sample Native Auxiliary Maps (when present)
                half4 shadeSample = (_HasShadeMap > 0.5h) ? SAMPLE_TEXTURE2D(_ShadeMap, sampler_ShadeMap, uv) : half4(1, 1, 1, 1);
                half4 specSample  = (_HasSpecMap > 0.5h)  ? SAMPLE_TEXTURE2D(_SpecMap, sampler_SpecMap, uv) : half4(0.18, 0.72, 0.0, 1.0);
                half4 rimMask     = (_HasRimMaskMap > 0.5h) ? SAMPLE_TEXTURE2D(_RimMaskMap, sampler_SpecMap, uv) : half4(1, 1, 1, 1);

                // Toon diffuse ramp with native _ShadeMap (bs_b / face_sd) subtle AO guidance
                half shadeGuide = 1.0h;
                if (_HasShadeMap > 0.5h && (fam == 0 || fam == 4 || fam == 5))
                {
                    // Remap dark crevices gently so white idol dresses & porcelain faces stay bright & airy
                    shadeGuide = lerp(1.0h, lerp(0.55h, 1.0h, shadeSample.r), _ShadeMapStrength);
                }

                half litInput = halfLambert * shadowAtten * shadeGuide + _ShadowOffset;
                half litFactor = smoothstep(0.5h - _ShadowSmooth, 0.5h + _ShadowSmooth, litInput);

                // Clean idol studio ambient + light blend
                half3 studioFill = half3(0.95h, 0.94h, 0.96h);
                half3 shadowTint = lerp(half3(1, 1, 1), _ShadowColor.rgb, 1.0h - _ShadowFloor);
                half3 shadeFactor = lerp(shadowTint, half3(1.02h, 1.01h, 1.01h), litFactor);
                half3 color = albedo * shadeFactor * lerp(studioFill, lightCol, 0.36h);

                // ---- Family 4 (Face) & Family 1 (BodySkin): Porcelain Warm-Pink SSS + Backlight (lilToon MIT) ----
                if (fam == 4 || fam == 1)
                {
                    // Warm peach-pink terminator SSS band right along the shadow edge
                    half borderBand = smoothstep(0.5h - _ShadowBorderRange, 0.5h, litInput)
                                    * (1.0h - smoothstep(0.5h, 0.5h + _ShadowBorderRange, litInput));
                    half sssMask = (fam == 4) ? 0.78h : 1.0h;
                    color = lerp(color, color * lerp(half3(1, 1, 1), _ShadowBorderColor.rgb * 1.12h, 0.75h), saturate(borderBand * _SkinSssStrength * sssMask));

                    // Soft warm backlight transmission along limb/cheek edges
                    half backDot = saturate((half)dot(-lightDir, (half3)vWS) * 0.5h + 0.5h);
                    half backRim = pow(1.0h - ndotv, 2.8h) * (0.45h + 0.55h * backDot);
                    half skinRimGate = (fam == 1 && _HasRimMaskMap > 0.5h) ? rimMask.r : 1.0h;
                    color += albedo * _BacklightColor.rgb * (backRim * _BacklightStrength * skinRimGate);

                    // Native face_Rmask: G=soft cheek contour glow, R/B=subtle nose-bridge catchlight
                    if (fam == 4 && _HasRimMaskMap > 0.5h && _FaceCheekGlow > 0.001h)
                    {
                        half cheekMask = rimMask.g;
                        half noseBridge = saturate(rimMask.r - rimMask.g);
                        color += half3(1.0h, 0.90h, 0.88h) * (cheekMask * (1.0h - ndotv) * _FaceCheekGlow * 0.55h);
                        color += half3(1.0h, 0.97h, 0.95h) * (noseBridge * _FaceCheekGlow * 0.28h);
                    }
                }

                // ---- Family 2: Idol Stage Hair (Native Hair_RingMask.A * Rnoise.R Angel Ring + Aniso) ----
                if (fam == 2)
                {
                    // Shift angel-ring UV gently with camera view elevation so ring glides smoothly like SCSP live stage
                    float2 ringUV = float2(uv.x, saturate(uv.y + (float)vWS.y * (float)_AngelRingPitchShift));
                    half ringBand = (_HasShadeMap > 0.5h)
                        ? SAMPLE_TEXTURE2D(_ShadeMap, sampler_ShadeMap, ringUV).a
                        : pow(saturate(1.0h - abs(uv.y - 0.68h) * 5.0h), 2.0h);

                    // Strand jagged breakup from native NN_hair_00_Rnoise.png
                    half strandNoise = (_HasSpecMap > 0.5h)
                        ? SAMPLE_TEXTURE2D(_SpecMap, sampler_SpecMap, float2(uv.x * 2.0, uv.y)).r
                        : 0.65h;
                    half ringJagged = smoothstep(0.18h, 0.82h, ringBand * lerp(1.0h, 0.35h + strandNoise * 1.15h, _AngelRingNoiseScale));

                    // View-angle moderation so angel ring feels glossy on top/front without harsh neon stripe
                    half3 hVec = SafeNormalize((float3)lightDir + vWS);
                    half bDotH = (half)dot(bWS, hVec);
                    half kajiya = pow(sqrt(saturate(1.0h - bDotH * bDotH)), 26.0h);
                    half frontView = smoothstep(0.05h, 0.45h, ndotv);

                    half3 ringTint = lerp(albedo * 1.35h + half3(0.16h, 0.14h, 0.16h), _AngelRingColor.rgb, 0.52h);
                    half ringFactor = ringJagged * frontView * (0.52h + 0.48h * litFactor) * _AngelRingStrength;
                    color += ringTint * (ringFactor * 0.46h);

                    // Secondary soft silk hair sheen (lilToon MIT)
                    color += ringTint * (kajiya * _HairAnisoStrength * (0.45h + 0.55h * litFactor) * 0.32h);
                }

                // ---- Family 0: Stage Dress / Cloth / Pearl / Metal / Glitter (Native SPmap R/G/B) ----
                if (fam == 0)
                {
                    half specWeight = specSample.r;
                    half roughness  = saturate(specSample.g * _RoughnessScale);
                    half glitterMsk = specSample.b;

                    half3 hVec = SafeNormalize((float3)lightDir + vWS);
                    half ndoth = saturate((half)dot(n, (float3)hVec));
                    half specExp = lerp(96.0h, 10.0h, roughness);
                    half specLobe = pow(ndoth, specExp) * specWeight * _SpecularScale;
                    half3 specTint = lerp(half3(1.0h, 0.99h, 0.98h), albedo * 1.25h, saturate(glitterMsk * 0.5h + specWeight * 0.25h));
                    color += specTint * (specLobe * (0.38h + 0.62h * litFactor) * 0.48h);

                    // Subtle fabric satin sheen on matte stage cloth
                    half clothSheen = pow(1.0h - ndotv, 3.0h) * (1.0h - roughness * 0.5h);
                    color += lerp(albedo, half3(1, 1, 1), 0.45h) * (clothSheen * 0.10h);

                    // Native SPmap.B starlight sequin / metallic sparkle
                    if (_HasSpecMap > 0.5h && glitterMsk > 0.04h && _GlitterStrength > 0.001h)
                    {
                        half sparkle = ScspGlitterSparkle(uv, vWS, n, _GlitterDensity);
                        color += _GlitterColor.rgb * (sparkle * glitterMsk * _GlitterStrength * (0.45h + 0.55h * litFactor));
                    }
                }

                // ---- Family 5: Dual-Mode Tights + Glitter + Live TightsTuner (LcL-SilkAndShade MIT) ----
                if (fam == 5)
                {
                    half tEnabled = max(_TightsEnabled, 1.0h);
                    half tTransmit = pow(ndotv, max(0.25h, _TightsTransmitPower)) * _TightsTransmitStrength;
                    half tEdge = pow(1.0h - ndotv, max(0.25h, _TightsEdgePower)) * _TightsEdgeStrength;
                    half grazingSheen = pow(saturate(1.0h - ndotv), 2.2h) * smoothstep(0.0h, 0.27h, ndotv);
                    half midBand = exp(-pow((ndotv - _TightsSheenCenter) / max(0.06h, _TightsSheenWidth), 2.0h));
                    half silkGloss = (_HasSpecMap > 0.5h) ? saturate(1.15h - specSample.g * 0.85h) : 0.65h;
                    half3 litScale = shadeFactor * lerp(studioFill, lightCol * 1.03h, 0.38h);

                    half3 tightsCol = color;
                    if (_TightsMode > 0.5h)
                    {
                        // White / Pastel Over-knee Socks & Tights: warm peach-pink micro skin glow at center, clean pearl-white edge
                        half3 fleshUnder = lerp(albedo, albedo * _TightsTransmitColor.rgb * 1.05h + _TightsTransmitColor.rgb * 0.14h, 0.62h);
                        tightsCol = lerp(albedo, fleshUnder, saturate(tTransmit * 0.72h));
                        tightsCol = lerp(tightsCol, lerp(albedo, _TightsEdgeColor.rgb, 0.58h), saturate(tEdge * 0.65h));
                        tightsCol *= litScale;
                        tightsCol += _TightsSheenColor.rgb * ((grazingSheen * 0.65h + midBand * 0.52h) * _TightsSheenStrength * silkGloss * (0.55h + 0.45h * litFactor));
                    }
                    else
                    {
                        // Black / Dark Tights (e.g. Madoka asymmetric glitter black tights): Fresnel skin-through + deep velvety edge
                        half3 baseDark = lerp(albedo * 0.60h, albedo, _TightsBasePreserve);
                        half3 fleshTrans = _TightsTransmitColor.rgb * (0.76h + 0.32h * albedo);
                        tightsCol = lerp(baseDark, fleshTrans, saturate(tTransmit));
                        tightsCol = lerp(tightsCol, _TightsEdgeColor.rgb, saturate(tEdge));
                        tightsCol *= litScale;
                        tightsCol += _TightsSheenColor.rgb * ((grazingSheen * 0.70h + midBand * 0.62h) * _TightsSheenStrength * silkGloss * (0.48h + 0.52h * litFactor));
                    }

                    // Preserve native SPmap.B glitter sparkles on glitter tights!
                    if (_HasSpecMap > 0.5h && specSample.b > 0.04h && _GlitterStrength > 0.001h)
                    {
                        half sparkle = ScspGlitterSparkle(uv, vWS, n, _GlitterDensity);
                        tightsCol += _GlitterColor.rgb * (sparkle * specSample.b * _GlitterStrength * (0.48h + 0.52h * litFactor));
                    }
                    color = lerp(color, tightsCol, tEnabled);
                }

                // ---- Family 6: Sheer Wedding Veil / Tulle / Lace (Front Pass) ----
                if (fam == 6)
                {
                    half fres = pow(1.0h - ndotv, 2.25h);
                    color = lerp(color, albedo * 1.05h, 0.22h);
                    color += lerp(half3(0.97h, 0.98h, 1.0h), albedo * 1.20h, 0.35h) * (fres * 0.24h);
                    outAlpha = saturate(outAlpha + fres * _VeilFresnelAlpha * (1.0h - outAlpha) * smoothstep(0.02h, 0.14h, outAlpha));
                }

                // ---- Native FO_RIM Stage Rim Light (gated by Rmask & FO_RIM1/2 LUT) ----
                if (_RimStrength > 0.001h && fam != 4 && fam != 6)
                {
                    half fresX = saturate(1.0h - ndotv);
                    half rimCurve = (_HasRimFalloffMap > 0.5h)
                        ? SAMPLE_TEXTURE2D(_RimFalloffMap, sampler_ShadeMap, float2(fresX, 0.5)).r
                        : pow(fresX, max(1.5h, _RimPower));
                    half rimUp = saturate((half)n.y * 0.32h + 0.74h);
                    half rGate = (_HasRimMaskMap > 0.5h) ? rimMask.r : 1.0h;
                    // On Dress, Rmask average can be low; lift slightly so subtle stage rim still breathes
                    if (fam == 0 && _HasRimMaskMap > 0.5h) rGate = lerp(0.35h, 1.0h, rGate);
                    half famScale = (fam == 1) ? 0.52h : (fam == 5 ? 0.42h : 1.0h);
                    color += _RimColor.rgb * (rimCurve * rimUp * rGate * famScale * _RimStrength * (0.45h + 0.55h * litFactor));
                }

                // ---- Soft LDR Emissive (0 HDR / 0 Bloom) ----
                if (_EmissiveIntensity > 0.001h && _PetEmissionOff < 0.5)
                {
                    color += albedo * _EmissiveColor.rgb * _EmissiveIntensity;
                }

                color = ScspFilmicShoulder(color, _FilmicShoulder);
                return half4(color, outAlpha);
            }
            ENDHLSL
        }

        // ============================================================================================
        // PASS 2: ShadowCaster
        // ============================================================================================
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
                    half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).a * _BaseColor.a;
                    clip(a - max(0.38h, _Cutoff));
                }
                return 0;
            }
            ENDHLSL
        }

        // ============================================================================================
        // PASS 3: Outline (OutlinePass) - Distance-Compensated + Native _OutlineMaskMap (ot/face_Lmask)
        // ============================================================================================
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
                OUT.uv = IN.uv;

                float camDist = length(_WorldSpaceCameraPos.xyz - posWS);
                float width = _OutlineWidth;
                posOS += extrudeN * width;
                OUT.positionHCS = TransformObjectToHClip(posOS);

                if (width > 0.0)
                {
                    float4 centerHCS = TransformObjectToHClip(posOS - extrudeN * width);
                    float2 centerUV = centerHCS.xy / max(centerHCS.w, 1e-5);
                    float2 edgeUV = OUT.positionHCS.xy / max(OUT.positionHCS.w, 1e-5);
                    float2 deltaPx = (edgeUV - centerUV) * _ScaledScreenParams.xy * 0.5;
                    float pxLen = length(deltaPx);
                    float distComp = clamp(camDist / 2.0, 0.38, 1.22);
                    bool isFaceOutline = (_ScspFamily > 3.5h && _ScspFamily < 4.5h);
                    float minPx = isFaceOutline ? 0.24 : (float)_OutlineMinPixels;
                    float maxPx = isFaceOutline ? 0.68 : max(minPx, (float)_OutlineMaxPixels);
                    float targetPx = clamp(max(pxLen * distComp, minPx), minPx, maxPx);
                    float2 dirPx = (pxLen > 1e-4) ? (deltaPx / pxLen) : float2(0.0, 1.0);
                    float2 expandPx = (targetPx - pxLen) * dirPx;
                    OUT.positionHCS.xy += expandPx * (2.0 * OUT.positionHCS.w / max(_ScaledScreenParams.xy, float2(1.0, 1.0)));
                    float zBias = (isFaceOutline ? 0.00038 : 0.00014) * OUT.positionHCS.w;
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
                if (_OutlineWidth <= 0.00001 || _ZWrite < 0.5h) clip(-1.0);
                float2 uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                half4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv);
                if (_Cutoff > 0.001h)
                {
                    clip(baseSample.a * _BaseColor.a - _Cutoff);
                }

                // Native SCSP _OutlineTex (*_ot / face_Lmask / Hair_LineMask): black suppresses outline on lace/eyes/lips!
                half otMask = 1.0h;
                if (_HasOutlineMaskMap > 0.5h)
                {
                    otMask = SAMPLE_TEXTURE2D(_OutlineMaskMap, sampler_BaseMap, uv).r;
                    clip(otMask - 0.12h);
                }

                half3 baseRgb = baseSample.rgb * _BaseColor.rgb;
                half3 hsv = ScspRgbToHsv(baseRgb);
                hsv.y = saturate(hsv.y * 1.18h + 0.05h * step(0.05h, hsv.y));
                hsv.z = clamp(hsv.z * 0.40h + 0.05h, 0.07h, 0.48h);
                half3 adaptiveInk = ScspHsvToRgb(hsv);
                // Keep white bridal/stage dresses with delicate lavender-grey outline instead of harsh black
                half isWhiteCloth = (1.0h - smoothstep(0.06h, 0.22h, hsv.y)) * smoothstep(0.55h, 0.88h, max(baseRgb.r, max(baseRgb.g, baseRgb.b)));
                adaptiveInk = lerp(adaptiveInk, half3(0.48h, 0.46h, 0.55h), isWhiteCloth * 0.68h);

                bool isFaceOutline = (_ScspFamily > 3.5h && _ScspFamily < 4.5h);
                half blendAmt = isFaceOutline ? 0.24h : saturate(_OutlineAlbedoBlend);
                // SCSP native warm rose-brown facial/skin ink (matches native _OutlineColor ~ 0.435, 0.345, 0.302)
                half3 outlineRGB = isFaceOutline
                    ? lerp(half3(0.54h, 0.40h, 0.38h), saturate(adaptiveInk * 1.35h + half3(0.16h, 0.11h, 0.10h)), blendAmt)
                    : lerp(_OutlineColor.rgb, adaptiveInk, blendAmt);

                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half softEdge = smoothstep(0.0h, max(0.05h, (half)_OutlineSoftEdge), saturate(abs(dot(nWS, vWS))));
                half outA = _OutlineColor.a * softEdge * smoothstep(0.12h, 0.60h, otMask) * (isFaceOutline ? 0.72h : 1.0h);
                return half4(outlineRGB, outA);
            }
            ENDHLSL
        }

        // ============================================================================================
        // PASS 4: EyeThroughHair (ZzzEyeThroughHair) - Softly reveals brows/lashes/eyes behind bangs
        // Enabled ONLY when _EyeThroughAlpha > 0.001 via MaterialBinder (0 extra draw calls elsewhere)
        // ============================================================================================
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

                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half headFront = 1.0h;
                if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                    headFront = smoothstep(0.15h, 0.42h, (half)dot(normalize(_FaceHeadFwdWS.xyz), vWS));
                half frontFacing = smoothstep(0.15h, 0.42h, (half)dot(nWS, vWS)) * headFront;
                if (frontFacing <= 0.001h) clip(-1.0);

                // Support both brows/lashes (_BaseMap) and native 4-map eyes (_ShadeMap iris over sclera)
                int fam = (int)(_ScspFamily + 0.5h);
                half4 texCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;
                if (fam == 3 && _HasShadeMap > 0.5h)
                {
                    half4 irisSample = SAMPLE_TEXTURE2D(_ShadeMap, sampler_ShadeMap, IN.uv);
                    texCol.rgb = lerp(texCol.rgb, irisSample.rgb * _BaseColor.rgb, saturate(irisSample.a));
                    texCol.a = max(irisSample.a, 0.35h);
                }
                clip(texCol.a - 0.12h);

                half outAlpha = saturate(texCol.a) * saturate(_EyeThroughAlpha) * frontFacing;
                return half4(texCol.rgb, outAlpha);
            }
            ENDHLSL
        }
    }
}
