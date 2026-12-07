// Experimental reconstruction, not the original shader. It is not enabled by default.
// The extracted dummy declared these properties but returned opaque white unconditionally.
Shader "BodycamPrototype/Physical Scope Glass" {
    Properties {
        _OpticTex ("Magnified scene", 2D) = "black" {}
        _OpticActive ("Live image while aiming", Float) = 0
        _ReticleMode ("2 crosshair / 3 dot", Float) = 2
        _Brightness ("Reticle luminance", Float) = 3.5
        _ReticleTex ("Native reticle RGBA", 2D) = "black" {}
        _UseReticleTexture ("Native reticle", Float) = 0
        _ReticleScale ("Reticle scale", Float) = 1
        _ReticleDark ("Unilluminated marks", Float) = 0
    }
    SubShader {
        Tags { "RenderType" = "Opaque" }
        LOD 200
        Pass {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4x4 unity_ObjectToWorld;
            float4x4 unity_MatrixVP;
            Texture2D<float4> _OpticTex;
            SamplerState sampler_OpticTex;
            Texture2D<float4> _ReticleTex;
            SamplerState sampler_ReticleTex;
            float _OpticActive, _ReticleMode, _Brightness, _UseReticleTexture;
            float _ReticleScale, _ReticleDark;
            struct Vertex_Stage_Input {
                float4 pos : POSITION;
                float2 uv : TEXCOORD0;
            };
            struct Vertex_Stage_Output {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };
            Vertex_Stage_Output vert(Vertex_Stage_Input input) {
                Vertex_Stage_Output output;
                output.pos = mul(unity_MatrixVP, mul(unity_ObjectToWorld, input.pos));
                output.uv = input.uv;
                return output;
            }
            float4 frag(Vertex_Stage_Output input) : SV_TARGET {
                // The original UV mapping and reticle behaviour were not recovered. This is
                // intentionally conservative and must be checked on the actual lens mesh.
                float2 uv = input.uv;
                float3 scene = _OpticTex.Sample(sampler_OpticTex, uv).rgb;
                float2 p = (uv - 0.5) * max(_ReticleScale, 0.01);
                float crosshair = max((1.0 - step(0.002, abs(p.x))) * (1.0 - step(0.16, abs(p.y))),
                                      (1.0 - step(0.002, abs(p.y))) * (1.0 - step(0.16, abs(p.x))));
                float dotMark = 1.0 - step(0.008, length(p));
                float mark = _ReticleMode >= 2.5 ? dotMark : crosshair;
                float4 nativeReticle = _ReticleTex.Sample(sampler_ReticleTex, p + 0.5);
                float3 markColor = (_ReticleDark > 0.5) ? float3(0, 0, 0) : float3(1, 0.1, 0.05) * _Brightness;
                if (_UseReticleTexture > 0.5) {
                    scene = lerp(scene, nativeReticle.rgb * _Brightness, nativeReticle.a);
                } else {
                    scene = lerp(scene, markColor, mark);
                }
                return float4(lerp(float3(0.02, 0.02, 0.02), scene, saturate(_OpticActive)), 1.0);
            }
            ENDHLSL
        }
    }
}
