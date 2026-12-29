using System;
using System.IO;
using System.Text;

namespace ScriptRename
{
    internal static class RenamePackets
    {
        private const byte Version = 1;
        private const int Magic = 0x4D524D31;
        internal static byte[] Encode(int id, string text)
        {
            using (var stream = new MemoryStream())
            {
                using (var writer = new BinaryWriter(stream, Encoding.UTF8))
                {
                    writer.Write(Magic);
                    writer.Write(Version);
                    writer.Write(id);
                    writer.Write(text ?? "");
                    return stream.ToArray();
                }
            }
        }

        internal static bool Decode(byte[] data, out int id, out string text)
        {
            id = 0; text = "";
            if (data == null || data.Length > 8192) return false;
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(data), Encoding.UTF8))
                {
                    if (reader.ReadInt32() != Magic || reader.ReadByte() != Version) return false;
                    id = reader.ReadInt32();
                    text = reader.ReadString();
                    return true;
                }
            }
            catch (Exception) { return false; }
        }
    }
}
