using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Perihelion
{
    /// <summary>
    /// Reads which plugins Pulsar has started, so their settings can be shown too. Only looks, by
    /// name, so Perihelion needs nothing of Pulsar and works the same without it.
    /// </summary>
    internal static class PulsarMods
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        private static readonly Type Host = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Pulsar.Modern.Loader.PluginLoader")).FirstOrDefault(t => t != null);
        public static bool Present => Host != null;

        /// <summary>Plugin is null while Pulsar has not started it yet.</summary>
        public static List<(object Entry, Type Main, string Title, object Plugin, Action OpenConfig)> Read()
        {
            var result = new List<(object, Type, string, object, Action)>();
            var loader = Host.GetField("Instance", Any)?.GetValue(null);
            if (loader == null || Host.GetProperty("Plugins", Any)?.GetValue(loader) is not IEnumerable plugins) return result;
            foreach (var p in plugins)
            {
                var type = p.GetType();
                if (type.GetField("mainType", Any)?.GetValue(p) is not Type main || main.Assembly.GetName().Name == "Perihelion") continue;
                var open = type.GetProperty("HasConfigDialog", Any)?.GetValue(p) is true ? type.GetMethod("OpenConfig", Any) : null;
                result.Add((p, main, type.GetProperty("FriendlyName", Any)?.GetValue(p) as string, type.GetField("plugin", Any)?.GetValue(p),
                    open == null ? null : () => open.Invoke(p, null)));
            }
            return result;
        }
    }
}
