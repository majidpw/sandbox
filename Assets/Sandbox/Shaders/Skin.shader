// Mobile skin shader for converted characters (Built-in render pipeline, Quest).
// Replaces glTF/PbrMetallicRoughness on body skin materials at load time (SkinShading.cs). Property
// names match glTFast's so skin-tone tinting and textures carry over unchanged.
//  - Wrapped diffuse with a red-shifted terminator: cheap approximation of light scattering in skin
//    (no hard plastic falloff at the shadow line).
//  - Normalized Blinn-Phong specular from roughness with Fresnel: thin oily highlight, not a sheen.
//  - Soft rim (velvet) term for the fine-hair/back-scatter look at grazing angles.
//  - Receives and casts shadows (fullforwardshadows + addshadow); works with the hand-held spot lights.
//  - Soft touch: up to 8 contact points (SkinTouch.cs) dent the skin around fingertips in the vertex
//    stage and let it spring back with a damped wobble; normals tilt with the dent so it is lit.
Shader "QuestSandbox/Skin" {
    Properties {
        baseColorFactor ("Base color", Color) = (1,1,1,1)
        baseColorTexture ("Base color texture", 2D) = "white" {}
        normalTexture ("Normal map", 2D) = "bump" {}
        normalTexture_scale ("Normal strength", Float) = 1
        roughnessFactor ("Roughness", Range(0.2,1)) = 0.55
        _ScatterColor ("Scatter color", Color) = (0.85,0.28,0.18,1)
        _Wrap ("Wrap (scatter width)", Range(0,1)) = 0.45
        _SpecularStrength ("Specular strength", Range(0,1)) = 0.28
        _Rim ("Rim (velvet)", Range(0,1)) = 0.12
    }
    SubShader {
        Tags { "RenderType"="Opaque" "Queue"="Geometry" }
        LOD 300
        CGPROGRAM
        #pragma surface surf Skin vertex:vert fullforwardshadows addshadow exclude_path:deferred exclude_path:prepass nolightmap nodynlightmap nodirlightmap nometa nofog
        #pragma target 3.0

        sampler2D baseColorTexture;
        sampler2D normalTexture;
        fixed4 baseColorFactor;
        half normalTexture_scale;
        half roughnessFactor;
        fixed4 _ScatterColor;
        half _Wrap;
        half _SpecularStrength;
        half _Rim;

        float4 _TouchPoints[8];   // xyz world position of the fingertip, w its radius
        float4 _TouchParams[8];   // x pressing (0/1), y spread radius, z spring-back offset (m)
        float _TouchCount;

        void vert(inout appdata_full v) {
            if (_TouchCount < 0.5) return;
            float3 wp = mul(unity_ObjectToWorld, v.vertex).xyz;
            float3 wn = normalize(mul((float3x3)unity_ObjectToWorld, v.normal));
            float3 disp = 0;
            float3 tilt = 0;
            [loop] for (int i = 0; i < 8; i++) {
                if (i >= _TouchCount) break;
                float4 tp = _TouchPoints[i];
                float4 pa = _TouchParams[i];
                float3 toTip = tp.xyz - wp;
                float h = dot(toTip, wn);                       // fingertip height above this bit of skin
                float3 lat = -(toTip - h * wn);                 // from the point under the tip to this vertex
                float lateral = length(lat);
                float fall = 1.0 - smoothstep(0.0, pa.y, lateral);
                fall *= step(-0.04, h) * step(h, 0.04);         // only the skin surface facing the finger
                float press = pa.x * min(max(0.0, tp.w - h), 0.012);
                float depth = (press + pa.z) * fall;
                disp -= wn * depth;
                tilt -= (lat / max(lateral, 1e-4)) * (depth / pa.y) * 2.0;   // dent walls face its centre
            }
            wp += disp;
            v.vertex.xyz = mul(unity_WorldToObject, float4(wp, 1.0)).xyz;
            v.normal = normalize(mul((float3x3)unity_WorldToObject, normalize(wn + tilt)));
        }

        struct Input {
            float2 uv_baseColorTexture;
        };

        struct SurfaceOutputSkin {
            fixed3 Albedo;
            fixed3 Normal;
            fixed3 Emission;
            half Specular;
            fixed Gloss;
            fixed Alpha;
        };

        half4 LightingSkin(SurfaceOutputSkin s, half3 lightDir, half3 viewDir, half atten) {
            half3 n = normalize(s.Normal);
            half ndl = dot(n, lightDir);
            half lit = saturate(ndl);
            half wrapped = saturate((ndl + _Wrap) / (1.0h + _Wrap));
            // Light that "bleeds" past the terminator is tinted by the scatter colour.
            half3 scatter = _ScatterColor.rgb * saturate(wrapped - lit);
            half3 diffuse = s.Albedo * (lit + scatter);

            half3 h = normalize(lightDir + viewDir);
            half ndh = saturate(dot(n, h));
            half ndv = saturate(dot(n, viewDir));
            half rough = max(s.Specular, 0.2h);
            half power = exp2(10.0h * (1.0h - rough) + 1.0h);
            half fresnel = 0.028h + 0.972h * pow(1.0h - saturate(dot(h, viewDir)), 5.0h);
            half spec = _SpecularStrength * fresnel * pow(ndh, power) * (power + 8.0h) * 0.0398h * lit;

            half rim = _Rim * pow(1.0h - ndv, 3.0h) * wrapped;

            half4 c;
            c.rgb = (diffuse + spec + rim * s.Albedo) * _LightColor0.rgb * atten;
            c.a = s.Alpha;
            return c;
        }

        void surf(Input IN, inout SurfaceOutputSkin o) {
            fixed4 c = tex2D(baseColorTexture, IN.uv_baseColorTexture) * baseColorFactor;
            o.Albedo = c.rgb;
            o.Alpha = 1;
            half3 nrm = UnpackNormal(tex2D(normalTexture, IN.uv_baseColorTexture));
            nrm.xy *= normalTexture_scale;
            o.Normal = normalize(nrm);
            o.Specular = roughnessFactor;
            o.Gloss = 1;
        }
        ENDCG
    }
    Fallback Off
}
