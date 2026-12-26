// The curve of the tube, and its colours coming apart a little towards the edges.
// The build uses Tube.ps, which is this compiled. After a change here:
//   fxc.exe /T ps_2_0 /E main /O3 /Fo Tube.ps Tube.hlsl      (fxc.exe is in the Windows SDK)
// ps_2_0 and not 3_0: --demo --shots draws without the graphics card, which only 2_0 can.
sampler2D picture : register(s0);
float bulge : register(c0);
float split : register(c1);

float4 main(float2 at : TEXCOORD) : COLOR
{
    float2 d = at * 2 - 1;
    float out2 = dot(d, d);
    float2 bent = d * (1 + bulge * (0.6 * out2 - 0.45));
    float4 middle = tex2D(picture, bent * 0.5 + 0.5);
    float4 red = tex2D(picture, bent * (1 - split * out2) * 0.5 + 0.5);
    float4 blue = tex2D(picture, bent * (1 + split * out2) * 0.5 + 0.5);
    return float4(red.r, middle.g, blue.b, max(middle.a, max(red.a, blue.a)));
}
