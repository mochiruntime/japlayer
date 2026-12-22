cbuffer VrConstants : register(b0)
{
    row_major float4x4 ViewRotation;
    float4 TanFovBounds; // x=tanLeft, y=tanRight, z=tanDown, w=tanUp
    float ArcAngleRadians;
    float IsFull360;
    float ConvertSrgbToLinear;
    float IsFlat2D;
    float2 UvScale;
    float2 UvOffset;
};

Texture2D VideoTexture : register(t0);
SamplerState VideoSampler : register(s0);

struct VertexOutput
{
    float4 Position : SV_Position;
    float2 Ndc : TEXCOORD0;
};

// Fullscreen triangle (3 vertices, no vertex buffer required).
VertexOutput VsMain(uint vertexId : SV_VertexID)
{
    float2 positions[3] =
    {
        float2(-1.0, -1.0),
        float2(-1.0, 3.0),
        float2(3.0, -1.0)
    };

    VertexOutput output;
    float2 ndc = positions[vertexId];
    output.Position = float4(ndc, 0.0, 1.0);
    output.Ndc = ndc;
    return output;
}

float3 SrgbToLinear(float3 srgb)
{
    float3 low = srgb / 12.92;
    float3 high = pow(abs((srgb + 0.055) / 1.055), 2.4);
    return lerp(low, high, step(0.04045, srgb));
}

float4 PsMain(VertexOutput input) : SV_Target
{
    float2 ndc01 = input.Ndc * 0.5 + 0.5;

    if (IsFlat2D > 0.5)
    {
        float2 flatUv = float2(ndc01.x, 1.0 - ndc01.y);
        float2 flatSampleUv = (flatUv - UvOffset) / UvScale;
        if (flatSampleUv.x < 0.0 || flatSampleUv.x > 1.0 || flatSampleUv.y < 0.0 || flatSampleUv.y > 1.0)
        {
            return float4(0.0, 0.0, 0.0, 1.0);
        }

        float4 flatColor = VideoTexture.Sample(VideoSampler, flatSampleUv);
        if (ConvertSrgbToLinear > 0.5)
        {
            flatColor.rgb = SrgbToLinear(flatColor.rgb);
        }
        return flatColor;
    }

    // Interpolate asymmetric frustum tangent bounds (+X right, +Y up, +Z forward).
    float3 viewRay = normalize(float3(
        lerp(TanFovBounds.x, TanFovBounds.y, ndc01.x),
        lerp(TanFovBounds.z, TanFovBounds.w, ndc01.y),
        1.0));

    float3 worldRay = normalize(mul(float4(viewRay, 0.0), ViewRotation).xyz);

    const float Pi = 3.14159265359;
    float longitude = atan2(worldRay.x, worldRay.z);
    float latitude = asin(clamp(worldRay.y, -1.0, 1.0));

    float normalizedU = 0.5 + (longitude / ArcAngleRadians);
    float normalizedV = 0.5 - (latitude / Pi);

    if (IsFull360 < 0.5 &&
        (normalizedU < 0.0 || normalizedU > 1.0 || normalizedV < 0.0 || normalizedV > 1.0))
    {
        return float4(0.0, 0.0, 0.0, 1.0);
    }

    float2 sampleUv = UvOffset + (float2(saturate(normalizedU), saturate(normalizedV)) * UvScale);
    float4 color = VideoTexture.Sample(VideoSampler, sampleUv);
    if (ConvertSrgbToLinear > 0.5)
    {
        color.rgb = SrgbToLinear(color.rgb);
    }
    return color;
}
