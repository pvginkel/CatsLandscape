cbuffer Frame : register(b0)
{
    float2 Size;
    float2 FramePadding;
    float4 Background;
};

cbuffer LaneData : register(b1)
{
    float Row;          // Row of this lane in SurfaceHeights
    float Columns;
    float ColumnWidth;
    float Left;         // Where the first column starts
    float Top;          // Highest point of the surface, so nothing above it is shaded
    float3 LanePadding;
};

Texture2D<float> SurfaceHeights : register(t0);

float4 ToClip(float2 pixel)
{
    return float4(pixel.x / Size.x * 2 - 1, 1 - pixel.y / Size.y * 2, 0, 1);
}

// Flakes

struct DotVertex
{
    float4 Position : SV_Position;
    float2 Offset : OFFSET;
    nointerpolation float2 RadiusOpacity : DOT;
};

DotVertex DotVS(float4 instance : INSTANCE, uint vertex : SV_VertexID)
{
    float2 corner = float2(vertex & 1, vertex >> 1) * 2 - 1;
    DotVertex output;
    output.Offset = corner * (instance.z + 1);
    output.Position = ToClip(instance.xy + output.Offset);
    output.RadiusOpacity = instance.zw;
    return output;
}

float4 DotPS(DotVertex input) : SV_Target
{
    float edge = saturate(input.RadiusOpacity.x + 0.5 - length(input.Offset));
    return (edge * input.RadiusOpacity.y).xxxx;
}

// Hills: only a body in the background colour, which hides what is behind it. The snow on it
// consists of dots.

float4 LaneVS(uint vertex : SV_VertexID) : SV_Position
{
    return ToClip(float2((vertex & 1) * Size.x, (vertex >> 1) ? Size.y : Top));
}

float SurfaceAt(float x)
{
    float position = clamp((x - Left) / ColumnWidth - 0.5, 0, Columns - 1.001);
    int column = (int)position;
    return lerp(SurfaceHeights.Load(int3(column, Row, 0)), SurfaceHeights.Load(int3(column + 1, Row, 0)), position - column);
}

float4 LanePS(float4 position : SV_Position) : SV_Target
{
    float body = saturate(position.y - SurfaceAt(position.x) + 0.5);
    return float4(Background.rgb * body, body);
}
