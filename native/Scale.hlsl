// Full-screen triangle. Filter on the GPU before copying the reduced image.
struct Vertex { float4 position : SV_Position; float2 uv : TEXCOORD; };

Vertex Triangle(uint id : SV_VertexID) {
    Vertex v;
    v.uv = float2((id << 1) & 2, id & 2);
    v.position = float4(v.uv * float2(2,-2) + float2(-1,1), 0, 1);
    return v;
}

Texture2D screen : register(t0);
SamplerState linearClamp : register(s0);

float4 Reduce(Vertex v) : SV_Target {
    float2 r = fwidth(v.uv) * .21;
    float2 s = float2(r.x,-r.y);
    return (screen.Sample(linearClamp,v.uv+r) + screen.Sample(linearClamp,v.uv-r)
          + screen.Sample(linearClamp,v.uv+s) + screen.Sample(linearClamp,v.uv-s)) * .25;
}
