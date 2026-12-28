using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Perihelion
{
    /// <summary>
    /// Copying mods from the host, as plain bytes and files. No Steam, no game code.
    /// The player asks for certain names; only those are accepted, only as files with those names in
    /// the plugin folder, and only when every one arrived whole and really is the program it claims to be.
    /// </summary>
    public static class Transfer
    {
        public const int ChunkSize = 64 * 1024, MaxFile = 8 * 1024 * 1024, MaxFiles = 30;
        private const string Magic = "PRH1";

        /// <summary>A plain file name without path, and never Perihelion.dll, which the game keeps locked.</summary>
        public static bool GoodName(string name) =>
            !string.IsNullOrEmpty(name) && name.Length <= 60 && name.All(c => c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '-')) && !name.Equals("Perihelion", StringComparison.OrdinalIgnoreCase);

        public static string Checksum(byte[] data)
        {
            ulong h = 14695981039346656037;
            foreach (var b in data) h = (h ^ b) * 1099511628211;
            return $"{data.Length}:{h:x}";
        }

        private static byte[] Pack(char kind, Action<BinaryWriter> body)
        {
            var m = new MemoryStream();
            using (var w = new BinaryWriter(m, Encoding.UTF8)) { w.Write(Magic); w.Write(kind); body(w); }
            return m.ToArray();
        }

        /// <summary>The message's kind, or '\0' for anything that is not ours.</summary>
        private static char Open(byte[] message, out BinaryReader reader)
        {
            reader = new BinaryReader(new MemoryStream(message, false), Encoding.UTF8);
            try { return reader.ReadString() == Magic ? reader.ReadChar() : '\0'; }
            catch (Exception e) when (e is IOException or ArgumentException or FormatException) { return '\0'; }
        }

        public static byte[] Request(string playerId, IReadOnlyCollection<string> names) =>
            Pack('G', w => { w.Write(playerId); w.Write(names.Count); foreach (var n in names) w.Write(n); });

        public static bool ReadRequest(byte[] message, out string playerId, out List<string> names)
        {
            playerId = ""; names = new();
            if (Open(message, out var r) != 'G') return false;
            try
            {
                playerId = r.ReadString();
                int count = r.ReadInt32();
                if (count is < 1 or > MaxFiles) return false;
                for (int i = 0; i < count; i++) names.Add(r.ReadString());
                return names.All(GoodName);
            }
            catch (Exception e) when (e is IOException or ArgumentException or FormatException) { return false; }
        }

        public static byte[] Refusal(string why) => Pack('X', w => w.Write(why));

        public static IEnumerable<byte[]> FileMessages(string name, byte[] data)
        {
            var sum = Checksum(data);
            for (int at = 0; at < data.Length; at += ChunkSize)
            {
                int start = at, size = Math.Min(ChunkSize, data.Length - at);
                yield return Pack('F', w => { w.Write(name); w.Write(data.Length); w.Write(sum); w.Write(start); w.Write(size); w.Write(data, start, size); });
            }
        }

        /// <summary>Collects what the host sends. Anything unexpected ends it.</summary>
        public sealed class Receiver
        {
            private sealed class Part { public byte[] Data; public string Sum; public int Got; }
            private readonly Dictionary<string, Part> _parts = new(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _wanted;
            public string Error;
            public long Bytes;
            public Receiver(IEnumerable<string> wanted) => _wanted = new(wanted, StringComparer.OrdinalIgnoreCase);
            public int Finished => _parts.Values.Count(p => p.Got == p.Data.Length);
            public bool Done => Error == null && Finished == _wanted.Count;
            public Dictionary<string, byte[]> Files => _parts.ToDictionary(p => p.Key, p => p.Value.Data, StringComparer.OrdinalIgnoreCase);

            public void Add(byte[] message)
            {
                if (Error != null) return;
                try
                {
                    char kind = Open(message, out var r);
                    if (kind == 'X') { Error = new string(r.ReadString().Where(c => !char.IsControl(c)).Take(200).ToArray()); return; }
                    if (kind != 'F') return;
                    string name = r.ReadString();
                    int total = r.ReadInt32();
                    string sum = r.ReadString();
                    int at = r.ReadInt32(), size = r.ReadInt32();
                    if (!_wanted.Contains(name) || !GoodName(name)) { Error = "The host sent a file that was not asked for."; return; }
                    if (total is <= 0 or > MaxFile) { Error = name + " is too big."; return; }
                    if (!_parts.TryGetValue(name, out var p)) _parts[name] = p = new Part { Data = new byte[total], Sum = sum };
                    var data = r.ReadBytes(size);
                    // Steam delivers in order, so each piece must follow the last.
                    if (p.Data.Length != total || p.Sum != sum || at != p.Got || size <= 0 || data.Length != size || at + size > total) { Error = name + " arrived damaged."; return; }
                    data.CopyTo(p.Data, at);
                    p.Got += size;
                    Bytes += size;
                    if (p.Got == total && Checksum(p.Data) != p.Sum) Error = name + " arrived damaged.";
                }
                catch (Exception e) when (e is IOException or ArgumentException or FormatException) { Error = "The host sent something unreadable."; }
            }
        }

        /// <summary>
        /// Puts the files in the plugin folder, all or none of the checks first. The old files go to
        /// the Backup folder, which the loader does not look in.
        /// </summary>
        public static void Install(string folder, Dictionary<string, byte[]> files, Func<string, string> versionOf)
        {
            var ready = new List<(string Name, string New)>();
            try
            {
                foreach (var (name, data) in files)
                {
                    if (!GoodName(name)) throw new InvalidDataException("Bad file name.");
                    var temp = Path.Combine(folder, name + ".new");
                    File.WriteAllBytes(temp, data);
                    ready.Add((name, temp));
                    string real;
                    try { real = AssemblyName.GetAssemblyName(temp).Name; }
                    catch (BadImageFormatException) { throw new InvalidDataException(name + " is not a mod file."); }
                    if (!string.Equals(real, name, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"{name} is really {real}.");
                }
                foreach (var (name, temp) in ready)
                {
                    var target = Path.Combine(folder, name + ".dll");
                    if (File.Exists(target))
                    {
                        var backup = Path.Combine(folder, "Backup");
                        Directory.CreateDirectory(backup);
                        File.Copy(target, Path.Combine(backup, $"{name} {versionOf(name) ?? "old"}.dll"), true);
                    }
                    File.Move(temp, target, true);
                }
            }
            finally
            {
                foreach (var (_, temp) in ready) try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            }
        }
    }
}
