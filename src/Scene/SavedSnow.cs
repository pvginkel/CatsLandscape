namespace SnowLandscape.Scene;

public sealed record SavedLane(float Shape, IReadOnlyList<LyingFlake> Flakes);

/// <summary>The snow on all hills, as kept in a file between two runs of the program.</summary>
public sealed record SavedSnow(IReadOnlyList<SavedLane> Lanes)
{
    private const int Format = 0x03574E53; // "SNW", version 3

    public static SavedSnow? Load(string path)
    {
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            if (reader.ReadInt32() != Format || reader.ReadByte() != SnowScene.LaneCount)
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
                lanes.Add(new SavedLane(shape, flakes));
            }
            return new SavedSnow(lanes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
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
            }
        }
        File.Move(draft, path, true);
    }
}
