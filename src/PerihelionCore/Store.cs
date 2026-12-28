using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Perihelion
{
    /// <summary>A small file of "name=value" lines in the game's settings folder.</summary>
    public sealed class Store
    {
        private readonly string _file;
        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

        public Store(string file)
        {
            _file = file;
            try
            {
                if (!File.Exists(file)) return;
                foreach (var line in File.ReadAllLines(file))
                    if (line.IndexOf('=') is > 0 and var at) _values[line[..at].Trim()] = line[(at + 1)..].Trim();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Mods.Log($"{Path.GetFileName(file)} could not be read: {e.Message}"); }
        }

        public string this[string name]
        {
            get { lock (_values) return _values.GetValueOrDefault(name); }
            set
            {
                lock (_values)
                {
                    if (_values.GetValueOrDefault(name) == value) return;
                    if (value == null) _values.Remove(name); else _values[name] = value.Replace('\r', ' ').Replace('\n', ' ');
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(_file));
                        File.WriteAllLines(_file + ".new", _values.Select(v => $"{v.Key}={v.Value}"));
                        File.Move(_file + ".new", _file, true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Mods.Log($"{Path.GetFileName(_file)} could not be saved: {e.Message}"); }
                }
            }
        }

        public HashSet<string> List(string name) => new((this[name] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries), StringComparer.OrdinalIgnoreCase);
        public void SetList(string name, IEnumerable<string> items) => this[name] = string.Join(",", items);
    }
}
