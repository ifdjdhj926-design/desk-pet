Shader "DeskPet/AnimeToon_UE"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (1,1,1,1)
        _MaskMap ("Mask / LightMap", 2D) = "white" {}
        _ShadowColor ("Shadow Color", Color) = (0.76, 0.72, 0.78, 1)
        _ShadowThreshold ("Shadow Threshold", Range(0, 1)) = 0.48
        _ShadowSmooth ("Shadow Smoothness", Range(0.001, 0.2)) = 0.04
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.0
        _OutlineWidth ("Outline Width", Range(0, 0.01)) = 0.002
        _OutlineColor ("Outline Color", Color) = (0.18, 0.14, 0.16, 1)
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
        [Enum(Off,0,On,1)] _ZWrite ("ZWrite", Float) = 1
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
            float _OutlineWidth;
            half4 _OutlineColor;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode"="UniversalForward" }
            Cull [_Cull]
            ZWrite [_ZWrite]
            // 透明桌宠窗口必须分离 Alpha 混合（修复 D5）：
            // RGB 走常规 SrcAlpha/OneMinusSrcAlpha；Alpha 走 One/OneMinusSrcAlpha，
            // 避免半透明刘海/睫毛叠加在不透明脸部时把目标 Alpha 拉低导致桌面背景透出。
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ USE_CLOTH_DELTA

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;
                uint vertexID     : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float3 normalWS    : TEXCOORD0;
                float2 uv          : TEXCOORD1;
            };

            TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 posOS = ApplyClothDelta(IN.vertexID, IN.positionOS.xyz);
                OUT.positionHCS = TransformObjectToHClip(posOS);
                OUT.normalWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _BaseMap);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv) * _BaseColor;
                clip(albedo.a - _Cutoff);

                Light mainLight = GetMainLight();
                float ndotl = dot(normalize(IN.normalWS), normalize(mainLight.direction)) * 0.5 + 0.5;
                half ramp = smoothstep(_ShadowThreshold - _ShadowSmooth, _ShadowThreshold + _ShadowSmooth, ndotl);
                half3 color = albedo.rgb * lerp(_ShadowColor.rgb, half3(1, 1, 1), ramp);
                return half4(color, albedo.a);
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
                uint vertexID     : SV_VertexID;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
            };

            Varyings vertOutline(Attributes IN)
            {
                Varyings OUT;
                float3 posOS = ApplyClothDelta(IN.vertexID, IN.positionOS.xyz);
                posOS += normalize(IN.normalOS) * _OutlineWidth;
                OUT.positionHCS = TransformObjectToHClip(posOS);
                return OUT;
            }

            half4 fragOutline(Varyings IN) : SV_Target
            {
                return _OutlineColor;
            }
            ENDHLSL
        }
    }
}
