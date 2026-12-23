// DeskPet/AnimeToon_Snowbreak - dedicated Snowbreak (UE4.26) hybrid NPR+PBR shader (v22.14 Phase 2A).
// Unity 6000.0.8f1 / URP 17.0.3. Passes: VeilBack (SRPDefaultUnlit, two-pass translucent), ForwardLit, ShadowCaster, Outline.
// Single UnityPerMaterial CBUFFER (SRP Batcher). 7 material textures sharing 3 SAMPLERs (total <= 16).
// Minimal multi_compile (2 in ForwardLit + 1 in ShadowCaster = 3 <= 4). Zero HDR / Zero Bloom.
// Algorithm attributions (100% MIT, 0 GPL):
//   - Warm-pink skin terminator SSS, Backlight scattering, Anisotropic hair normal, Two-Pass transparent sorting: lilToon (MIT)
//   - Hosiery Fresnel skin-through / grazingSheen, Distance-compensated outline: LcL-SilkAndShade (MIT)
// Material families (_SnowbreakFamily):
//   0 = Cloth / Outfit / Gold Embroidery / Metal / Masked Lace (IDMap 4x4 MatCap + MaterialMap R=Metal G=Rough B=Emissive)
//   1 = Body Skin (256x6 Ramp_skin + warm peach SSS + Backlight + soft moisture sheen)
//   2 = Hair (256x6 Ramp + Anisotropic angel-ring + native *_hair01_highlight mask)
//   3 = Eye / Iris (bright clean sclera & iris + subtle upper-lid depth + studio catchlight)
//   4 = Face (soft half-Lambert + Ramp_skin + porcelain warm-pink SSS + ultra-fine warm-brown outline)
//   5 = Tights / Hosiery (Dual-mode White Ramp_whitesiwa02 / Black Ramp_siwa_ui + Fresnel skin-through + TightsTuner)
//   6 = Sheer Veil / Wedding Tulle / Translucent Silk (Two-Pass Front/Back sorting + clean transparent desktop Alpha)
//   7 = Subtle Shadow / Blush Overlay (hair/eye shadow & emotion decal, Zero One alpha preservation)
Shader "DeskPet/AnimeToon_Snowbreak"
{
    Properties
    {
        // ---- Material Textures (7 textures sharing 3 SAMPLERs; budget <= 7) ----
        _BaseMap ("Base Map *_d (sRGB RGBA: RGB=Albedo, A=Opacity/Cutout)", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1, 1, 1, 1)
        _NormalMap ("Normal Map *_n (Linear DX Tangent Normal)", 2D) = "bump" {}
        _IDMap ("ID Map *_a (Linear Point Clamp: R=MatCapIdx, G=Weight, B=RampRow)", 2D) = "black" {}
        _MaterialMap ("Material Map *_r (Linear: R=Metallic, G=Roughness, B=Emissive)", 2D) = "gray" {}
        _RampMap ("Ramp Map 256x6 (sRGB Clamp: skin / whitesiwa02 / siwa_ui / equip)", 2D) = "white" {}
        _MatCapMap ("MatCap 4x4 Atlas (sRGB Clamp MatCapCombineE512)", 2D) = "black" {}
        _HairHighlightMap ("Hair Highlight Mask *_hair01_highlight (Linear)", 2D) = "black" {}

        // ---- Render State ----
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src Blend", Float) = 5
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst Blend", Float) = 10
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlendAlpha ("Dst Blend Alpha", Float) = 10
        _Cutoff ("Alpha Cutoff (BLEND_Masked)", Range(0, 1)) = 0.0
        _TwoPassTrans ("Enable Two-Pass Transparent Veil Backface", Float) = 0
        _OpacityScale ("Translucent Opacity Scale", Range(0, 1.5)) = 1.0
        _VeilFresnelAlpha ("Veil Grazing Fresnel Alpha Lift", Range(0, 0.8)) = 0.26
        _ForceOpaqueAlpha ("Force Opaque Alpha", Float) = 0
        _SolidAlphaFix ("Solid Alpha Fix", Float) = 1

        // ---- Family & Feature Gates ----
        _SnowbreakFamily ("Family (0=Cloth,1=Skin,2=Hair,3=Eye,4=Face,5=Tights,6=Veil,7=Overlay)", Float) = 0
        _HasNormalMap ("Has Normal Map", Float) = 0
        _HasIDMap ("Has ID Map", Float) = 0
        _HasMaterialMap ("Has Material Map", Float) = 0
        _HasRampMap ("Has Ramp Map", Float) = 0
        _HasMatCapMap ("Has MatCap Map", Float) = 0
        _HasHairHighlightMap ("Has Hair Highlight Map", Float) = 0

        // ---- Snowbreak Native Parameters ----
        _NormalStrength ("Normal Strength (DX Y-Flipped)", Range(0, 1.5)) = 0.65
        _BaseColorScale ("UE BaseColor Scale", Range(0.5, 1.6)) = 1.0
        _SpecularScale ("UE Specular Scale", Range(0, 2.5)) = 1.0
        _RoughnessScale ("UE Roughness Scale", Range(0.2, 2.0)) = 1.0
        _MetallicAdd ("UE Metallic Add", Range(0, 1)) = 0.0
        _RampRow ("Default Ramp Row (0..5)", Range(0, 5)) = 0.0
        _RampStrength ("Ramp Blend Strength", Range(0, 1)) = 0.72
        _ShadowOffset ("Shadow NdotL Offset", Range(-0.4, 0.5)) = 0.12
        _ShadowSmooth ("Shadow Smoothness", Range(0.02, 0.5)) = 0.16
        _ShadowFloor ("Shadow Brightness Floor", Range(0.4, 1.0)) = 0.74
        _ReceiveShadowStrength ("Cast Shadow Strength", Range(0, 1)) = 0.45

        // ---- Skin Warm-Pink SSS & Backlight (lilToon MIT) ----
        _SkinSssStrength ("Skin Terminator SSS Strength", Range(0, 1)) = 0.48
        _ShadowBorderColor ("Skin Warm-Pink Border Color", Color) = (0.98, 0.54, 0.48, 1)
        _ShadowBorderRange ("Skin Border Band Width", Range(0.02, 0.45)) = 0.18
        _BacklightStrength ("Skin Backlight SSS Strength", Range(0, 0.6)) = 0.18
        _BacklightColor ("Skin Backlight Color", Color) = (1.0, 0.72, 0.66, 1)
        _SkinSheenStrength ("Skin Micro-Moisture Sheen", Range(0, 0.6)) = 0.16

        // ---- Outfit MatCap & Rim ----
        _MatCapStrength ("MatCap 4x4 Reflection Strength", Range(0, 1.5)) = 0.45
        _RimStrength ("Studio Rim Light Strength", Range(0, 1)) = 0.16
        _RimPower ("Studio Rim Power", Range(1.0, 10.0)) = 3.8
        _RimColor ("Studio Rim Color", Color) = (1.0, 0.98, 0.96, 1)

        // ---- Hair Anisotropic Angel Ring & Highlight Mask ----
        _HairUseUV1 ("Hair Highlight Use UV1", Float) = 0
        _HairHighlightStrength ("Hair Painted Highlight Strength", Range(0, 1.5)) = 0.65
        _HairAnisoStrength ("Hair Aniso Angel Ring Strength", Range(0, 1.5)) = 0.55
        _HairAnisoColor ("Hair Aniso Tint", Color) = (1.0, 0.98, 0.96, 1)

        // ---- Dual-Mode Tights + TightsTuner Live Contract (LcL-SilkAndShade MIT) ----
        _TightsMode ("Tights Mode (0=Black siwa_ui, 1=White whitesiwa02)", Float) = 0
        _TightsEnabled ("Tights Profile Enabled", Float) = 0
        _TightsTransmitStrength ("Tights Transmit Strength", Range(0, 1)) = 0.48
        _TightsTransmitPower ("Tights Transmit Power", Range(0.25, 8)) = 1.32
        _TightsTransmitColor ("Tights Transmit Color", Color) = (0.58, 0.42, 0.38, 1)
        _TightsEdgeStrength ("Tights Edge Strength", Range(0, 1)) = 0.64
        _TightsEdgePower ("Tights Edge Power", Range(0.25, 8)) = 2.75
        _TightsEdgeColor ("Tights Edge Color", Color) = (0.014, 0.016, 0.024, 1)
        _TightsSheenStrength ("Tights Grazing Sheen Strength", Range(0, 1)) = 0.14
        _TightsSheenColor ("Tights Sheen Color", Color) = (0.76, 0.80, 0.88, 1)
        _TightsSheenCenter ("Tights Sheen Center", Range(0, 1)) = 0.52
        _TightsSheenWidth ("Tights Sheen Width", Range(0.05, 1)) = 0.35
        _TightsBasePreserve ("Tights Base Preserve", Range(0, 1)) = 0.72

        // ---- Emissive & LDR Tonemap ----
        _EmissiveColor ("Emissive Color", Color) = (1, 1, 1, 1)
        _EmissiveIntensity ("Emissive Intensity (LDR Capped)", Range(0, 1.5)) = 0.0
        _FilmicShoulder ("LDR Filmic Shoulder", Range(0, 1)) = 0.80

        // ---- Distance-Compensated Outline (LcL ToonOutlineCore MIT) ----
        _OutlineWidth ("Outline Width", Range(0, 0.01)) = 0.00058
        _OutlineColor ("Outline Fallback Color", Color) = (0.22, 0.17, 0.22, 1)
        _OutlineMinPixels ("Outline Min Screen Pixels", Range(0, 3)) = 0.50
        _OutlineMaxPixels ("Outline Max Screen Pixels", Range(0.5, 4)) = 1.45
        _OutlineSoftEdge ("Outline Soft Grazing AA", Range(0.05, 1)) = 0.30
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

            half _SnowbreakFamily;
            half _HasNormalMap;
            half _HasIDMap;
            half _HasMaterialMap;
            half _HasRampMap;
            half _HasMatCapMap;
            half _HasHairHighlightMap;

            half _NormalStrength;
            half _BaseColorScale;
            half _SpecularScale;
            half _RoughnessScale;
            half _MetallicAdd;
            half _RampRow;
            half _RampStrength;
            half _ShadowOffset;
            half _ShadowSmooth;
            half _ShadowFloor;
            half _ReceiveShadowStrength;

            half _SkinSssStrength;
            half4 _ShadowBorderColor;
            half _ShadowBorderRange;
            half _BacklightStrength;
            half4 _BacklightColor;
            half _SkinSheenStrength;

            half _MatCapStrength;
            half _RimStrength;
            half _RimPower;
            half4 _RimColor;

            half _HairUseUV1;
            half _HairHighlightStrength;
            half _HairAnisoStrength;
            half4 _HairAnisoColor;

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

        // Global toggle set by DeskPet runtime (matches Endfield/WuWa convention).
        float _PetEmissionOff;

        // 7 Material Textures sharing 3 SAMPLERs (budget <= 7 material textures, total samplers <= 16).
        TEXTURE2D(_BaseMap);           SAMPLER(sampler_BaseMap);
        TEXTURE2D(_NormalMap);
        TEXTURE2D(_IDMap);             SAMPLER(sampler_IDMap);
        TEXTURE2D(_MaterialMap);
        TEXTURE2D(_RampMap);           SAMPLER(sampler_RampMap);
        TEXTURE2D(_MatCapMap);
        TEXTURE2D(_HairHighlightMap);

        half3 SbRgbToHsv(half3 c)
        {
            half4 K = half4(0.0h, -1.0h / 3.0h, 2.0h / 3.0h, -1.0h);
            half4 p = lerp(half4(c.bg, K.wz), half4(c.gb, K.xy), step(c.b, c.g));
            half4 q = lerp(half4(p.xyw, c.r), half4(c.r, p.yzx), step(p.x, c.r));
            half d = q.x - min(q.w, q.y);
            half e = 1.0e-4h;
            return half3(abs(q.z + (q.w - q.y) / (6.0h * d + e)), d / (q.x + e), q.x);
        }

        half3 SbHsvToRgb(half3 c)
        {
            half4 K = half4(1.0h, 2.0h / 3.0h, 1.0h / 3.0h, 3.0h);
            half3 p = abs(frac(c.xxx + K.xyz) * 6.0h - K.www);
            return c.z * lerp(K.xxx, saturate(p - K.xxx), c.y);
        }

        // LDR C1 filmic shoulder (strictly identity <= 0.86, 0 HDR/Bloom dependency, preserves luminous wedding whites).
        half3 SbFilmicShoulder(half3 col, half strength)
        {
            if (strength <= 0.001h) return col;
            const half knee = 0.86h;
            const half headroom = 0.14h;
            half3 over = max(col - knee, 0.0h);
            half3 rolled = min(col, knee) + (headroom * over) / (over + headroom);
            return lerp(col, rolled, strength);
        }

        // lilToon MIT (lil_common_functions.hlsl): anisotropic tangent-shifted normal for hair angel ring.
        float3 SbAnisotropyNormalWS(float3 normalWS, float3 tangentWS, float3 bitangentWS, float3 viewDirWS, float aniso)
        {
            float3 anisoDir = (aniso > 0.0) ? bitangentWS : tangentWS;
            float3 ortho = SafeNormalize(anisoDir - viewDirWS * dot(anisoDir, viewDirWS));
            return SafeNormalize(lerp(normalWS, ortho, abs(aniso)));
        }

        // Sample Snowbreak 256x6 Ramp strip by normalized NdotL u and discrete row index [0..5].
        half3 SbSampleRamp(half u, half rowIdx)
        {
            // UE4 256x6 Ramp: row 0 is at top of PNG (Unity V near 1.0), row 5 near 0.0.
            float row = clamp(floor((float)rowIdx + 0.5), 0.0, 5.0);
            float v = 1.0 - (row + 0.5) / 6.0;
            return SAMPLE_TEXTURE2D(_RampMap, sampler_RampMap, float2(saturate((float)u), v)).rgb;
        }

        // Sample Snowbreak 4x4 MatCapCombineE512 atlas using discrete region index from _IDMap.r (Point-sampled).
        half3 SbSampleMatCap4x4(float3 normalWS, half idR)
        {
            float3 nVS = TransformWorldToViewDir(normalWS, true);
            float2 mcUV = saturate(nVS.xy * 0.46 + 0.5);
            // 2px tile margin prevents neighbor sphere bleeding across 4x4 grid boundaries.
            mcUV = lerp(0.03, 0.97, mcUV);
            float idx = clamp(floor((float)idR * 15.999), 0.0, 15.0);
            float col = fmod(idx, 4.0);
            float row = floor(idx * 0.25);
            // UE4 top-down grid -> flip row for Unity bottom-up V
            float2 atlasUV = float2((col + mcUV.x) * 0.25, (3.0 - row + mcUV.y) * 0.25);
            return SAMPLE_TEXTURE2D(_MatCapMap, sampler_RampMap, atlasUV).rgb;
        }

        // GGX highlight for metallic gold embroidery & glossy leather/silk accents.
        half SbGGX(half ndoth, half ndotv, half ndotl, half rough)
        {
            half a = max(rough * rough, 0.04h);
            half a2 = a * a;
            half d = (ndoth * ndoth) * (a2 - 1.0h) + 1.0h;
            half D = a2 / max(3.14159265h * d * d, 1.0e-4h);
            half k = (a + 1.0h) * (a + 1.0h) * 0.125h;
            half gv = ndotv / max(ndotv * (1.0h - k) + k, 1.0e-4h);
            half gl = ndotl / max(ndotl * (1.0h - k) + k, 1.0e-4h);
            return min(D * gv * gl / max(4.0h * ndotv * ndotl, 0.06h), 8.0h);
        }

        void SbBuildTBN(float3 nWS, float4 tangentWS, float3 posWS, float2 uv, out float3 tWS, out float3 bWS)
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
                float inv = rsqrt(max(dot(t, t), dot(b, b)) + 1e-6);
                tWS = SafeNormalize(t * inv);
                bWS = SafeNormalize(b * inv);
            }
        }
        ENDHLSL

        // ============================================================================================
        // PASS 0: VeilBack (Two-Pass Transparent Backface Sorting, lilToon ltsl_twotrans MIT)
        // Disabled by default on opaque/masked materials via MaterialBinder.SetShaderPassEnabled
        // ("SRPDefaultUnlit", enableVeilBack) -> 0 extra draw calls on non-veil slots!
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

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct VeilAttributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
            };

            struct VeilVaryings
            {
                float4 positionHCS : SV_POSITION;
                float3 normalWS    : TEXCOORD0;
                float3 positionWS  : TEXCOORD1;
                float2 uv          : TEXCOORD2;
            };

            VeilVaryings vertVeilBack(VeilAttributes IN)
            {
                VeilVaryings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            half4 fragVeilBack(VeilVaryings IN) : SV_Target
            {
                if (_TwoPassTrans < 0.5h) clip(-1.0);
                half4 baseTex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv);
                half alpha = saturate(baseTex.a * _BaseColor.a * _OpacityScale);
                if (alpha < 0.008h) clip(-1.0);

                // Flip normal for interior veil surface so backface silk catches soft translucent light.
                float3 n = -SafeNormalize(IN.normalWS);
                float3 v = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                Light mainLight = GetMainLight();
                float3 l = SafeNormalize(mainLight.direction);
                half ndotl = saturate(dot(n, l) * 0.5h + 0.5h);
                half ndotv = saturate(abs(dot(n, v)));
                half fres = pow(1.0h - ndotv, 2.4h);

                half3 albedo = baseTex.rgb * _BaseColor.rgb * _BaseColorScale;
                half3 litCol = albedo * lerp(half3(0.84h, 0.85h, 0.90h), half3(1.04h, 1.03h, 1.02h), ndotl);
                litCol += half3(0.95h, 0.96h, 1.00h) * (fres * 0.14h);
                litCol = SbFilmicShoulder(litCol, _FilmicShoulder);

                half outAlpha = saturate(alpha + fres * _VeilFresnelAlpha * 0.75h * (1.0h - alpha) * smoothstep(0.02h, 0.14h, alpha));
                return half4(litCol, outAlpha);
            }
            ENDHLSL
        }

        // ============================================================================================
        // PASS 1: ForwardLit (UniversalForward)
        // ============================================================================================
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
                float2 uv1         : TEXCOORD4;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.positionWS = TransformObjectToWorld(IN.positionOS.xyz);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                float tLen = length(IN.tangentOS.xyz);
                float3 tanWS = (tLen > 1e-4) ? TransformObjectToWorldDir(IN.tangentOS.xyz) : float3(0.0, 0.0, 0.0);
                float tanSign = (IN.tangentOS.w < 0.0) ? -1.0 : 1.0;
                OUT.tangentWS = float4(tanWS, (tLen > 1e-4) ? (tanSign * GetOddNegativeScale()) : 0.0);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                OUT.uv1 = IN.uv1;
                return OUT;
            }

            half4 frag(Varyings IN, bool isFrontFace : SV_IsFrontFace) : SV_Target
            {
                int fam = (int)round(_SnowbreakFamily);

                half4 baseTex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv);
                half4 baseCol = baseTex * _BaseColor;

                // Family 7: Warm peach-pink purified shadow / blush overlay (eliminates dark forehead/eyelid smudges).
                if (fam == 7)
                {
                    half ovA = saturate(baseCol.a * 0.42h);
                    if (ovA < 0.005h) clip(-1.0);
                    half3 softShadowCol = lerp(baseCol.rgb, half3(0.88h, 0.72h, 0.73h), 0.72h);
                    return half4(softShadowCol, ovA);
                }

                // Alpha cutout for BLEND_Masked lace / embroidery hems.
                if (_Cutoff > 0.001h)
                {
                    clip(baseCol.a - _Cutoff);
                }

                half outAlpha = baseCol.a;
                if (fam == 6)
                {
                    outAlpha = saturate(baseCol.a * _OpacityScale);
                    if (outAlpha < 0.008h) clip(-1.0);
                }
                else if (_SolidAlphaFix > 0.5h || _ForceOpaqueAlpha > 0.5h || _ZWrite > 0.5h)
                {
                    outAlpha = 1.0h;
                }

                // World-space TBN + UE4 DirectX NormalMap unpacking (explicit G/Y flip: DX -> OpenGL).
                float3 geomN = SafeNormalize(IN.normalWS);
                if (!isFrontFace) geomN = -geomN;
                float3 tWS, bWS;
                SbBuildTBN(geomN, IN.tangentWS, IN.positionWS, IN.uv, tWS, bWS);

                float3 n = geomN;
                if (_HasNormalMap > 0.5h && _NormalStrength > 0.001h && fam != 3 && fam != 4)
                {
                    half4 nTex = SAMPLE_TEXTURE2D(_NormalMap, sampler_BaseMap, IN.uv);
                    float3 nTS;
                    nTS.xy = nTex.xy * 2.0 - 1.0;
                    nTS.y = -nTS.y; // Explicit DirectX -> OpenGL green channel flip for Snowbreak UE4 *_n!
                    nTS.xy *= (float)_NormalStrength;
                    nTS.z = sqrt(saturate(1.0 - dot(nTS.xy, nTS.xy)));
                    n = SafeNormalize(tWS * nTS.x + bWS * nTS.y + geomN * nTS.z);
                }

                float3 v = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);
                float3 l = SafeNormalize(mainLight.direction);
                // Clean studio warm-white light clamped to LDR so white gowns stay pure & skin never turns grey.
                half3 lightCol = min(mainLight.color.rgb, half3(1.12h, 1.10h, 1.08h));
                half lightLum = dot(lightCol, half3(0.299h, 0.587h, 0.114h));
                lightCol = lerp(half3(1.02h, 0.99h, 0.97h), lightCol, step(0.05h, lightLum));
                half castShadow = lerp(1.0h, (half)mainLight.shadowAttenuation, _ReceiveShadowStrength);

                float3 h = SafeNormalize(l + v);
                half ndotlRaw = (half)dot(n, l);
                half ndotv = saturate((half)dot(n, v));
                half ndoth = saturate((half)dot(n, h));
                half halfLamb = ndotlRaw * 0.5h + 0.5h;

                // Sample native Snowbreak auxiliary maps (Point-sampled _IDMap prevents MatCap tile index bleed!).
                half4 idMap = (_HasIDMap > 0.5h) ? SAMPLE_TEXTURE2D(_IDMap, sampler_IDMap, IN.uv) : half4(0.0h, 0.5h, 0.0h, 1.0h);
                half4 matMap = (_HasMaterialMap > 0.5h) ? SAMPLE_TEXTURE2D(_MaterialMap, sampler_BaseMap, IN.uv) : half4(0.0h, 0.55h, 0.0h, 1.0h);

                half metallic = saturate(matMap.r + _MetallicAdd);
                half roughness = saturate(matMap.g * _RoughnessScale);
                half emissiveMask = matMap.b;

                half3 albedo = baseCol.rgb * _BaseColorScale;

                // ---- Family 3: Eye / Iris (bright, lively, crisp corneal specular) ----
                if (fam == 3)
                {
                    half upperShade = lerp(0.90h, 1.04h, saturate((half)geomN.y * 0.5h + 0.55h));
                    half3 eyeCol = albedo * upperShade * lerp(half3(0.95h, 0.94h, 0.98h), lightCol, 0.35h);
                    half catchlight = pow(ndoth, 96.0h) * 0.28h;
                    eyeCol += half3(1.0h, 0.99h, 0.98h) * catchlight;
                    return half4(SbFilmicShoulder(eyeCol, _FilmicShoulder), outAlpha);
                }

                // ---- Compute Toon Diffuse & Ramp ----
                half shadowTerm = smoothstep(0.5h - _ShadowOffset - _ShadowSmooth, 0.5h - _ShadowOffset + _ShadowSmooth, halfLamb);
                if (fam == 4)
                {
                    // Phase 2A-R2: View-softened face normal eliminates 3D nose/eye-socket/chin dirty shadow blocks;
                    // suppress real-time bangs cast shadow (0.03) so forehead & eyelids stay porcelain-clean.
                    float3 faceN = SafeNormalize(lerp(geomN, v, 0.65));
                    half faceLamb = saturate((half)dot(faceN, l) * 0.40h + 0.64h);
                    shadowTerm = smoothstep(0.20h, 0.66h, faceLamb);
                    castShadow = lerp(1.0h, castShadow, 0.03h);
                }
                half litFactor = saturate(shadowTerm * lerp((fam == 4) ? 0.85h : 0.55h, 1.0h, castShadow));

                // Ramp row selection: Skin/Face uses Row 0 (warm peach-pink); Outfit/Tights uses _RampRow or IDMap.B hint.
                half rampRow = _RampRow;
                if (fam == 0 && _HasIDMap > 0.5h)
                {
                    // IDMap.B encodes sub-region ramp band (e.g. 175/255 = ~0.68 -> row 0..1 on Ramp_equip)
                    rampRow = (idMap.b > 0.92h) ? 1.0h : _RampRow;
                }
                // Phase 2A-R2: Keep face (fam==4) in Ramp_skin's clean warm-pink highlight zone [0.48, 1.0] with gentle weight;
                // fam==0/2/5/6 remain 100% untouched.
                half rampU = (fam == 4) ? lerp(0.48h, 1.0h, litFactor) : ((fam == 1) ? lerp(0.36h, 1.0h, litFactor) : litFactor);
                half effRampStr = (fam == 4) ? min(_RampStrength, 0.26h) : ((fam == 1) ? min(_RampStrength, 0.50h) : _RampStrength);
                half3 rampCol = (_HasRampMap > 0.5h) ? SbSampleRamp(rampU, rampRow) : lerp(half3(_ShadowFloor, _ShadowFloor, _ShadowFloor), half3(1.0h, 1.0h, 1.0h), litFactor);
                // Keep shadow floor airy (studio warm-white fill) so shadows never collapse into grey mud.
                half3 warmShadowFloor = (fam == 4) ? half3(0.92h, 0.85h, 0.86h)
                                      : ((fam == 1) ? half3(0.86h, 0.78h, 0.79h)
                                                    : half3(_ShadowFloor, _ShadowFloor, _ShadowFloor + 0.03h));
                half3 shadeFactor = max(lerp(lerp(warmShadowFloor, half3(1.0h, 1.0h, 1.0h), litFactor), rampCol, effRampStr), warmShadowFloor * ((fam == 4 || fam == 1) ? 0.98h : 0.92h));

                // Studio ambient bounce (warm top + subtle cool fill)
                half3 studioFill = lerp(half3(0.94h, 0.92h, 0.96h), half3(1.03h, 1.01h, 1.00h), saturate((half)n.y * 0.5h + 0.5h));
                half3 color = albedo * shadeFactor * lerp(studioFill, lightCol * 1.04h, 0.42h);

                // ---- Family 1 & 4: Skin / Face Milky-Warm-Pink Studio Exposure + SSS (lilToon MIT) ----
                if (fam == 1 || fam == 4)
                {
                    if (fam == 4)
                    {
                        // Phase 2A-R2: Align with UE4 lobby exposure (~1.25x lift + subtle anti-yellow/brown purification)
                        // so face stays luminous milky warm-pink and harmonizes seamlessly with white wedding veils.
                        color *= half3(1.22h, 1.29h, 1.32h);
                        color += albedo * half3(0.045h, 0.055h, 0.062h);
                        // Gentle translucent edge sheen prevents luminance step against pure white veils.
                        half faceEdge = pow(1.0h - saturate((half)dot(geomN, v)), 2.2h);
                        color += half3(1.00h, 0.96h, 0.97h) * (faceEdge * 0.065h);
                    }
                    else
                    {
                        // Body skin (~1.18x lift) matched in temperature & luminance to face at neck/chest seam.
                        color *= half3(1.15h, 1.20h, 1.22h);
                        color += albedo * half3(0.030h, 0.036h, 0.042h);
                    }

                    // Terminator warm-pink SSS band (lilToon _ShadowBorderRange / _ShadowBorderColor)
                    half sssBand = smoothstep(0.0h, max(0.05h, _ShadowBorderRange), litFactor)
                                 * (1.0h - smoothstep(max(0.05h, _ShadowBorderRange), min(0.98h, _ShadowBorderRange * 3.0h), litFactor));
                    half sssScale = (fam == 4) ? 0.24h : 0.34h;
                    color += albedo * _ShadowBorderColor.rgb * (sssBand * _SkinSssStrength * sssScale);

                    // Soft view-directed Backlight SSS (lilToon lilBacklight MIT)
                    half backFactor = pow(saturate(-ndotlRaw * 0.5h + 0.5h), 1.8h);
                    half backRim = pow(1.0h - ndotv, 2.6h) * backFactor;
                    color += _BacklightColor.rgb * albedo * (backRim * _BacklightStrength * ((fam == 4) ? 0.75h : 1.0h));

                    // Gentle low-frequency micro-moisture sheen on collarbone / thighs (body skin only)
                    if (fam == 1 && _SkinSheenStrength > 0.001h)
                    {
                        half skinRough = (_HasMaterialMap > 0.5h) ? lerp(0.32h, 0.68h, matMap.g) : 0.54h;
                        half skinSpec = pow(ndoth, lerp(28.0h, 8.0h, skinRough)) * (0.35h + 0.65h * litFactor);
                        color += half3(1.0h, 0.94h, 0.91h) * (skinSpec * _SkinSheenStrength);
                    }
                }

                // ---- Family 2: Hair Anisotropic Angel-Ring + Native *_hair01_highlight ----
                if (fam == 2)
                {
                    float3 anisoN = SbAnisotropyNormalWS(n, tWS, bWS, v, 0.62);
                    half anisoDot = saturate((half)dot(anisoN, h));
                    half ring1 = pow(anisoDot, 42.0h) * 0.65h;
                    half ring2 = pow(anisoDot, 12.0h) * 0.25h;
                    half anisoSpec = (ring1 + ring2) * (0.45h + 0.55h * litFactor) * _HairAnisoStrength;

                    half paintedHl = 0.0h;
                    if (_HasHairHighlightMap > 0.5h && _HairHighlightStrength > 0.001h)
                    {
                        float2 hlUV = (_HairUseUV1 > 0.5h) ? IN.uv1 : IN.uv;
                        float3 vVS = TransformWorldToViewDir(v, true);
                        hlUV.y = frac(hlUV.y + clamp(vVS.y * 0.06, -0.08, 0.08));
                        half mask = SAMPLE_TEXTURE2D(_HairHighlightMap, sampler_BaseMap, hlUV).r;
                        paintedHl = mask * (0.55h + 0.45h * litFactor) * _HairHighlightStrength;
                    }
                    half3 hairSpecTint = lerp(_HairAnisoColor.rgb, saturate(albedo * 1.35h + half3(0.25h, 0.25h, 0.28h)), 0.45h);
                    color += hairSpecTint * (anisoSpec * 0.32h + paintedHl * 0.36h);
                }

                // ---- Family 0: Cloth / Gold Embroidery / Metal (IDMap 4x4 MatCap + MaterialMap PBR) ----
                if (fam == 0)
                {
                    // GGX specular weighted by metallic & inverse roughness
                    half ggx = SbGGX(ndoth, ndotv, saturate(ndotlRaw), max(roughness, 0.16h));
                    half3 specTint = lerp(half3(0.95h, 0.96h, 1.0h), saturate(albedo * 1.45h + half3(0.18h, 0.14h, 0.06h)), metallic);
                    half specEnergy = lerp(0.08h, 0.58h, metallic) * (1.0h - roughness * 0.65h) * _SpecularScale;
                    color += specTint * (ggx * specEnergy * (0.35h + 0.65h * litFactor));

                    // Native 4x4 MatCapCombineE512 indexed by Point-sampled IDMap.R, weighted by IDMap.G
                    if (_HasMatCapMap > 0.5h && _MatCapStrength > 0.001h)
                    {
                        half3 mc = SbSampleMatCap4x4(n, idMap.r);
                        half mcWeight = lerp(0.35h, 1.0h, idMap.g) * lerp(0.32h, 1.0h, metallic) * _MatCapStrength;
                        color += mc * specTint * (mcWeight * (0.45h + 0.55h * litFactor) * 0.55h);
                    }

                    // Soft silk/velvet fabric sheen on non-metal clothing
                    half fabricSheen = pow(1.0h - ndotv, 3.0h) * (1.0h - metallic) * (1.0h - roughness * 0.5h);
                    color += lerp(albedo, half3(1.0h, 0.99h, 0.98h), 0.5h) * (fabricSheen * 0.12h);
                }

                // ---- Family 5: Dual-Mode Tights (White whitesiwa02 & Black siwa_ui + LcL ShadeHosiery MIT + TightsTuner) ----
                if (fam == 5)
                {
                    // Base native ramp (Ramp_whitesiwa02 or Ramp_siwa_ui) already drives toon shadow tint;
                    // now apply Fresnel skin-through transmission + grazing sheen (LcL-SilkAndShade MIT + TightsTuner).
                    half tEnabled = max(_TightsEnabled, 1.0h);
                    half tTransmit = pow(ndotv, max(0.25h, _TightsTransmitPower)) * _TightsTransmitStrength;
                    half tEdge = pow(1.0h - ndotv, max(0.25h, _TightsEdgePower)) * _TightsEdgeStrength;
                    // LcL-SilkAndShade MIT grazingSheen: soft silky sheen peaking at mid-grazing angles
                    half grazingSheen = pow(saturate(1.0h - ndotv), 2.2h) * smoothstep(0.0h, 0.27h, ndotv);
                    half midBand = exp(-pow((ndotv - _TightsSheenCenter) / max(0.06h, _TightsSheenWidth), 2.0h));

                    // Modulate roughness from native MaterialMap.G (shinier where _r.G is lower)
                    half silkGloss = (_HasMaterialMap > 0.5h) ? saturate(1.15h - matMap.g * 0.85h) : 0.65h;
                    half3 litScale = shadeFactor * lerp(studioFill, lightCol * 1.04h, 0.42h);

                    half3 tightsCol = color;
                    if (_TightsMode > 0.5h)
                    {
                        // White Tights (Ramp_whitesiwa02): warm peach-pink flesh glow at center NdotV, pearl-white edges!
                        half3 fleshUnder = lerp(albedo, albedo * _TightsTransmitColor.rgb * 1.06h + _TightsTransmitColor.rgb * 0.16h, 0.65h);
                        tightsCol = lerp(albedo, fleshUnder, saturate(tTransmit * 0.78h));
                        tightsCol = lerp(tightsCol, lerp(albedo, _TightsEdgeColor.rgb, 0.65h), saturate(tEdge * 0.72h));
                        tightsCol *= litScale;
                        // Pearlescent white-silk grazing highlight
                        tightsCol += _TightsSheenColor.rgb * ((grazingSheen * 0.65h + midBand * 0.55h) * _TightsSheenStrength * silkGloss * (0.55h + 0.45h * litFactor));
                    }
                    else
                    {
                        // Black Tights (Ramp_siwa_ui): porcelain flesh transmission at center, deep velvety charcoal edge!
                        half3 baseDark = lerp(albedo * 0.62h, albedo, _TightsBasePreserve);
                        half3 fleshTrans = _TightsTransmitColor.rgb * (0.72h + 0.35h * albedo);
                        tightsCol = lerp(baseDark, fleshTrans, saturate(tTransmit));
                        tightsCol = lerp(tightsCol, _TightsEdgeColor.rgb, saturate(tEdge));
                        tightsCol *= litScale;
                        // Fine nylon satin sheen + subtle MatCap micro-shine
                        tightsCol += _TightsSheenColor.rgb * ((grazingSheen * 0.70h + midBand * 0.65h) * _TightsSheenStrength * silkGloss * (0.48h + 0.52h * litFactor));
                    }
                    color = lerp(color, tightsCol, tEnabled);
                }

                // ---- Family 6: Sheer Wedding Veil / Tulle / Translucent Red Silk (Front Pass) ----
                if (fam == 6)
                {
                    half fres = pow(1.0h - ndotv, 2.3h);
                    // Clean translucent silk rim brightening (zero dark halo on white wedding tulle)
                    color = lerp(color, albedo * 1.06h, 0.25h);
                    color += lerp(half3(0.96h, 0.97h, 1.00h), albedo * 1.25h, 0.35h) * (fres * 0.22h);
                    if (_HasMatCapMap > 0.5h && _MatCapStrength > 0.001h)
                    {
                        half3 mc = SbSampleMatCap4x4(n, idMap.r);
                        color += mc * (0.18h * _MatCapStrength);
                    }
                    outAlpha = saturate(outAlpha + fres * _VeilFresnelAlpha * (1.0h - outAlpha) * smoothstep(0.02h, 0.14h, outAlpha));
                }

                // ---- Studio Rim Light (subtle, clean separation from desktop) ----
                if (_RimStrength > 0.001h && fam != 4 && fam != 6)
                {
                    half rimF = pow(1.0h - ndotv, max(1.5h, _RimPower));
                    half rimUp = saturate((half)n.y * 0.35h + 0.72h);
                    half rimMask = (fam == 1) ? 0.55h : (fam == 5 ? 0.45h : 1.0h);
                    color += _RimColor.rgb * (rimF * rimUp * _RimStrength * rimMask * (0.45h + 0.55h * litFactor));
                }

                // ---- Soft LDR Emissive Accents (MaterialMap.B, 0 HDR/Bloom) ----
                if (_EmissiveIntensity > 0.001h && _PetEmissionOff < 0.5)
                {
                    half eMask = (_HasMaterialMap > 0.5h) ? emissiveMask : 1.0h;
                    color += albedo * _EmissiveColor.rgb * (eMask * _EmissiveIntensity);
                }

                color = SbFilmicShoulder(color, _FilmicShoulder);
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
        // PASS 3: Outline (Distance-Compensated Delicate Ink, LcL ToonOutlineCore MIT)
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
                    // Distance-compensated clamping (keeps close-up face outlines razor-delicate!)
                    float distComp = clamp(camDist / 2.0, 0.40, 1.25);
                    bool isFaceOutline = (_SnowbreakFamily > 3.5h && _SnowbreakFamily < 4.5h);
                    float minPx = isFaceOutline ? 0.25 : (float)_OutlineMinPixels;
                    float maxPx = isFaceOutline ? 0.72 : max(minPx, (float)_OutlineMaxPixels);
                    float targetPx = clamp(max(pxLen * distComp, minPx), minPx, maxPx);
                    float2 dirPx = (pxLen > 1e-4) ? (deltaPx / pxLen) : float2(0.0, 1.0);
                    float2 expandPx = (targetPx - pxLen) * dirPx;
                    OUT.positionHCS.xy += expandPx * (2.0 * OUT.positionHCS.w / max(_ScaledScreenParams.xy, float2(1.0, 1.0)));
                    // Slightly deeper Z bias on face prevents dark outline dots in inner nose/eye/lip creases.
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

                // Adaptive HSV ink outline: white gowns -> delicate cool lavender-grey; skin/face -> soft warm rose-brown.
                half3 baseRgb = baseSample.rgb * _BaseColor.rgb;
                half3 hsv = SbRgbToHsv(baseRgb);
                hsv.y = saturate(hsv.y * 1.22h + 0.06h * step(0.05h, hsv.y));
                hsv.z = clamp(hsv.z * 0.36h + 0.04h, 0.05h, 0.44h);
                half3 adaptiveInk = SbHsvToRgb(hsv);
                half isWhiteCloth = (1.0h - smoothstep(0.06h, 0.22h, hsv.y)) * smoothstep(0.55h, 0.88h, max(baseRgb.r, max(baseRgb.g, baseRgb.b)));
                adaptiveInk = lerp(adaptiveInk, half3(0.46h, 0.45h, 0.54h), isWhiteCloth * 0.65h);

                bool isFaceOutline = (_SnowbreakFamily > 3.5h && _SnowbreakFamily < 4.5h);
                half blendAmt = isFaceOutline ? 0.25h : saturate(_OutlineAlbedoBlend);
                half3 outlineRGB = isFaceOutline
                    ? lerp(half3(0.58h, 0.42h, 0.41h), saturate(adaptiveInk * 1.45h + half3(0.18h, 0.12h, 0.12h)), blendAmt)
                    : lerp(_OutlineColor.rgb, adaptiveInk, blendAmt);

                float3 nWS = SafeNormalize(IN.normalWS);
                float3 vWS = SafeNormalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                half softEdge = smoothstep(0.0h, max(0.05h, (half)_OutlineSoftEdge), saturate(abs(dot(nWS, vWS))));
                half outA = _OutlineColor.a * softEdge * (isFaceOutline ? 0.72h : 1.0h);
                return half4(outlineRGB, outA);
            }
            ENDHLSL
        }
    }
}
