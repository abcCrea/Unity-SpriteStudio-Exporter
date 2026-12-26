// Moves a picture that was blended in gamma space into an sRGB texture without changing its values.
Shader "Hidden/SpriteStudioExporter/SsbpPreviewOutput"
{
    Properties { _MainTex ("Texture", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _MainTex;
            float4 frag(v2f_img i) : SV_Target
            {
                float3 c = saturate(tex2D(_MainTex, i.uv).rgb);
                return float4(c <= .04045 ? c / 12.92 : pow((c + .055) / 1.055, 2.4), 1);
            }
            ENDCG
        }
    }
}
