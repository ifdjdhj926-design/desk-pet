// DeskPet/AnimeToon_WuWa - independent Wuthering Waves hybrid PBR+NPR toon shader (v22.11).
// Unity 6000.0.8f1 / URP 17.0.3. Passes: ForwardLit, ShadowCaster, Outline.
// Single UnityPerMaterial CBUFFER (SRP Batcher). 7 unique SAMPLER declarations (budget <= 16).
// Zero custom multi_compile keywords (only 3 standard URP shadow pragmas). Zero HDR/Bloom dependency.
// Material families (_WuWaFamily):
//   0 = Cloth / Body Hybrid (native _BumpMap RGBA: RG=Normal, B=Metallic, A=Roughness;
//       _TypeMaskMap Gen1 _ID [R=1 Skin, R~0.8 Silk/Tights, R=0 Cloth/Metal] or Gen2 _FTM)
//   1 = Hair / Bangs (native _HairMaskMap _HM [R=TipGlow, G=HandPaintedAnisoMask, B=AO]
//       + HeadUp-stabilized dual-lobe Kajiya-Kay angel ring with light-hair anti-overexposure)
//   2 = Face (Bip001Head-calibrated spherical-blended anime shading, warm peach SSS, clean bangs shadow)
//   3 = Eye / Iris (native UV0-aligned _EyeMaskMap T_HDMF_EM: lower-iris glow, depth & crisp catchlights)
//   4 = Star / Emissive FX (alpha-cutout luminous resonance mark)
Shader "DeskPet/AnimeToon_WuWa"
{
    Properties
    {
        // ---- Textures (9 texture slots sharing 7 unique SAMPLERs; budget <= 16) ----
        _BaseMap ("Base Map _D (sRGB)", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1,1,1,1)
        _EmissionMap ("Emission Map (sRGB)", 2D) = "black" {}

        _BumpMap ("Normal+Metallic+Roughness _N (Linear RGBA: RG=Normal, B=Metal, A=Rough)", 2D) = "bump" {}
        _HairUvMap ("Hair Flow UV Map _HN (Linear RG)", 2D) = "bump" {}

        _HairMaskMap ("Hair Mask _HM (Linear RGBA: R=TipGlow, G=SpecMask, B=AO)", 2D) = "white" {}
        _TypeMaskMap ("Type Mask _ID / _FTM (Linear RGBA)", 2D) = "black" {}
        _RampMap ("Ramp LUT _Skin / _HR (sRGB Clamp)", 2D) = "white" {}
        _EyeMaskMap ("Eye Mask T_HDMF_EM (Linear RGBA)", 2D) = "black" {}
        _NoiseMaskMap ("Optional Detail / Noise Mask (Linear)", 2D) = "white" {}

        // ---- Render state ----
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 0
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendAlpha ("Dst Blend Alpha", Float) = 10
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _ForceOpaqueAlpha ("Force Opaque Alpha", Float) = 0
        _SolidAlphaFix ("Solid Alpha Fix", Float) = 0

        // ---- Family & Feature Gates ----
        _WuWaFamily ("Family (0=Cloth/Body,1=Hair,2=Face,3=Eye,4=StarFX)", Float) = 0
        _SpecialMode ("Legacy Compat Mode (0=Default,3=Eye,4=Face)", Float) = 0
        _HasNormalRM ("Has Native _N (RG=N, B=Metal, A=Rough)", Float) = 0
        _HasHairMask ("Has Native Hair Mask _HM", Float) = 0
        _HasHairUvMap ("Has Gen2 Hair Flow _HN", Float) = 0
        _IdMapMode ("TypeMask Mode (0=None, 1=Gen1 _ID, 2=Gen2 _FTM)", Float) = 0
        _HasRampMap ("Has Native Ramp LUT _Skin", Float) = 0
        _HasEyeMask ("Has Native Eye Mask _EM", Float) = 0
        _HasEmissionMap ("Has Emission Map", Float) = 0
        _IsTranslucentVeil ("Translucent Veil / Crystal Polish", Float) = 0

        // ---- Normals & Diffuse / Shadow ----
        _NormalStrength ("Normal Strength", Range(0, 1.5)) = 0.65
        _NormalFlipY ("Flip Normal Green (UE DX=1)", Float) = 1.0
        _ShadowColor ("Shadow Tint Color", Color) = (0.74, 0.74, 0.84, 1)
        _SkinShadowColor ("Body/Face Skin Shadow Tint", Color) = (0.93, 0.80, 0.78, 1)
        _ShadowThreshold ("Shadow Threshold", Range(0.1, 0.9)) = 0.48
        _ShadowSmooth ("Shadow Feather Smoothness", Range(0.02, 0.45)) = 0.11
        _ShadowFloor ("Shadow Brightness Floor", Range(0.35, 1.0)) = 0.68
        _RampTintStrength ("Ramp LUT Shadow Tint Weight", Range(0, 1)) = 0.28
        _ReceiveShadowStrength ("Cast Shadow Strength", Range(0, 1)) = 0.52
        _SkinSssStrength ("Skin Terminator SSS Warmth", Range(0, 1)) = 0.48
        _SkinSssColor ("Skin SSS Tint", Color) = (0.99, 0.46, 0.34, 1)

        // ---- PBR-NPR Cloth / Silk / Tights / Metal & Luminous Studio IBL ----
        _SpecStrength ("Direct Specular Strength", Range(0, 2.5)) = 1.05
        _MetallicScale ("Metallic Scale (_N.b)", Range(0, 1.5)) = 1.0
        _RoughnessScale ("Roughness Scale (_N.a)", Range(0.3, 1.6)) = 1.0
        _DefaultMetallic ("Fallback Metallic (no _N)", Range(0, 1)) = 0.0
        _DefaultRoughness ("Fallback Roughness (no _N)", Range(0.05, 1.0)) = 0.82
        _EnvReflStrength ("Studio IBL Reflection Strength", Range(0, 2.5)) = 1.05
        _SilkSheenStrength ("Silk / Brocade Satin Sheen Strength", Range(0, 1.2)) = 0.36
        _FabricSheenStrength ("Matte Cloth Velvet Sheen Strength", Range(0, 0.5)) = 0.09
        _RimStrength ("Studio Rim Light Strength", Range(0, 1)) = 0.15
        _RimPower ("Studio Rim Power", Range(1.0, 10.0)) = 4.0
        _RimColor ("Studio Rim Color", Color) = (0.96, 0.97, 1.0, 1)

        // ---- Stockings / Tights (driven per-pixel by _ID.r ~ 0.8 or _TightsForce) ----
        _TightsStrength ("Stockings / Tights Shader Strength", Range(0, 1.5)) = 1.0
        _TightsSkinColor ("Dark Tights Warm Flesh Tint", Color) = (0.72, 0.48, 0.38, 1)
        _TightsEdgeColor ("Dark Tights Velvet Edge Color", Color) = (0.045, 0.042, 0.055, 1)
        _TightsSheenStrength ("Tights Fine Silk Sheen", Range(0, 0.6)) = 0.18
        _PearlSilkSheen ("Light/Pearl Silk Luster", Range(0, 0.8)) = 0.26

        // ---- Signature WuWa Silky Hair Dual-Lobe Angel Ring ----
        _HairAnisoStrength ("Hair Aniso Ring Strength", Range(0, 2.5)) = 1.05
        _HairMaskBoost ("Hair _HM.g Painted Strand Boost", Range(0, 1.5)) = 0.55
        _HairShift1 ("Hair Primary Shift", Range(-1, 1)) = -0.10
        _HairShift2 ("Hair Secondary Halo Shift", Range(-1, 1)) = 0.16
        _HairExp1 ("Hair Primary Sharpness", Range(8, 220)) = 72.0
        _HairExp2 ("Hair Halo Sharpness", Range(4, 64)) = 14.0
        _HairTipGlowStrength ("Hair _HM.r Tip Accent Glow", Range(0, 1.5)) = 0.28
        _HairAoStrength ("Hair _HM.b Crevice AO Strength", Range(0, 1)) = 0.38
        _HairAnisoColor ("Hair Aniso Tint", Color) = (1.0, 0.99, 0.98, 1)

        // ---- Face & Eye ----
        _FaceSphereBlend ("Face Spherical Normal Blend", Range(0, 1)) = 0.64
        _FaceShadowStrength ("Face Shadow Contrast", Range(0, 1)) = 0.42
        _FaceReceiveShadow ("Face Bangs Cast Shadow", Range(0, 1)) = 0.18
        _EyeHighlightStrength ("Eye _EM Catchlight Strength", Range(0, 2.0)) = 0.82
        _EyeLowerBounce ("Eye Lower Iris Translucency", Range(0, 1.0)) = 0.34
        _EyeUpperLidShadow ("Eye Upper Lid Depth", Range(0, 0.6)) = 0.18

        // ---- Emissive & Tone ----
        _EmissiveColor ("Emissive Color", Color) = (1, 1, 1, 1)
        _EmissiveIntensity ("Emissive Intensity", Range(0, 5)) = 0.0
        _FilmicShoulder ("LDR Filmic Shoulder", Range(0, 1)) = 0.88
        _WuWaSatLift ("WuWa Highlight Chroma Polish", Range(0, 1)) = 0.25

        // ---- Adaptive Restrained Outline ----
        _OutlineWidth ("Outline Width", Range(0, 0.01)) = 0.00055
        _OutlineColor ("Outline Fallback Color", Color) = (0.16, 0.14, 0.17, 1)
        _OutlineMinPixels ("Outline Min Screen Pixels", Range(0, 3)) = 0.55
        _OutlineMaxPixels ("Outline Max Screen Pixels", Range(0.5, 5)) = 1.45
        _OutlineSoftEdge ("Outline Soft Grazing AA", Range(0.05, 1)) = 0.32
        _OutlineAlbedoBlend ("Outline Adaptive BaseColor Blend", Range(0, 1)) = 0.85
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
            half _WuWaFamily, _SpecialMode;
            half _HasNormalRM, _HasHairMask, _HasHairUvMap, _IdMapMode;
            half _HasRampMap, _HasEyeMask, _HasEmissionMap, _IsTranslucentVeil;
            half _NormalStrength, _NormalFlipY;
            half4 _ShadowColor, _SkinShadowColor;
            half _ShadowThreshold, _ShadowSmooth, _ShadowFloor;
            half _RampTintStrength, _ReceiveShadowStrength;
            half _SkinSssStrength;
            half4 _SkinSssColor;
            half _SpecStrength, _MetallicScale, _RoughnessScale;
            half _DefaultMetallic, _DefaultRoughness;
            half _EnvReflStrength, _SilkSheenStrength, _FabricSheenStrength;
            half _RimStrength, _RimPower;
            half4 _RimColor;
            half _TightsStrength, _TightsSheenStrength, _PearlSilkSheen;
            half4 _TightsSkinColor, _TightsEdgeColor;
            half _HairAnisoStrength, _HairMaskBoost;
            half _HairShift1, _HairShift2, _HairExp1, _HairExp2;
            half _HairTipGlowStrength, _HairAoStrength;
            half4 _HairAnisoColor;
            half _FaceSphereBlend, _FaceShadowStrength, _FaceReceiveShadow;
            half _EyeHighlightStrength, _EyeLowerBounce, _EyeUpperLidShadow;
            half4 _EmissiveColor;
            half _EmissiveIntensity, _FilmicShoulder, _WuWaSatLift;
            float _OutlineWidth;
            half4 _OutlineColor;
            half _OutlineMinPixels, _OutlineMaxPixels, _OutlineSoftEdge, _OutlineAlbedoBlend;
        CBUFFER_END

        // Global head-bone axes populated by PetCharacterManager (Bip001Head calibrated for game=="wuwa").
        float4 _FaceHeadFwdWS;
        float4 _FaceHeadRightWS;
        float4 _FaceHeadPosWS;
        float4 _FaceHeadUpWS;
        float _PetEmissionOff;

        // 7 unique SAMPLER declarations (budget <= 16).
        TEXTURE2D(_BaseMap);        SAMPLER(sampler_BaseMap);
        TEXTURE2D(_EmissionMap);

        TEXTURE2D(_BumpMap);        SAMPLER(sampler_BumpMap);
        TEXTURE2D(_HairUvMap);

        TEXTURE2D(_HairMaskMap);    SAMPLER(sampler_HairMaskMap);
        TEXTURE2D(_TypeMaskMap);    SAMPLER(sampler_TypeMaskMap);
        TEXTURE2D(_RampMap);        SAMPLER(sampler_RampMap);
        TEXTURE2D(_EyeMaskMap);     SAMPLER(sampler_EyeMaskMap);
        TEXTURE2D(_NoiseMaskMap);   SAMPLER(sampler_NoiseMaskMap);

        // ---- Color & Tone Helpers ----
        half3 WuRgbToHsv(half3 c)
        {
            half4 K = half4(0.0h, -1.0h / 3.0h, 2.0h / 3.0h, -1.0h);
            half4 p = lerp(half4(c.bg, K.wz), half4(c.gb, K.xy), step(c.b, c.g));
            half4 q = lerp(half4(p.xyw, c.r), half4(c.r, p.yzx), step(p.x, c.r));
            half d = q.x - min(q.w, q.y);
            half e = 1.0e-4h;
            return half3(abs(q.z + (q.w - q.y) / (6.0h * d + e)), d / (q.x + e), q.x);
        }

        half3 WuHsvToRgb(half3 c)
        {
            half4 K = half4(1.0h, 2.0h / 3.0h, 1.0h / 3.0h, 3.0h);
            half3 p = abs(frac(c.xxx + K.xyz) * 6.0h - K.www);
            return c.z * lerp(K.xxx, saturate(p - K.xxx), c.y);
        }

        // LDR C1 filmic highlight shoulder (strictly identity <= knee; prevents dead-white clipping).
        half3 WuFilmicShoulderKnee(half3 col, half strength, half knee)
        {
            if (strength <= 0.001h) return col;
            half headroom = max(1.0h - knee, 0.05h);
            half3 over = max(col - knee, 0.0h);
            half3 rolled = min(col, knee) + (headroom * over) / (over + headroom);
            return lerp(col, rolled, strength);
        }

        half3 WuFilmicShoulder(half3 col, half strength)
        {
            return WuFilmicShoulderKnee(col, strength, 0.82h);
        }

        // Screen-space normal variance specular AA (prevents filigree/gold trim shimmering).
        half WuSpecularAA(float3 nWS, half a)
        {
            float3 dndx = ddx(nWS);
            float3 dndy = ddy(nWS);
            float variance = 0.18 * (dot(dndx, dndx) + dot(dndy, dndy));
            float kernelRough2 = min(2.0 * variance, 0.18);
            return (half)sqrt(min((float)a * (float)a + kernelRough2, 1.0));
        }

        // Energy-conserving GGX microfacet specular.
        half WuGGXSpec(half ndoth, half ndotv, half ndotl, half a)
        {
            half a2 = max(a * a, 0.002h);
            half denom = (ndoth * ndoth) * (a2 - 1.0h) + 1.0h;
            half D = a2 / max(3.14159265h * denom * denom, 1.0e-4h);
            half k = (a + 1.0h) * (a + 1.0h) * 0.125h;
            half gv = ndotv / max(ndotv * (1.0h - k) + k, 1.0e-4h);
            half gl = ndotl / max(ndotl * (1.0h - k) + k, 1.0e-4h);
            return min(D * gv * gl / max(4.0h * ndotv * ndotl, 0.05h), 12.0h);
        }

        // Analytic EnvBRDF approximation for luminous metallic & crystal IBL.
        half3 WuEnvBRDF(half3 f0, half roughness, half ndotv)
        {
            half gloss = 1.0h - roughness;
            half fres = pow(1.0h - saturate(ndotv), 5.0h);
            half3 maxF = max(half3(gloss, gloss, gloss), f0);
            return f0 + (maxF - f0) * fres;
        }

        // Analytic WuWa luminous studio environment (crisp zenith softbox + warm-gold key + icy-cyan rim strip).
        half3 WuEvalStudioEnv(float3 reflDirWS, half roughness)
        {
            half gloss = saturate(1.0h - roughness);
            half sharpExp = lerp(4.0h, 72.0h, gloss * gloss);
            half broadExp = lerp(1.8h, 11.0h, gloss);

            float3 keyPanel  = normalize(float3(-0.30, 0.80, -0.52));
            float3 rimPanel  = normalize(float3( 0.72, 0.42,  0.55));
            float3 fillPanel = normalize(float3(-0.60, 0.24, -0.76));

            half keyPeak  = pow(saturate(dot(reflDirWS, keyPanel)),  sharpExp) * 1.25h
                          + pow(saturate(dot(reflDirWS, keyPanel)),  broadExp) * 0.24h;
            half rimPeak  = pow(saturate(dot(reflDirWS, rimPanel)),  sharpExp * 0.85h) * 0.88h
                          + pow(saturate(dot(reflDirWS, rimPanel)),  broadExp) * 0.18h;
            half fillPeak = pow(saturate(dot(reflDirWS, fillPanel)), broadExp) * 0.22h;

            half skyBand = smoothstep(-0.20h, 0.56h, (half)reflDirWS.y);
            half3 envBase = lerp(half3(0.13h, 0.14h, 0.18h), half3(0.50h, 0.54h, 0.62h), skyBand);
            return envBase * 0.48h
                 + half3(1.00h, 0.98h, 0.94h) * keyPeak
                 + half3(0.84h, 0.93h, 1.00h) * rimPeak
                 + half3(1.00h, 0.94h, 0.88h) * fillPeak;
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]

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
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 normalWS    : TEXCOORD0;
                float3 positionWS  : TEXCOORD1;
                float2 uv          : TEXCOORD2;
                float2 uv0         : TEXCOORD3;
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
                return OUT;
            }

            // Screen-space cotangent frame (WuWa GLBs contain POSITION/NORMAL/TEXCOORD_0 with no TANGENT).
            void BuildCotangentFrame(float3 nWS, float3 posWS, float2 uv, out float3 tWS, out float3 bWS)
            {
                float3 dp1 = ddx(posWS);
                float3 dp2 = ddy(posWS);
                float2 duv1 = ddx(uv);
                float2 duv2 = ddy(uv);

                float3 dp2perp = cross(dp2, nWS);
                float3 dp1perp = cross(nWS, dp1);
                float3 t = dp2perp * duv1.x + dp1perp * duv2.x;
                float3 b = dp2perp * duv1.y + dp1perp * duv2.y;

                float maxSq = max(dot(t, t), dot(b, b));
                if (maxSq > 1e-18)
                {
                    float invMax = rsqrt(maxSq);
                    tWS = t * invMax;
                    bWS = b * invMax;
                }
                else
                {
                    float3 up = abs(nWS.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
                    tWS = SafeNormalize(cross(up, nWS));
                    bWS = SafeNormalize(cross(nWS, tWS));
                }
            }

            half4 frag(Varyings IN, half facing : VFACE) : SV_Target
            {
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;

                // Alpha contract: honor _Cutoff, guarantee solid 1.0 alpha on opaque/cutout desktop surfaces.
                half forceOpaque = (_ForceOpaqueAlpha > 0.5h && _ZWrite > 0.5h && _Cutoff <= 0.001h) ? 1.0h : 0.0h;
                if (forceOpaque < 0.5h) clip(albedo.a - _Cutoff);
                half outAlpha = (forceOpaque > 0.5h || _SolidAlphaFix > 0.5h) ? 1.0h : albedo.a;

                // Effective family (supports both explicit _WuWaFamily and legacy _SpecialMode compatibility).
                int fam = (int)round(_WuWaFamily);
                if (fam == 0 && _SpecialMode >= 2.5h && _SpecialMode < 3.5h) fam = 3;
                if (fam == 0 && _SpecialMode >= 3.5h && _SpecialMode < 4.5h) fam = 2;

                // =========================================================================
                // FAMILY 4: STAR / EMISSIVE FX (MI_5XingStar, MI_6XingStar, MI_3XingStar)
                // =========================================================================
                if (fam == 4)
                {
                    half3 fxCol = albedo.rgb;
                    if (_EmissiveIntensity > 0.001h && _PetEmissionOff < 0.5)
                    {
                        fxCol += albedo.rgb * _EmissiveColor.rgb * _EmissiveIntensity;
                    }
                    fxCol = WuFilmicShoulder(fxCol, _FilmicShoulder * 0.75h);
                    return half4(fxCol, outAlpha);
                }

                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                half rawShadow = mainLight.shadowAttenuation;
                float3 l = normalize(mainLight.direction);
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                float3 geomN = SafeNormalize(IN.normalWS) * (facing < 0.0 ? -1.0 : 1.0);
                float3 n = geomN;

                // =========================================================================
                // FAMILY 3: EYE / IRIS (Native UV0-Aligned T_HDMF_EM Layered Catchlights)
                // =========================================================================
                if (fam == 3)
                {
                    float ndotlEye = dot(n, l) * 0.5 + 0.5;
                    half eyeShadow = lerp(0.94h, 1.0h, rawShadow);
                    half3 eyeShade = lerp(half3(0.94h, 0.94h, 0.97h), half3(1.05h, 1.05h, 1.05h), smoothstep(0.15, 0.85, ndotlEye)) * eyeShadow;
                    half3 eyeCol = albedo.rgb * eyeShade;

                    // Separate chroma-bearing iris from clean white sclera.
                    half maxC = max(albedo.r, max(albedo.g, albedo.b));
                    half minC = min(albedo.r, min(albedo.g, albedo.b));
                    half chroma = maxC - minC;
                    half luma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half irisMask = saturate(smoothstep(0.05h, 0.16h, chroma) + (1.0h - smoothstep(0.32h, 0.68h, luma)) * 0.65h);

                    // View-space eye normal for subtle upper-lid curve shadow.
                    float3 nVS = SafeNormalize(mul((float3x3)UNITY_MATRIX_V, n));
                    half upperLid = smoothstep(0.08h, 0.58h, (half)nVS.y);
                    eyeCol *= lerp(half3(1.0h, 1.0h, 1.0h), half3(0.78h, 0.76h, 0.84h), upperLid * _EyeUpperLidShadow);

                    if (_HasEyeMask > 0.5h)
                    {
                        // Subtle view parallax for crisp glassy cornea depth.
                        float3 hRight = (dot(_FaceHeadRightWS.xyz, _FaceHeadRightWS.xyz) > 0.25)
                            ? normalize(_FaceHeadRightWS.xyz)
                            : float3(-1.0, 0.0, 0.0);
                        float3 hUp = (dot(_FaceHeadUpWS.xyz, _FaceHeadUpWS.xyz) > 0.25)
                            ? normalize(_FaceHeadUpWS.xyz)
                            : float3(0.0, 1.0, 0.0);
                        float2 parallax = float2(dot(viewDirWS, hRight), -dot(viewDirWS, hUp)) * 0.014;

                        half4 emBase = SAMPLE_TEXTURE2D(_EyeMaskMap, sampler_EyeMaskMap, IN.uv0);
                        half4 emPar  = SAMPLE_TEXTURE2D(_EyeMaskMap, sampler_EyeMaskMap, saturate(IN.uv0 + parallax));

                        // EM.g: radial iris/pupil mask (0 at center pupil, 1 at outer iris/sclera).
                        half irisCircle = 1.0h - smoothstep(0.35h, 0.92h, emBase.g);

                        // EM.r: soft luminous lower-iris bounce & upper corneal sheen.
                        half lowerRegion = smoothstep(0.38h, 0.62h, (half)IN.uv0.y); // UV0.y=0 top or bottom depending on V flip
                        half lowerBounce = emBase.r * irisMask;
                        half3 irisBounceTint = lerp(albedo.rgb * 1.25h + half3(0.06h, 0.06h, 0.08h), half3(0.98h, 0.99h, 1.0h), 0.28h);
                        eyeCol += irisBounceTint * (lowerBounce * _EyeLowerBounce * lerp(0.55h, 0.85h, lowerRegion));

                        // EM.b: crisp WuWa jewel catchlight sparkles (with subtle parallax + shadow gate).
                        half catchlight = emPar.b * saturate(irisMask + irisCircle * 0.5h);
                        eyeCol += half3(1.00h, 0.99h, 0.98h) * (catchlight * _EyeHighlightStrength * 0.40h * lerp(0.65h, 1.0h, rawShadow));
                    }
                    else
                    {
                        // Fallback lower-iris translucency if no _EM texture.
                        half lowerArc = saturate(-nVS.y * 0.85h + 0.25h) * (1.0h - upperLid);
                        eyeCol += lerp(albedo.rgb, half3(0.96h, 0.98h, 1.0h), 0.28h) * (lowerArc * irisMask * _EyeLowerBounce * 0.45h);
                    }

                    // Delicate corneal wet Blinn-Phong micro-glint.
                    float3 eyeH = SafeNormalize(l + viewDirWS);
                    half eyeGlint = pow(saturate(dot(n, eyeH)), 96.0h) * rawShadow * irisMask;
                    eyeCol += half3(1.0h, 0.99h, 0.97h) * (eyeGlint * 0.22h);

                    eyeCol = WuFilmicShoulder(eyeCol, _FilmicShoulder * 0.65h);
                    return half4(eyeCol, outAlpha);
                }

                // =========================================================================
                // FAMILY 2: FACE (Bip001Head-Calibrated Spherical-Blended Clean Anime Face)
                // =========================================================================
                if (fam == 2)
                {
                    // Separate face skin from inner mouth/ears via _TypeMaskMap (_Face_ID.r ~ 1 on skin).
                    half faceSkinMask = 1.0h;
                    if (_IdMapMode > 0.5h && _IdMapMode < 1.5h)
                    {
                        half idR = SAMPLE_TEXTURE2D(_TypeMaskMap, sampler_TypeMaskMap, IN.uv0).r;
                        faceSkinMask = smoothstep(0.35h, 0.75h, idR);
                    }

                    // Smooth spherical head normal eliminates nose/cheek hard shadow triangles without needing UV1 SDF.
                    float3 faceN = n;
                    if (_FaceHeadPosWS.w > 0.5 && _FaceSphereBlend > 0.001h)
                    {
                        float3 headCenter = _FaceHeadPosWS.xyz;
                        float3 radial = IN.positionWS - headCenter;
                        float rLen = length(radial);
                        if (rLen > 0.005)
                        {
                            float3 sphereN = radial / rLen;
                            // Slight forward bias along calibrated head forward keeps frontal desktop view radiant!
                            if (dot(_FaceHeadFwdWS.xyz, _FaceHeadFwdWS.xyz) > 0.25)
                            {
                                sphereN = SafeNormalize(lerp(sphereN, normalize(_FaceHeadFwdWS.xyz), 0.22));
                            }
                            faceN = SafeNormalize(lerp(n, sphereN, saturate(_FaceSphereBlend) * faceSkinMask));
                        }
                    }

                    float ndotlFace = dot(faceN, l) * 0.5 + 0.5;
                    // Gentle frontal light wrap so face stays luminous & clean under key light while sculpting cheek turns.
                    half faceLit = smoothstep(0.24h, 0.72h, (half)ndotlFace);
                    faceLit = lerp(1.0h, faceLit, saturate(_FaceShadowStrength));

                    half3 faceLitCol = albedo.rgb * half3(1.015h, 1.005h, 0.995h);
                    half3 faceShadowCol = albedo.rgb * lerp(half3(1.0h, 1.0h, 1.0h), _SkinShadowColor.rgb, 0.65h);
                    half3 faceCol = lerp(faceShadowCol, faceLitCol, faceLit);

                    // Rosy peach terminator subsurface band.
                    half faceTerm = 4.0h * faceLit * (1.0h - faceLit) * faceSkinMask;
                    faceCol += albedo.rgb * _SkinSssColor.rgb * (faceTerm * _SkinSssStrength * 0.14h);

                    // Soft warm-peach bangs cast shadow (never dirty grey).
                    if (_FaceReceiveShadow > 0.001h)
                    {
                        half bangsLit = smoothstep(0.08h, 0.94h, rawShadow);
                        half3 bangsTint = lerp(half3(0.92h, 0.81h, 0.79h), _SkinShadowColor.rgb, 0.35h);
                        faceCol *= lerp(lerp(half3(1.0h, 1.0h, 1.0h), bangsTint, _FaceReceiveShadow), half3(1.0h, 1.0h, 1.0h), bangsLit);
                    }

                    // Delicate cheek/jaw rim polish.
                    half faceNdotV = saturate(abs(dot(faceN, viewDirWS)));
                    half faceRim = pow(1.0h - faceNdotV, 3.8h) * faceSkinMask;
                    faceCol += half3(1.0h, 0.95h, 0.91h) * (faceRim * 0.045h * lerp(0.5h, 1.0h, rawShadow));

                    faceCol = WuFilmicShoulder(faceCol, _FilmicShoulder * 0.75h);
                    return half4(faceCol, outAlpha);
                }

                // =========================================================================
                // SHARED COTANGENT TBN & NATIVE _N (RG=Normal, B=Metallic, A=Roughness)
                // =========================================================================
                float3 tWS, bWS;
                BuildCotangentFrame(geomN, IN.positionWS, IN.uv, tWS, bWS);

                half metallic = _DefaultMetallic;
                half roughness = _DefaultRoughness;

                if (_HasNormalRM > 0.5h)
                {
                    half4 nrm = SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, IN.uv);
                    metallic = saturate(nrm.b * _MetallicScale);
                    roughness = clamp(nrm.a * _RoughnessScale, 0.08h, 0.96h);

                    if (_NormalStrength > 0.001h)
                    {
                        float2 nXY = nrm.rg * 2.0 - 1.0;
                        if (_NormalFlipY > 0.5h) nXY.y = -nXY.y;
                        float nZ = sqrt(saturate(1.0 - dot(nXY, nXY)));
                        n = SafeNormalize((nXY.x * (float)_NormalStrength) * tWS + (nXY.y * (float)_NormalStrength) * bWS + nZ * geomN);
                    }
                }

                float ndotlRaw = dot(n, l);
                float ndotlHalf = ndotlRaw * 0.5 + 0.5;
                half castShadow = lerp(1.0h, smoothstep(0.06h, 0.94h, rawShadow), _ReceiveShadowStrength);
                half ndotv = saturate(abs(dot(n, viewDirWS)));

                // =========================================================================
                // FAMILY 1: HAIR / BANGS (Signature WuWa Silky Translucent Hair + _HM)
                // =========================================================================
                if (fam == 1)
                {
                    half4 hm = (_HasHairMask > 0.5h)
                        ? SAMPLE_TEXTURE2D(_HairMaskMap, sampler_HairMaskMap, IN.uv0)
                        : half4(0.0h, 0.35h, 1.0h, 1.0h);

                    // Clean 2-tone cel hair diffuse with subtle root/crevice AO from _HM.b.
                    half hairLit = smoothstep(_ShadowThreshold - _ShadowSmooth, _ShadowThreshold + _ShadowSmooth, (half)ndotlHalf);
                    hairLit *= lerp(0.32h, 1.0h, castShadow);

                    half hairHemi = lerp(0.94h, 1.05h, saturate((half)n.y * 0.5h + 0.5h));
                    half3 hairShadowAlb = albedo.rgb * lerp(half3(1.0h, 1.0h, 1.0h), _ShadowColor.rgb, 0.56h);
                    half3 hairCol = lerp(hairShadowAlb * (_ShadowFloor * hairHemi), albedo.rgb * (hairHemi * lerp(half3(1.0h, 1.0h, 1.0h), mainLight.color.rgb, 0.35h)), hairLit);

                    // Native _HM.b root/crevice AO.
                    half hairAo = lerp(1.0h - saturate(_HairAoStrength), 1.0h, saturate(hm.b));
                    hairCol *= hairAo;

                    if (_HairAnisoStrength > 0.001h)
                    {
                        // Stabilized head-up axis from calibrated Bip001Head -> seamless angel ring across all hair cards!
                        float3 headUp = (dot(_FaceHeadUpWS.xyz, _FaceHeadUpWS.xyz) > 0.25)
                            ? normalize(_FaceHeadUpWS.xyz)
                            : float3(0.0, 1.0, 0.0);

                        // Use smooth blended normal (geomN + gentle normal map) so angel ring never shatters into noisy speckles.
                        float3 anisoN = SafeNormalize(lerp(geomN, n, 0.35));
                        float3 sideDir = cross(anisoN, headUp);
                        float sideLen = length(sideDir);
                        float3 strandT = (sideLen > 1e-4)
                            ? SafeNormalize(cross(anisoN, sideDir / sideLen))
                            : bWS;

                        // Gen-2 WuWa HairUVMap (_HN.png) optional strand tangent flow modulation.
                        if (_HasHairUvMap > 0.5h)
                        {
                            float2 hnFlow = SAMPLE_TEXTURE2D(_HairUvMap, sampler_BumpMap, IN.uv0).rg * 2.0 - 1.0;
                            float3 flowWS = SafeNormalize(hnFlow.x * tWS + hnFlow.y * bWS);
                            if (dot(flowWS, strandT) < 0.0) flowWS = -flowWS;
                            strandT = SafeNormalize(lerp(strandT, flowWS, 0.28));
                        }

                        // Pitch-damped half-vector keeps angel ring gracefully arched across crown & bangs.
                        float3 vDamp = SafeNormalize(viewDirWS - headUp * (dot(viewDirWS, headUp) * 0.44));
                        float3 lDamp = SafeNormalize(l - headUp * (dot(l, headUp) * 0.34));
                        float3 hHair = SafeNormalize(vDamp + lDamp);

                        // Subtle strand variation from _HM.g (native WuWa painted hair highlight mask!).
                        half hmSpec = saturate(hm.g);
                        half strandJitter = (hmSpec - 0.25h) * 0.14h;

                        float3 t1 = SafeNormalize(strandT + anisoN * ((float)_HairShift1 + (float)strandJitter));
                        float3 t2 = SafeNormalize(strandT + anisoN * ((float)_HairShift2 + (float)strandJitter * 0.5));
                        float dotT1H = dot(t1, hHair);
                        float dotT2H = dot(t2, hHair);
                        float sinT1H = sqrt(saturate(1.0 - dotT1H * dotT1H));
                        float sinT2H = sqrt(saturate(1.0 - dotT2H * dotT2H));

                        half lobe1 = (half)pow(sinT1H, clamp((float)_HairExp1, 8.0, 220.0));
                        // Crisp silk-ribbon shaping (clear glossy peak, smooth edges, 0 plastic bands).
                        lobe1 = smoothstep(0.12h, 0.76h, lobe1) * (0.52h + 0.48h * lobe1);
                        half lobe2 = (half)pow(sinT2H, clamp((float)_HairExp2, 4.0, 64.0));

                        // Native _HM.g painted lock highlights amplify & sculpt the angel ring organically!
                        half paintedMod = lerp(1.0h, 0.58h + 1.35h * hmSpec, saturate(_HairMaskBoost));
                        half hairFacing = pow(saturate(dot(anisoN, viewDirWS)), 0.72h);
                        half hairLitGate = lerp(0.30h, 1.0h, smoothstep(0.12h, 0.84h, (half)ndotlHalf)) * lerp(0.45h, 1.0h, castShadow);

                        // Hair-luminance adaptive energy conservation (CRITICAL for white/silver/cyan vs crimson vs black hair!).
                        half hairLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half isDarkHair  = 1.0h - smoothstep(0.08h, 0.30h, hairLuma);
                        half isLightHair = smoothstep(0.46h, 0.76h, hairLuma);

                        // On light/white/silver hair (Jinhsi, Shorekeeper, Camellya):
                        // gentle cool-pearl contrast frame around the ring gives translucent depth WITHOUT dead-white clipping!
                        if (isLightHair > 0.05h)
                        {
                            half haloFrame = smoothstep(0.16h, 0.66h, lobe2) * (1.0h - lobe1);
                            half3 frameTint = lerp(half3(0.81h, 0.85h, 0.93h), albedo.rgb * 0.78h + half3(0.05h, 0.07h, 0.13h), 0.45h);
                            hairCol *= lerp(half3(1.0h, 1.0h, 1.0h), frameTint, haloFrame * isLightHair * hairFacing * 0.56h);
                        }

                        // Silk highlight palette by hair brightness:
                        // Dark hair (Rover) -> crisp obsidian-indigo silk sheen (zero chalky grey wash!)
                        // Mid/Red/Pink hair (Changli) -> warm luminous rose-champagne silk
                        // Light/White hair (Jinhsi/Shorekeeper/Camellya) -> delicate pearlescent silk (energy-capped!)
                        half3 darkSilk  = lerp(albedo.rgb * 1.12h + half3(0.08h, 0.10h, 0.14h), half3(0.32h, 0.36h, 0.45h), 0.36h);
                        half3 midSilk   = lerp(albedo.rgb * 1.28h + half3(0.13h, 0.11h, 0.11h), half3(1.00h, 0.95h, 0.92h), 0.38h);
                        half3 lightSilk = lerp(albedo.rgb * 0.68h + half3(0.20h, 0.22h, 0.27h), half3(0.96h, 0.98h, 1.00h), 0.52h);
                        half3 primaryCol = lerp(lerp(midSilk, darkSilk, isDarkHair), lightSilk, isLightHair) * _HairAnisoColor.rgb;
                        half3 haloCol = lerp(albedo.rgb * 1.05h + half3(0.025h, 0.028h, 0.04h), primaryCol, 0.38h);

                        // Energy conservation: light hair capped at 0.46 (0 dead-white clip), dark hair restrained at 0.84 (0 metallic grey wash).
                        half energyScale = lerp(1.0h, 0.46h, isLightHair) * lerp(1.0h, 0.84h, isDarkHair);
                        half ringEnergy = (lobe1 * paintedMod * 0.46h) * hairFacing * hairLitGate * _HairAnisoStrength * energyScale;
                        half haloEnergy = (lobe2 * lerp(0.12h, 0.06h, isDarkHair)) * hairFacing * hairLitGate * _HairAnisoStrength * energyScale;
                        // Subtle painted strand gloss directly from _HM.g adds authentic WuWa multi-strand silkiness.
                        half strandGloss = hmSpec * smoothstep(0.24h, 0.86h, lobe2) * lerp(0.13h, 0.08h, isDarkHair) * hairFacing * hairLitGate * _HairAnisoStrength * energyScale;

                        hairCol += primaryCol * (ringEnergy + strandGloss) + haloCol * haloEnergy;
                    }

                    // Native _HM.r hair tip / ember accent lift (e.g. Changli flame tips).
                    if (_HasHairMask > 0.5h && _HairTipGlowStrength > 0.001h && _PetEmissionOff < 0.5)
                    {
                        half tipMask = saturate(hm.r);
                        hairCol += albedo.rgb * (tipMask * _HairTipGlowStrength * 0.45h);
                    }

                    // Crisp luminous hair rim light.
                    if (_RimStrength > 0.001h)
                    {
                        half rimF = pow(1.0h - ndotv, max(2.2h, _RimPower));
                        half rimDir = saturate(dot(geomN, normalize(float3(0.56, 0.45, 0.69))) * 0.5h + 0.55h);
                        half3 hairRimCol = lerp(albedo.rgb * 0.65h + half3(0.24h, 0.25h, 0.30h), _RimColor.rgb, 0.52h);
                        hairCol += hairRimCol * (rimF * rimDir * _RimStrength * 0.68h * lerp(0.45h, 1.0h, castShadow));
                    }

                    hairCol = WuFilmicShoulderKnee(hairCol, _FilmicShoulder, 0.78h);
                    if (_WuWaSatLift > 0.001h)
                    {
                        half hL = dot(hairCol, half3(0.212673h, 0.715152h, 0.072175h));
                        half hQ = clamp(hL - 0.48h, 0.0h, 0.52h);
                        hairCol = lerp(hairCol, hL + (hairCol - hL) * (hQ * hQ + 1.0h), _WuWaSatLift);
                    }
                    return half4(hairCol, outAlpha);
                }

                // =========================================================================
                // FAMILY 0: CLOTH / BODY HYBRID (Per-Pixel Skin / Silk / Tights / Metal / Cloth)
                // =========================================================================
                half skinMask = 0.0h;
                half tightsMask = 0.0h;
                half ftmSpecBoost = 1.0h;
                half rampRowV = 0.25h;

                if (_IdMapMode > 0.5h && _IdMapMode < 1.5h)
                {
                    // Gen 1 WuWa TypeMask (*_ID.png):
                    //   R ~ 1.0 (>= 0.90): Exposed Body Skin
                    //   R ~ 0.8 (0.72..0.87): Silk Stockings / Tights
                    //   R ~ 0.0 (< 0.15): Cloth / Metal / Leather
                    //   G: Ramp LUT row index
                    half4 idTex = SAMPLE_TEXTURE2D(_TypeMaskMap, sampler_TypeMaskMap, IN.uv0);
                    skinMask = smoothstep(0.88h, 0.96h, idTex.r);
                    tightsMask = smoothstep(0.68h, 0.76h, idTex.r) * (1.0h - skinMask) * saturate(_TightsStrength);
                    rampRowV = clamp(idTex.g, 0.08h, 0.92h);
                }
                else if (_IdMapMode >= 1.5h)
                {
                    // Gen 2 WuWa TypeMask (*_FTM.png, e.g. wuwa_1502 Rover):
                    //   A ~ 1.0 on skin (coupled with warm peach skin hue & non-metallic)
                    //   G = material specular / silk-leather modulation
                    half4 ftm = SAMPLE_TEXTURE2D(_TypeMaskMap, sampler_TypeMaskMap, IN.uv0);
                    half warmPeach = smoothstep(0.04h, 0.14h, albedo.r - albedo.b) * smoothstep(0.45h, 0.70h, albedo.r) * (1.0h - smoothstep(0.15h, 0.40h, metallic));
                    skinMask = smoothstep(0.75h, 0.95h, ftm.a) * warmPeach;
                    ftmSpecBoost = lerp(0.85h, 1.30h, saturate(ftm.g));
                    // Detect dark sheer stockings on Gen 2 legs if explicitly enabled via _TightsStrength > 1.05
                    if (_TightsStrength > 1.05h)
                    {
                        half lumaC = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                        half darkLowMetal = (1.0h - smoothstep(0.08h, 0.22h, lumaC)) * (1.0h - smoothstep(0.15h, 0.45h, metallic)) * (1.0h - skinMask);
                        tightsMask = darkLowMetal * smoothstep(0.55h, 0.82h, roughness) * saturate(_TightsStrength - 1.0h);
                    }
                }

                half clothMask = saturate(1.0h - skinMask - tightsMask);

                // Base 2-tone cel diffuse with optional gentle Ramp LUT tinting.
                half litBand = smoothstep(_ShadowThreshold - _ShadowSmooth, _ShadowThreshold + _ShadowSmooth, (half)ndotlHalf);
                litBand *= lerp(0.30h, 1.0h, castShadow);

                half hemiMod = lerp(0.92h, 1.06h, saturate((half)n.y * 0.5h + 0.5h));
                half3 clothShadowTint = _ShadowColor.rgb;
                if (_HasRampMap > 0.5h && _RampTintStrength > 0.001h)
                {
                    half3 rampSample = SAMPLE_TEXTURE2D_LOD(_RampMap, sampler_RampMap, float2(0.18, rampRowV), 0).rgb;
                    half rampLuma = dot(rampSample, half3(0.2126h, 0.7152h, 0.0722h));
                    if (rampLuma > 0.12h)
                    {
                        // Normalize ramp tint luminance so it adds authentic WuWa shadow hue without darkening/muddying.
                        half3 normTint = clamp(rampSample / max(rampLuma, 0.25h) * 0.76h, 0.52h, 0.96h);
                        clothShadowTint = lerp(clothShadowTint, normTint, saturate(_RampTintStrength));
                    }
                }

                half3 activeShadowTint = lerp(clothShadowTint, _SkinShadowColor.rgb, skinMask);
                half activeFloor = lerp(_ShadowFloor, max(_ShadowFloor, 0.76h), skinMask);
                half3 shadowCol = albedo.rgb * lerp(half3(1.0h, 1.0h, 1.0h), activeShadowTint, 0.58h) * (activeFloor * hemiMod);
                half3 litCol = albedo.rgb * (hemiMod * lerp(half3(1.0h, 1.0h, 1.0h), mainLight.color.rgb, 0.42h));
                half3 color = lerp(shadowCol, litCol, litBand);

                // ---- Sub-region A: Body Skin (skinMask) ----
                if (skinMask > 0.001h)
                {
                    half skinTerm = 4.0h * litBand * (1.0h - litBand);
                    half3 sssAdd = albedo.rgb * _SkinSssColor.rgb * (skinTerm * _SkinSssStrength * 0.22h * lerp(0.5h, 1.0h, castShadow));
                    float3 skinH = SafeNormalize(l + viewDirWS);
                    half skinSpec = WuGGXSpec(saturate(dot(n, skinH)), ndotv, saturate(ndotlRaw), 0.56h) * 0.022h * saturate(ndotlRaw) * castShadow;
                    color += (sssAdd + half3(1.0h, 0.94h, 0.90h) * (skinSpec * _SpecStrength)) * skinMask;
                }

                // ---- Sub-region B: Cloth / Silk Brocade / Leather / Metal (clothMask) ----
                half smoothness = saturate(1.0h - roughness);
                half solidMetal = smoothstep(0.30h, 0.78h, metallic) * clothMask;

                // PBR Energy Conservation on true metallic pieces (gold trim, buckles, jade/crystal metal).
                color *= lerp(1.0h, 0.28h, solidMetal * 0.88h);

                float3 hVec = SafeNormalize(l + viewDirWS);
                half ndoth = saturate(dot(n, hVec));
                half ndotlClamped = saturate(ndotlRaw);
                half aSpec = WuSpecularAA(n, max(roughness * roughness, 0.016h));

                half3 f0 = lerp(half3(0.04h, 0.04h, 0.045h), albedo.rgb * 1.10h + half3(0.03h, 0.03h, 0.03h), metallic);
                half fresSpec = pow(1.0h - saturate(dot(hVec, viewDirWS)), 5.0h);
                half3 F = f0 + (1.0h - f0) * fresSpec;
                half ggxTerm = WuGGXSpec(ndoth, ndotv, ndotlClamped, aSpec);

                // Separate matte cloth (roughness > 0.82 -> near-0 plastic GGX) from glossy silk/leather/metal!
                half specEnergyGate = lerp(smoothstep(0.16h, 0.58h, smoothness), 1.0h, solidMetal);
                half specGain = lerp(0.70h, 1.45h, solidMetal) * specEnergyGate * clothMask * ftmSpecBoost * _SpecStrength;
                color += ggxTerm * F * mainLight.color.rgb * (ndotlClamped * lerp(0.32h, 1.0h, castShadow) * specGain);

                // Analytic Luminous Studio IBL (makes gold filigree, metal buckles, jade & crystal gleam cleanly).
                if (_EnvReflStrength > 0.001h)
                {
                    float3 reflDirWS = reflect(-viewDirWS, n);
                    half3 studioEnv = WuEvalStudioEnv(reflDirWS, roughness);
                    half3 envF = WuEnvBRDF(f0, roughness, ndotv);
                    // Matte cotton/linen (smoothness < 0.25) gets 0 IBL; satin/leather gets subtle luster; metal gets crisp reflection!
                    half envGate = lerp(pow(smoothstep(0.24h, 0.80h, smoothness), 1.5h) * 0.48h, 1.12h, solidMetal);
                    color += studioEnv * envF * (envGate * _EnvReflStrength * clothMask * lerp(0.55h, 1.0h, castShadow));
                }

                // Silk / Brocade Satin Sheen (reads intermediate roughness bands in _N.a, e.g. Changli floral brocade & Jinhsi pearl silk!).
                if (_SilkSheenStrength > 0.001h)
                {
                    half silkBand = smoothstep(0.14h, 0.34h, smoothness) * (1.0h - smoothstep(0.68h, 0.88h, smoothness)) * (1.0h - solidMetal) * clothMask;
                    half silkFres = pow(1.0h - ndotv, 2.4h) * 0.55h + pow(ndoth, 18.0h) * 0.45h;
                    half3 silkCol = lerp(albedo.rgb * 1.18h + half3(0.12h, 0.12h, 0.14h), half3(1.00h, 0.98h, 0.96h), 0.36h);
                    color += silkCol * (silkFres * silkBand * _SilkSheenStrength * lerp(0.35h, 1.0h, litBand) * lerp(0.55h, 1.0h, castShadow));
                }

                // Matte Cloth Micro-Velvet Sheen (grazing soft fabric scatter ONLY on rough matte cloth).
                if (_FabricSheenStrength > 0.001h)
                {
                    half matteMask = (1.0h - solidMetal) * (1.0h - smoothstep(0.25h, 0.55h, smoothness)) * clothMask;
                    half sheenF = pow(1.0h - ndotv, 3.2h);
                    half3 sheenCol = lerp(albedo.rgb * 0.78h + half3(0.14h, 0.14h, 0.16h), half3(0.88h, 0.90h, 0.94h), 0.32h);
                    color += sheenCol * (sheenF * matteMask * _FabricSheenStrength * lerp(0.35h, 1.0h, litBand));
                }

                // ---- Sub-region C: Silk Stockings / Black Tights (tightsMask from _ID.r ~ 0.8) ----
                if (tightsMask > 0.001h)
                {
                    half tFacing = saturate(ndotv);
                    half tRampK = lerp(0.58h, 1.0h, litBand);
                    half tLuma = dot(albedo.rgb, half3(0.2126h, 0.7152h, 0.0722h));
                    half isLightSilk = smoothstep(0.28h, 0.52h, tLuma);

                    // Dark/Black Tights (Changli): warm skin-through core + velvety dark silhouette + nylon sheen.
                    half3 darkT = color;
                    half tSkinF = pow(max(tFacing, 0.0001h), 1.42h);
                    darkT = lerp(darkT, darkT * 0.66h + _TightsSkinColor.rgb * (0.34h * tRampK), saturate(tSkinF * 0.56h));
                    half tEdgeF = pow(1.0h - tFacing, 2.4h);
                    darkT = lerp(darkT, _TightsEdgeColor.rgb * lerp(0.55h, 1.0h, tRampK), saturate(tEdgeF * 0.68h));
                    half tBandX = (tFacing - 0.55h) / 0.28h;
                    half tBand = saturate(1.0h - tBandX * tBandX);
                    tBand *= tBand;
                    darkT += half3(0.56h, 0.54h, 0.58h) * (tBand * _TightsSheenStrength * (0.45h + 0.55h * litBand) * lerp(0.55h, 1.0h, castShadow));

                    // Light/Pearlescent Silk Stockings (Jinhsi, Shorekeeper): luminous satin contour + soft lavender-cool rim.
                    half3 lightT = color;
                    half pearlContour = pow(1.0h - tFacing, 2.0h);
                    lightT *= lerp(half3(1.0h, 1.0h, 1.0h), half3(0.80h, 0.83h, 0.92h), pearlContour * 0.46h);
                    lightT += lerp(albedo.rgb * 0.78h + half3(0.18h, 0.20h, 0.25h), half3(0.96h, 0.98h, 1.0h), 0.46h)
                            * (tBand * _PearlSilkSheen * (0.45h + 0.55h * litBand) * lerp(0.55h, 1.0h, castShadow));

                    color = lerp(color, lerp(darkT, lightT, isLightSilk), tightsMask);
                }

                // Translucent Veil / Starry Crystal Polish (e.g. Shorekeeper Alpha veil & crystal ribbons).
                if (_IsTranslucentVeil > 0.5h)
                {
                    half veilFres = pow(1.0h - ndotv, 2.4h);
                    half3 veilTint = lerp(albedo.rgb * 1.15h + half3(0.18h, 0.22h, 0.30h), half3(0.88h, 0.95h, 1.00h), 0.55h);
                    color += veilTint * (veilFres * 0.24h * lerp(0.5h, 1.0h, litBand));
                }

                // Clean Directional Studio Rim Light.
                if (_RimStrength > 0.001h)
                {
                    half rimF = pow(1.0h - ndotv, max(1.5h, _RimPower));
                    float3 rimDirWS = normalize(float3(0.58, 0.44, 0.68));
                    half rimDirMask = saturate(dot(n, rimDirWS) * 0.52h + 0.54h) * saturate((half)n.y * 0.25h + 0.80h);
                    half rimLightMask = saturate(ndotlRaw * 0.35h + 0.72h) * lerp(0.45h, 1.0h, castShadow);
                    half3 rimCol = lerp(_RimColor.rgb, albedo.rgb * 1.12h + half3(0.15h, 0.15h, 0.18h), solidMetal * 0.65h);
                    half rimScale = lerp(0.58h, 1.28h, max(smoothness, solidMetal)) * lerp(1.0h, 0.55h, skinMask) * (1.0h - tightsMask * 0.65h);
                    color += rimCol * (rimF * rimDirMask * rimLightMask * _RimStrength * rimScale);
                }

                // Optional Emissive accent (honoring global _PetEmissionOff toggle).
                if (_EmissiveIntensity > 0.001h && _PetEmissionOff < 0.5)
                {
                    if (_HasEmissionMap > 0.5h)
                        color += SAMPLE_TEXTURE2D(_EmissionMap, sampler_BaseMap, IN.uv).rgb * _EmissiveColor.rgb * _EmissiveIntensity;
                    else
                        color += _EmissiveColor.rgb * _EmissiveIntensity;
                }

                // LDR Soft Filmic Shoulder + Subtle Highlight Chroma Polish.
                color = WuFilmicShoulder(color, _FilmicShoulder);
                if (_WuWaSatLift > 0.001h)
                {
                    half cL = dot(color, half3(0.212673h, 0.715152h, 0.072175h));
                    half cQ = clamp(cL - 0.50h, 0.0h, 0.50h);
                    color = lerp(color, cL + (color - cL) * (cQ * cQ + 1.0h), _WuWaSatLift);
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
            #pragma vertex vertShadow
            #pragma fragment fragShadow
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

            ShadowVaryings vertShadow(ShadowAttributes IN)
            {
                ShadowVaryings OUT;
                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float3 normWS = TransformObjectToWorldNormal(IN.normalOS);
                #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                    float3 lightDirWS = normalize(_LightPosition - posWS);
                #else
                    float3 lightDirWS = _LightDirection;
                #endif
                OUT.positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, normWS, lightDirWS));
                #if UNITY_REVERSED_Z
                    OUT.positionCS.z = min(OUT.positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    OUT.positionCS.z = max(OUT.positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            half4 fragShadow(ShadowVaryings IN) : SV_Target
            {
                if (_Cutoff > 0.001h)
                {
                    half a = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv).a * _BaseColor.a;
                    clip(a - _Cutoff);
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
                    float distComp = clamp(camDist / 2.2, 0.45, 1.38);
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

                // Restrained BaseColor-derived HSV ink outline (harmonizes with light/white hair and dark outfits alike).
                half3 baseCol = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, TRANSFORM_TEX(IN.uv, _BaseMap)).rgb * _BaseColor.rgb;
                half3 hsv = WuRgbToHsv(baseCol);
                hsv.y = saturate(hsv.y * 1.24h + 0.06h * step(0.05h, hsv.y));
                hsv.z = clamp(hsv.z * 0.34h + 0.03h, 0.04h, 0.42h);
                half3 adaptiveInk = WuHsvToRgb(hsv);
                half isAchromaticLight = (1.0h - smoothstep(0.05h, 0.18h, hsv.y)) * smoothstep(0.45h, 0.85h, max(baseCol.r, max(baseCol.g, baseCol.b)));
                adaptiveInk = lerp(adaptiveInk, half3(0.28h, 0.30h, 0.36h), isAchromaticLight * 0.52h);
                half3 outlineRGB = lerp(_OutlineColor.rgb, adaptiveInk, saturate(_OutlineAlbedoBlend));

                // Soft grazing outer fringe AA for transparent desktop edges (0 jagged stair-steps, 0 white/black fringe).
                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half outlineNdotV = saturate(abs(dot(nWS, vWS)));
                half softEdge = smoothstep(0.0h, max(0.05h, (half)_OutlineSoftEdge), outlineNdotV);
                return half4(outlineRGB, _OutlineColor.a * softEdge);
            }
            ENDHLSL
        }
    }
}
