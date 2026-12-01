using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;

namespace RvtParamSwapper.App.Services
{
    /// <summary>
    /// Resolves managed dependencies embedded inside single-file .NET Framework 4.8 executables
    /// so the .exe runs cleanly from any folder without adjacent .dll or .exe.config files.
    /// </summary>
    internal static class EmbeddedAssemblyLoader
    {
        private const string ResourcePrefix = "EmbeddedAssemblies.";
        private static int _registered;
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, Assembly?> LoadedCache =
            new Dictionary<string, Assembly?>(StringComparer.OrdinalIgnoreCase);

        public static void Register()
        {
            if (Interlocked.Exchange(ref _registered, 1) == 0)
            {
                AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;
            }
        }

        private static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            if (string.IsNullOrWhiteSpace(args.Name))
            {
                return null;
            }

            string? simpleName;
            try
            {
                simpleName = new AssemblyName(args.Name).Name;
            }
            catch
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(simpleName) ||
                simpleName!.EndsWith(".resources", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            lock (CacheLock)
            {
                if (LoadedCache.TryGetValue(simpleName, out var cached))
                {
                    return cached;
                }

                // Check if already loaded in current AppDomain (e.g., version-agnostic match without .exe.config bindingRedirect)
                foreach (Assembly loaded in AppDomain.CurrentDomain.GetAssemblies())
                {
                    if (string.Equals(loaded.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                    {
                        LoadedCache[simpleName] = loaded;
                        return loaded;
                    }
                }

                string resourceName = ResourcePrefix + simpleName + ".dll";
                Assembly host = Assembly.GetExecutingAssembly();
                using Stream? stream = host.GetManifestResourceStream(resourceName);
                if (stream == null)
                {
                    LoadedCache[simpleName] = null;
                    return null;
                }

                byte[] raw = new byte[stream.Length];
                int offset = 0;
                while (offset < raw.Length)
                {
                    int read = stream.Read(raw, offset, raw.Length - offset);
                    if (read <= 0) break;
                    offset += read;
                }

                Assembly resolved = Assembly.Load(raw);
                LoadedCache[simpleName] = resolved;
                return resolved;
            }
        }
    }
}
