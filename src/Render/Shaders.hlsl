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
    float CatsInFront;  // 1 while drawing cats that are not in the snow but in front of it
    float2 LanePadding;
};

Texture2D<float> SurfaceHeights : register(t0);

float4 ToClip(float2 pixel)
{
    return float4(pixel.x / Size.x * 2 - 1, 1 - pixel.y / Size.y * 2, 0, 1);
}

float SurfaceAt(float x)
{
    float position = clamp((x - Left) / ColumnWidth - 0.5, 0, Columns - 1.001);
    int column = (int)position;
    return lerp(SurfaceHeights.Load(int3(column, Row, 0)), SurfaceHeights.Load(int3(column + 1, Row, 0)), position - column);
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

// Cats

Texture2D<float4> CatSheet : register(t1);
static const int2 CatSize = int2(40, 28);
// A cat can be seen this far down in the snow, in layers. The flakes lie in front of it.
static const float LooseLayers = 1.5;

struct CatVertex
{
    float4 Position : SV_Position;
    float2 Place : PLACE;                    // In cat pixels, from the ground between the paws
    nointerpolation float4 Drawing : DRAWING;
    nointerpolation float Slope : SLOPE;
};

// place: X, Y, pixel size, slope. drawing: column and row in the sheet, facing, brightness.
CatVertex CatVS(float4 place : PLACE, float4 drawing : DRAWING, uint vertex : SV_VertexID)
{
    float tilt = ceil(abs(place.w) * CatSize.x / 2);
    float2 corner = float2(vertex & 1, vertex >> 1);
    CatVertex output;
    output.Place = float2((corner.x - 0.5) * CatSize.x, lerp(-CatSize.y - tilt, tilt, corner.y));
    output.Position = ToClip(place.xy + output.Place * place.z);
    output.Drawing = drawing;
    output.Slope = place.w;
    return output;
}

float4 CatPS(CatVertex input) : SV_Target
{
    // On a slope every column of the drawing moves up or down by whole pixels, so it stays pixel art.
    int column = (int)floor(input.Place.x);
    int row = (int)floor(input.Place.y) - (int)round(input.Slope * (column + 0.5)) + CatSize.y;
    if (row < 0 || row >= CatSize.y)
        discard;
    // The snow hides whole pixels of the cat, never parts of them.
    float2 middleOfPixel = input.Position.xy + (floor(input.Place) + 0.5 - input.Place) * ColumnWidth / 2;
    if (!CatsInFront && middleOfPixel.y > SurfaceAt(middleOfPixel.x) + LooseLayers * ColumnWidth)
        discard;
    int middle = CatSize.x / 2;
    int2 texel = int2(input.Drawing.z > 0 ? middle + column : middle - 1 - column, row);
    float4 colour = CatSheet.Load(int3((int2)input.Drawing.xy * CatSize + texel, 0));
    return float4(lerp(Background.rgb, colour.rgb, input.Drawing.w) * colour.a, colour.a);
}

// Hills: only a body in the background colour, which hides what is behind it. The snow on it
// consists of dots. The body starts just below the part of the snow where its own cats can be seen.

float4 LaneVS(uint vertex : SV_VertexID) : SV_Position
{
    return ToClip(float2((vertex & 1) * Size.x, (vertex >> 1) ? Size.y : Top));
}

float4 LanePS(float4 position : SV_Position) : SV_Target
{
    // In steps, one per column of snow, because that is how it cuts off a cat behind the hill.
    float middle = Left + (floor((position.x - Left) / ColumnWidth) + 0.5) * ColumnWidth;
    float body = saturate(position.y - SurfaceAt(middle) - (LooseLayers + 0.5) * ColumnWidth + 0.5);
    return float4(Background.rgb * body, body);
}
