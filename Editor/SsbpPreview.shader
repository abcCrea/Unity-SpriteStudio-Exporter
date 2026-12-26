// Draws .ssbp parts like the official players: a color blended into the texture, then the part's own blend mode.
Shader "Hidden/SpriteStudioExporter/SsbpPreview"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Source ("Source factor", Float) = 5
        _Target ("Target factor", Float) = 10
        _Premultiply ("Multiply color by alpha", Float) = 0
    }
    SubShader
    {
        Tags { "Queue" = "Transparent" "RenderType" = "Transparent" }
        Cull Off ZWrite Off Lighting Off
        Blend [_Source] [_Target]

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float _Premultiply;

            struct appdata { float4 vertex : POSITION; float2 uv : TEXCOORD0; float2 extra : TEXCOORD1; fixed4 color : COLOR; };
            struct v2f { float4 vertex : SV_POSITION; float2 uv : TEXCOORD0; float2 extra : TEXCOORD1; fixed4 color : COLOR; };

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv; o.extra = v.extra; o.color = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                fixed4 pixel = tex2D(_MainTex, i.uv);
                float rate = i.color.a, mode = i.extra.y;      // extra: opacity, color blend (mix, multiply, add, subtract)
                float3 color = i.color.rgb * rate;
                if (mode < .5) pixel.rgb = pixel.rgb * (1 - rate) + color;
                else if (mode < 1.5) pixel.rgb = pixel.rgb * (1 - rate) + pixel.rgb * color;
                else if (mode < 2.5) pixel.rgb += color;
                else pixel.rgb -= color;
                pixel.rgb = saturate(pixel.rgb);
                pixel.a *= i.extra.x;
                if (_Premultiply > .5) pixel.rgb *= pixel.a;
                return pixel;
            }
            ENDCG
        }
    }
}
