// Mobile skin shader for converted characters (Built-in render pipeline, Quest).
// Replaces glTF/PbrMetallicRoughness on body skin materials at load time (SkinShading.cs). Property
// names match glTFast's so skin-tone tinting and textures carry over unchanged.
//  - Wrapped diffuse with a red-shifted terminator: cheap approximation of light scattering in skin
//    (no hard plastic falloff at the shadow line).
//  - Normalized Blinn-Phong specular from roughness with Fresnel: thin oily highlight, not a sheen.
//  - Soft rim (velvet) term for the fine-hair/back-scatter look at grazing angles.
//  - Receives and casts shadows (fullforwardshadows + addshadow); works with the hand-held spot lights.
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
        #pragma surface surf Skin fullforwardshadows addshadow exclude_path:deferred exclude_path:prepass nolightmap nodynlightmap nodirlightmap nometa nofog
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
