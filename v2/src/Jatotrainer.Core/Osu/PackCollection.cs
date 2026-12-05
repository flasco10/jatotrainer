using System.Text;

namespace Jatotrainer.Core.Osu;

internal static class PackCollection
{
    public static byte[] Serialize(string name, IEnumerable<string> chartHashes)
    {
        var hashes = chartHashes.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            // osu!stable collection.db layout, also read by Piotrekol's CollectionManager.
            writer.Write(20240101);
            writer.Write(1);
            writer.Write((byte)0x0b);
            writer.Write(name);
            writer.Write(hashes.Length);
            foreach (var hash in hashes)
            {
                writer.Write((byte)0x0b);
                writer.Write(hash);
            }
        }
        return output.ToArray();
    }
}
