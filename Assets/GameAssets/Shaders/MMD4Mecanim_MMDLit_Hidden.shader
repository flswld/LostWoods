Shader "MMD4Mecanim/MMDLit-Hidden"
{
    Properties
    {
        _Color("Diffuse", Color) = (1,1,1,1)
        _Specular("Specular", Color) = (1,1,1)
        _Ambient("Ambient", Color) = (1,1,1)
        _Shininess("Shininess", Float) = 0
        _ShadowLum("ShadowLum", Range(0,10)) = 1.5
        _AmbientToDiffuse("AmbientToDiffuse", Float) = 5
        _EdgeColor("EdgeColor", Color) = (0,0,0,1)
        _EdgeScale("EdgeScale", Range(0,2)) = 0
        _EdgeSize("EdgeSize", Float) = 0
        _MainTex("MainTex", 2D) = "white" {}
        _ToonTex("ToonTex", 2D) = "white" {}
        _SphereCube("SphereCube", Cube) = "white" {}
        _Emissive("Emissive", Color) = (0,0,0,0)
        _ALPower("ALPower", Float) = 0
        _AddLightToonCen("AddLightToonCen", Float) = -0.1
        _AddLightToonMin("AddLightToonMin", Float) = 0.5
        _ToonTone("ToonTone", Vector) = (1.0, 0.5, 0.5, 0.0)
        _NoShadowCasting("__NoShadowCasting", Float) = 1.0
        _TessEdgeLength("Tess Edge length", Range(2,50)) = 5
        _TessPhongStrength("Tess Phong Strengh", Range(0,1)) = 0.5
        _TessExtrusionAmount("TessExtrusionAmount", Float) = 0.0
        _Revision("Revision", Float) = -1.0
    }

    SubShader
    {
        Tags { "Queue" = "Background-1000" "RenderType" = "Opaque" "ForceNoShadowCasting" = "True" }
        LOD 200

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }
            ZTest Always
            ZWrite Off
            Cull Off
            Lighting Off
            Blend Off
            ColorMask 0

            CGPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct v2f
            {
                float4 pos : SV_POSITION;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = half4(0, 0, -2, 1);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                return fixed4(0, 0, 0, 0);
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Fog { Mode Off }
            ZTest Equal
            ZWrite Off
            Cull Off
            Lighting Off
            Blend Off
            ColorMask 0

            CGPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct v2f
            {
                float4 pos : SV_POSITION;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = half4(0, 0, -2, 1);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                return fixed4(0, 0, 0, 0);
            }
            ENDCG
        }
    }

    Fallback Off
    CustomEditor "MMD4MecanimMaterialInspector"
}
