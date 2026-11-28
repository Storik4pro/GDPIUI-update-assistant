using System;
using System.IO;
using System.Reflection;

namespace GDPIUI.WizardBootstrap
{
    internal static class EmbeddedAssemblyResolver
    {
        private const string SharedAssemblyName = "GDPIUI.WizardShared";
        private const string SharedResourceName = "GDPIUI.WizardShared.dll";
        private static readonly object SyncRoot = new object();
        private static Assembly loadedAssembly;
        private static bool registered;

        internal static void Register()
        {
            lock (SyncRoot)
            {
                if (registered)
                {
                    return;
                }
                AppDomain.CurrentDomain.AssemblyResolve += ResolveAssembly;
                registered = true;
                loadedAssembly = LoadEmbeddedAssembly();
            }
        }

        private static Assembly ResolveAssembly(object sender, ResolveEventArgs args)
        {
            AssemblyName requested = new AssemblyName(args.Name);
            if (!string.Equals(requested.Name, SharedAssemblyName, StringComparison.Ordinal))
            {
                return null;
            }

            lock (SyncRoot)
            {
                if (loadedAssembly != null)
                {
                    return loadedAssembly;
                }

                loadedAssembly = LoadEmbeddedAssembly();
                return loadedAssembly;
            }
        }

        private static Assembly LoadEmbeddedAssembly()
        {
            Assembly host = Assembly.GetExecutingAssembly();
            using (Stream stream = host.GetManifestResourceStream(SharedResourceName))
            {
                if (stream == null || stream.Length <= 0 || stream.Length > 4 * 1024 * 1024)
                {
                    throw new FileNotFoundException(
                        "The embedded GDPIUI wizard library is missing.",
                        SharedResourceName);
                }
                byte[] bytes = new byte[(int)stream.Length];
                int offset = 0;
                while (offset < bytes.Length)
                {
                    int read = stream.Read(bytes, offset, bytes.Length - offset);
                    if (read <= 0)
                    {
                        throw new EndOfStreamException(
                            "The embedded GDPIUI wizard library is incomplete.");
                    }
                    offset += read;
                }

                Assembly assembly = Assembly.Load(bytes);
                if (!string.Equals(
                    assembly.GetName().Name,
                    SharedAssemblyName,
                    StringComparison.Ordinal))
                {
                    throw new FileLoadException(
                        "The embedded GDPIUI wizard library has an unexpected identity.");
                }
                return assembly;
            }
        }
    }
}
