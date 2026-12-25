cbuffer Parameters : register(b0) {
    float plane, ox, oy, spacing;
    uint vertex_count, triangle_count, sample_count, nx;
    uint ny;
    uint3 padding;
};
StructuredBuffer<float4> vertices : register(t0);
StructuredBuffer<uint4> triangles : register(t1);
StructuredBuffer<float4> samples : register(t2);
RWStructuredBuffer<uint> masks : register(u0);
RWStructuredBuffer<float> durations : register(u1);

float cross2(float2 a, float2 b, float2 p) {
    return (b.x-a.x)*(p.y-a.y) - (b.y-a.y)*(p.x-a.x);
}

bool contains(float2 a, float2 b, float2 c, float2 p) {
    float area = cross2(a, b, c);
    if (area == 0) return false;
    float x = cross2(a, b, p), y = cross2(b, c, p), z = cross2(c, a, p);
    return (x >= 0 && y >= 0 && z >= 0) || (x <= 0 && y <= 0 && z <= 0);
}

bool hits(uint4 indices, float3 sun, float2 position) {
    float3 src[3] = { vertices[indices.x].xyz, vertices[indices.y].xyz, vertices[indices.z].xyz };
    float3 clipped[4];
    uint count = 0;
    float3 previous = src[2];
    [unroll] for (uint j = 0; j < 3; ++j) {
        float3 current = src[j];
        float a = previous.z - plane, b = current.z - plane;
        if ((a >= 0) != (b >= 0)) {
            clipped[count++] = previous + (a / (a - b)) * (current - previous);
        }
        if (b >= 0) clipped[count++] = current;
        previous = current;
    }
    if (count < 3) return false;
    float2 projected[4];
    for (uint k = 0; k < count; ++k)
        projected[k] = clipped[k].xy - (clipped[k].z - plane) * sun.xy / sun.z;
    for (uint t = 1; t + 1 < count; ++t)
        if (contains(projected[0], projected[t], projected[t+1], position)) return true;
    return false;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 id : SV_DispatchThreadID) {
    uint index = id.x, point_count = nx * ny;
    if (index >= point_count) return;
    float2 position = float2(ox + (index % nx) * spacing, oy + (index / nx) * spacing);
    uint previous = 0;
    float duration = 0, previous_minute = 0;
    for (uint s = 0; s < sample_count; ++s) {
        float4 sample = samples[s];
        uint mask = 0;
        for (uint t = 0; t < triangle_count; ++t) {
            if (hits(triangles[t], sample.yzw, position)) { mask = 1; break; }
        }
        masks[s * point_count + index] = mask;
        if (s != 0) duration += 0.5 * (previous + mask) * (sample.x - previous_minute);
        previous = mask;
        previous_minute = sample.x;
    }
    durations[index] = duration;
}
