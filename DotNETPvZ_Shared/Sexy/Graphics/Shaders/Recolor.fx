#if OPENGL
#define SV_POSITION POSITION
#define VS_SHADERMODEL vs_3_0
#define PS_SHADERMODEL ps_3_0
#else
#define VS_SHADERMODEL vs_4_0_level_9_1
#define PS_SHADERMODEL ps_4_0_level_9_1
#endif
sampler2D RecolorSampler : register(s0);
float4x4 RecolorWorldViewProjection;
float4 RecolorColor;
float RecolorStrength;
struct VertexIn { float4 Position : POSITION0; float4 Color : COLOR0; float2 TexCoord : TEXCOORD0; };
struct VertexOut { float4 Position : SV_POSITION; float4 Color : COLOR0; float2 TexCoord : TEXCOORD0; };
VertexOut MainVS(VertexIn input) {
    VertexOut o;
    // ??? PrimitiveBatch ??????????? BasicEffect ????????????????
    o.Position = mul(input.Position, RecolorWorldViewProjection);
    o.Color = input.Color;
    o.TexCoord = input.TexCoord;
    return o;
}
float4 MainPS(VertexOut input) : COLOR0 {
    float4 tex = tex2D(RecolorSampler, input.TexCoord);
    float3 premulTarget = RecolorColor.rgb * tex.a;
    float3 rgb = lerp(tex.rgb, premulTarget, RecolorStrength);
    return float4(rgb, tex.a) * input.Color;
}
technique Technique1 {
    pass Pass1 { VertexShader = compile VS_SHADERMODEL MainVS(); PixelShader = compile PS_SHADERMODEL MainPS(); }
}
