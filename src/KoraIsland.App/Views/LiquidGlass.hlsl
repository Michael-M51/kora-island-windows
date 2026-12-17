// Liquid Glass for the island. The input is the screen behind the island (with a margin around it), lightly blurred.
// The rim bends it like the edge of a thick lens, splits its colours a little, and catches light from the top left;
// the flat middle is tinted so text stays readable. Kept within ps_2_0 so software rendering can run it too.
sampler2D backdrop : register(s0);
float4 geometry : register(c0); // layer width, layer height (DIPs), margin around the island, corner radius
float4 optics : register(c1);   // refraction (DIPs), bevel width (DIPs), dispersion, tint amount
float4 tint : register(c2);     // tint colour and strength (alpha)
float4 finish : register(c3);   // specular strength, saturation, presence (0 = gone, 1 = fully there)
float4 inverse : register(c4);  // 1 / layer width, 1 / layer height (multiplying is cheaper than dividing, and ps_2_0 has 64 instructions to spend)

float4 main(float2 uv : TEXCOORD) : COLOR
{
    float2 size = geometry.xy;
    float2 p = uv * size - size * 0.5;
    float r = geometry.w;
    float2 q = abs(p) - (size * 0.5 - geometry.z) + r;
    float d = length(max(q, 0)) + min(max(q.x, q.y), 0) - r; // signed distance to the island's outline, < 0 inside

    // Outward normal: radial in the rounded corners, straight out along the sides.
    float2 side = q.x > q.y ? float2(1, 0) : float2(0, 1);
    float2 n = (q.x > 0 && q.y > 0 ? normalize(max(q, 0.0001)) : side) * sign(p);

    // A rounded bevel, steepest at the rim and flat by the bevel width. Sampling outward pulls the
    // surroundings into the rim, the way the edge of real glass does.
    float edge = saturate(1 + d / optics.y);
    float2 bend = n * (optics.x * edge * edge) * inverse.xy;
    float3 color;
    color.r = tex2D(backdrop, uv + bend * (1 + optics.z)).r;
    color.g = tex2D(backdrop, uv + bend).g;
    color.b = tex2D(backdrop, uv + bend * (1 - optics.z)).b;

    float luma = dot(color, float3(0.299, 0.587, 0.114));
    color = lerp(luma.xxx, color, finish.y);
    // Brighter backdrops get more tint so white text stays readable over a white page; the rim keeps more light.
    color = lerp(color, tint.rgb, tint.a * lerp(optics.w, 0.7, luma * luma) * (1 - 0.45 * edge));
    color += finish.x * saturate(dot(n, float2(-0.6, -0.8))) * edge * edge * edge;

    float alpha = saturate(0.5 - d) * finish.z; // anti-aliased outline, faded by presence
    return float4(color * alpha, alpha);
}
