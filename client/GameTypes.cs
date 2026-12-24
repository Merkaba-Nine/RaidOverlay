using System;
using System.Collections.Generic;
using System.Reflection;

namespace RaidOverlay
{
    /// <summary>
    /// Finds game types by full name. Looks in Tarkov's own assemblies first, so a mod that ships a copy
    /// of a type with the same name (some do) can't be picked by mistake.
    /// </summary>
    internal static class GameTypes
    {
        private static readonly Dictionary<string, Type> Cache = new Dictionary<string, Type>();

        public static Type Find(string fullName)
        {
            if (Cache.TryGetValue(fullName, out Type cached) && cached != null) return cached;

            Type found = null;
            Assembly[] all = AppDomain.CurrentDomain.GetAssemblies();

            // Pass 1: Tarkov's own assemblies. Pass 2: everything else.
            for (int pass = 0; pass < 2 && found == null; pass++)
            {
                foreach (var asm in all)
                {
                    bool isGame = IsGameAssembly(asm);
                    if ((pass == 0) != isGame) continue;
                    try { found = asm.GetType(fullName, false); }
                    catch { found = null; }
                    if (found != null) break;
                }
            }

            if (found != null) Cache[fullName] = found;
            return found;
        }

        /// <summary>Comfort's Singleton&lt;T&gt; closed over a game type, taken from the assembly the game itself uses.</summary>
        public static Type Singleton(Type of)
        {
            if (of == null) return null;
            Type open = null;
            try
            {
                foreach (var name in of.Assembly.GetReferencedAssemblies())
                {
                    if (name.Name.IndexOf("Comfort", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    open = Assembly.Load(name).GetType("Comfort.Common.Singleton`1", false);
                    if (open != null) break;
                }
            }
            catch { open = null; }

            if (open == null) open = Find("Comfort.Common.Singleton`1");
            return open?.MakeGenericType(of);
        }

        private static bool IsGameAssembly(Assembly asm)
        {
            string n = asm.GetName().Name;
            return n == "Assembly-CSharp" || n.StartsWith("Comfort", StringComparison.Ordinal);
        }
    }
}
