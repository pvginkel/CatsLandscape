namespace SnowLandscape.Scene;

/// <param name="Firmness">Per column, or empty if it isn't known.</param>
public sealed record SavedLane(float Shape, IReadOnlyList<LyingFlake> Flakes, IReadOnlyList<float> Firmness, IReadOnlyList<SavedBall> Balls, SavedSnowman? Snowman = null);

/// <summary>The snow on all hills, as kept in a file between two runs of the program.</summary>
public sealed record SavedSnow(IReadOnlyList<SavedLane> Lanes)
{
    private const int Format = 0x07574E53; // "SNW", version 7
    private const int FormatWithoutSnowOnBalls = 0x06574E53;
    private const int FormatWithoutSnowman = 0x05574E53;
    private const int FormatWithoutBalls = 0x04574E53;
    private const int FormatWithoutFirmness = 0x03574E53;

    public static SavedSnow? Load(string path)
    {
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            var format = reader.ReadInt32();
            if (format is not (Format or FormatWithoutSnowOnBalls or FormatWithoutSnowman or FormatWithoutBalls or FormatWithoutFirmness) || reader.ReadByte() != SnowScene.LaneCount)
                return null;

            var lanes = new List<SavedLane>();
            for (var i = 0; i < SnowScene.LaneCount; i++)
            {
                var shape = reader.ReadSingle();
                var flakes = new List<LyingFlake>();
                for (var left = reader.ReadInt32(); left > 0; left--)
                {
                    flakes.Add(new LyingFlake(reader.ReadUInt16(), reader.ReadUInt16(), reader.ReadByte()));
                }
                var firmness = new float[format == FormatWithoutFirmness ? 0 : reader.ReadUInt16()];
                for (var column = 0; column < firmness.Length; column++)
                    firmness[column] = reader.ReadSingle();
                var balls = new SavedBall[format is Format or FormatWithoutSnowOnBalls or FormatWithoutSnowman ? reader.ReadByte() : 0];
                for (var ball = 0; ball < balls.Length; ball++)
                    balls[ball] = ReadBall(reader, format == Format);
                var snowman = format is Format or FormatWithoutSnowOnBalls && reader.ReadBoolean() ? ReadSnowman(reader, format == Format) : null;
                // Anything can be in a damaged file.
                if (shape is not (>= 0 and <= 1) || !firmness.All(float.IsFinite) || !balls.All(IsGood)
                    || snowman != null && !(float.IsFinite(snowman.Untouched) && snowman.Balls.All(IsGood)))
                    return null;
                lanes.Add(new SavedLane(shape, flakes, firmness, balls, snowman));
            }
            return new SavedSnow(lanes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsGood(SavedBall ball) => float.IsFinite(ball.Column) && float.IsFinite(ball.Angle) && float.IsFinite(ball.Untouched) && float.IsFinite(ball.Sunk);

    private static SavedSnowman ReadSnowman(BinaryReader reader, bool hasSnowOnTop)
    {
        var (untouched, hasFace, hasHat) = (reader.ReadSingle(), reader.ReadBoolean(), reader.ReadBoolean());
        var balls = new SavedBall[reader.ReadByte()];
        for (var i = 0; i < balls.Length; i++)
            balls[i] = ReadBall(reader, hasSnowOnTop);
        return new SavedSnowman(untouched, hasFace, hasHat, balls);
    }

    private static SavedBall ReadBall(BinaryReader reader, bool hasSnowOnTop)
    {
        var (column, angle, untouched) = (reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        var sunk = hasSnowOnTop ? reader.ReadSingle() : 0;
        var flakes = new (int Place, int Size)[reader.ReadUInt16()];
        for (var i = 0; i < flakes.Length; i++)
            flakes[i] = (reader.ReadUInt16(), reader.ReadByte());
        var onTop = new (int Column, int Size)[hasSnowOnTop ? reader.ReadByte() : 0];
        for (var i = 0; i < onTop.Length; i++)
            onTop[i] = (reader.ReadSByte(), reader.ReadByte());
        return new SavedBall(column, angle, untouched, sunk, flakes, onTop);
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // A crash halfway must not cost the snow that was there.
        var draft = path + ".new";
        using (var writer = new BinaryWriter(File.Create(draft)))
        {
            writer.Write(Format);
            writer.Write((byte)Lanes.Count);
            foreach (var lane in Lanes)
            {
                writer.Write(lane.Shape);
                writer.Write(lane.Flakes.Count);
                foreach (var flake in lane.Flakes)
                {
                    writer.Write((ushort)flake.Column);
                    writer.Write((ushort)flake.Height);
                    writer.Write((byte)flake.Size);
                }
                writer.Write((ushort)lane.Firmness.Count);
                foreach (var value in lane.Firmness)
                    writer.Write(value);
                writer.Write((byte)lane.Balls.Count);
                foreach (var ball in lane.Balls)
                    WriteBall(writer, ball);
                writer.Write(lane.Snowman != null);
                if (lane.Snowman is not { } snowman)
                    continue;
                writer.Write(snowman.Untouched);
                writer.Write(snowman.HasFace);
                writer.Write(snowman.HasHat);
                writer.Write((byte)snowman.Balls.Count);
                foreach (var ball in snowman.Balls)
                    WriteBall(writer, ball);
            }
        }
        File.Move(draft, path, true);
    }

    private static void WriteBall(BinaryWriter writer, SavedBall ball)
    {
        writer.Write(ball.Column);
        writer.Write(ball.Angle);
        writer.Write(ball.Untouched);
        writer.Write(ball.Sunk);
        writer.Write((ushort)ball.Flakes.Count);
        foreach (var (place, size) in ball.Flakes)
        {
            writer.Write((ushort)place);
            writer.Write((byte)size);
        }
        writer.Write((byte)ball.OnTop.Count);
        foreach (var (column, size) in ball.OnTop)
        {
            writer.Write((sbyte)column);
            writer.Write((byte)size);
        }
    }
}
