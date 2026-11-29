sampler2D input : register(s0);
float brightness : register(c0);
float contrast   : register(c1);
float smoothness : register(c2);
float2 texelStep : register(c3);

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv);

    float4 blur = c * 0.40
                + tex2D(input, uv + float2( texelStep.x, 0.0)) * 0.15
                + tex2D(input, uv + float2(-texelStep.x, 0.0)) * 0.15
                + tex2D(input, uv + float2(0.0,  texelStep.y)) * 0.15
                + tex2D(input, uv + float2(0.0, -texelStep.y)) * 0.15;

    float3 rgb = lerp(c.rgb, blur.rgb, smoothness);
    rgb = saturate((rgb - 0.5) * contrast + 0.5 + brightness);
    return float4(rgb, c.a);
}
