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
    float PixelSize;    // Of the cats on this lane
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

// Snowballs

// These numbers decide what a snowball looks like. Every cat pixel of it gets one of a few flat tones: the first
// one that it has enough light for. More light is 1 where the ball faces the light, 0 where the light just grazes
// it, and below 0 on the side that is turned away from it.
static const int ToneCount = 5;
static const float Tones[ToneCount] = { 0xFF / 255.0, 0xEC / 255.0, 0xD8 / 255.0, 0xC4 / 255.0, 0xB0 / 255.0 };
static const float LightNeeded[ToneCount - 1] = { 0.62, 0.36, 0.10, -0.20 }; // The last tone is for all the rest
// Where the light comes from: to the right, down, and towards the viewer.
static const float3 LightFrom = normalize(float3(-0.50, -0.60, 0.62));
// How much more or less light a single pixel can seem to get. It makes the borders between the tones rough. 0 makes them smooth.
static const float Roughness = 0.18;
// A small ball doesn't get as dark, so it has fewer tones. From this many cat pixels across it gets all of them.
static const float FullDepthSize = 12;
static const float LeastDepth = 0.4;

struct BallVertex
{
    float4 Position : SV_Position;
    float2 Offset : OFFSET;
    nointerpolation float2 RadiusBrightness : BALL;
    nointerpolation float2 Turn : TURN;      // Cosine and sine
};

// place: X, Y, radius, brightness.
BallVertex BallVS(float4 place : PLACE, float angle : ANGLE, uint vertex : SV_VertexID)
{
    BallVertex output;
    output.Offset = (float2(vertex & 1, vertex >> 1) * 2 - 1) * place.z;
    output.Position = ToClip(place.xy + output.Offset);
    output.RadiusBrightness = place.zw;
    output.Turn = float2(cos(angle), sin(angle));
    return output;
}

// Any number between -1 and 1, but always the same one for the same cell.
float Scatter(int2 cell)
{
    uint number = (uint)cell.x * 0x8DA6B343 ^ (uint)cell.y * 0xD8163841 ^ 0x61501C5D;
    number = (number ^ number >> 15) * 0x2C1B3C6D;
    number = (number ^ number >> 12) * 0x297A2D39;
    number ^= number >> 15;
    return (number >> 8) / 8388608.0 - 1;
}

float4 BallPS(BallVertex input) : SV_Target
{
    // A cat pixel is in it as a whole or not at all, depending on where its middle is. Taking off a bit
    // of the radius leaves out the pixels that would give some sizes corners.
    float radius = input.RadiusBrightness.x / PixelSize;
    float2 middle = floor(input.Offset / PixelSize + radius) + 0.5 - radius;
    if (length(middle) > radius - 0.04)
        discard;

    // The light stays where it is, and only the rough snow turns along with the ball. That is counted from a corner
    // between the pixels in the middle, so that the pixels which are there already stay the same when the ball grows by one.
    float2 side = middle / radius;
    float light = dot(float3(side, sqrt(saturate(1 - dot(side, side)))), LightFrom);
    float2 corner = floor(middle) + 0.5;
    float2 onBall = float2(dot(corner, input.Turn), dot(corner, float2(-input.Turn.y, input.Turn.x)));
    light += Roughness * Scatter((int2)floor(onBall));
    light = 1 - (1 - light) * lerp(LeastDepth, 1, saturate(2 * radius / FullDepthSize));

    int tone = 0;
    while (tone < ToneCount - 1 && light < LightNeeded[tone])
        tone++;
    return float4(lerp(Background.rgb, Tones[tone], input.RadiusBrightness.y), 1);
}

// Cats

Texture2D<float4> CatSheet : register(t1);
static const int2 CatSize = int2(40, 28);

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
    int middle = CatSize.x / 2;
    int2 texel = int2(input.Drawing.z > 0 ? middle + column : middle - 1 - column, row);
    float4 colour = CatSheet.Load(int3((int2)input.Drawing.xy * CatSize + texel, 0));
    return float4(lerp(Background.rgb, colour.rgb, input.Drawing.w) * colour.a, colour.a);
}

// Hills: only a body in the background colour, which hides what is behind it. The snow on it
// consists of dots.

float4 LaneVS(uint vertex : SV_VertexID) : SV_Position
{
    return ToClip(float2((vertex & 1) * Size.x, (vertex >> 1) ? Size.y : Top));
}

float4 LanePS(float4 position : SV_Position) : SV_Target
{
    float body = saturate(position.y - SurfaceAt(position.x) + 0.5);
    return float4(Background.rgb * body, body);
}
