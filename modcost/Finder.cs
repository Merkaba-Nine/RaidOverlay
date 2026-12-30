using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace RaidOverlay.ModCost
{
    internal sealed class Mod
    {
        public string Guid, Name;
        public int Methods;
    }

    /// <summary>
    /// Finds the places where the game, or another mod, calls into a mod: Unity's messages, Harmony patches, coroutines,
    /// async methods, and methods that override something from outside the mod. Timing those covers what they call too.
    /// </summary>
    internal sealed class Finder
    {
        private static readonly HashSet<string> Messages = new HashSet<string>
        {
            "Awake", "Start", "OnEnable", "OnDisable", "OnDestroy", "Update", "LateUpdate", "FixedUpdate", "OnGUI",
            "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit", "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit",
            "OnPreCull", "OnPreRender", "OnPostRender", "OnRenderObject", "OnRenderImage", "OnWillRenderObject",
            "OnBecameVisible", "OnBecameInvisible", "OnAnimatorMove", "OnAnimatorIK", "OnTransformChildrenChanged",
        };

        private const BindingFlags Own = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
                                         BindingFlags.Instance | BindingFlags.Static;

        /// <summary>In place of a mod's number.</summary>
        public const int Refresh = -1;
        private const int CopiedBytes = 100; // .NET never copies methods longer than this

        private readonly Type _gameObject;
        private readonly HashSet<MethodBase> _seen = new HashSet<MethodBase>();
        private readonly Dictionary<Assembly, int> _mods = new Dictionary<Assembly, int>();

        /// <summary>gameObject is the base of every class the game itself can see.</summary>
        public Finder(Type gameObject) { _gameObject = gameObject; }

        public void AddMod(Assembly assembly, int mod) => _mods[assembly] = mod;
        public bool Knows(Assembly assembly) => _mods.ContainsKey(assembly);

        public IEnumerable<KeyValuePair<MethodBase, int>> InAssembly(Assembly assembly)
        {
            int mod = _mods[assembly];
            foreach (Type type in Types(assembly))
            {
                foreach (MethodInfo m in Entries(type))
                    if (Usable(m) && _seen.Add(m)) yield return new KeyValuePair<MethodBase, int>(m, mod);
            }
        }

        /// <summary>
        /// Mods can patch the game at any time, so look again now and then. Also lists the patched methods themselves, marked
        /// Refresh, where a patch is small enough to have been copied (see RefreshPatch).
        /// </summary>
        public List<KeyValuePair<MethodBase, int>> Patches(string ownId)
        {
            var found = new List<KeyValuePair<MethodBase, int>>();
            var refresh = new List<KeyValuePair<MethodBase, int>>();
            foreach (MethodBase original in Harmony.GetAllPatchedMethods().ToList())
            {
                HarmonyLib.Patches info = Harmony.GetPatchInfo(original);
                if (info == null) continue;
                bool small = false;
                foreach (Patch patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
                {
                    MethodInfo m = patch.PatchMethod;
                    if (patch.owner == ownId || m?.DeclaringType == null) continue;
                    if (!_mods.TryGetValue(m.DeclaringType.Assembly, out int mod) || !Usable(m) || !_seen.Add(m)) continue;
                    found.Add(new KeyValuePair<MethodBase, int>(m, mod));
                    small |= m.GetMethodBody().GetILAsByteArray().Length <= CopiedBytes;
                }
                if (small) refresh.Add(new KeyValuePair<MethodBase, int>(original, Refresh));
            }
            found.AddRange(refresh); // only once all of them have their timers
            return found;
        }

        private static IEnumerable<Type> Types(Assembly assembly)
        {
            try { return assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { return ex.Types.Where(t => t != null); }
        }

        private IEnumerable<MethodInfo> Entries(Type type)
        {
            if (type.ContainsGenericParameters || type.IsInterface || typeof(Delegate).IsAssignableFrom(type)) return Array.Empty<MethodInfo>();
            var found = new List<MethodInfo>();
            try
            {
                bool generated = type.IsDefined(typeof(CompilerGeneratedAttribute), false);
                // "yield return" for lists makes the same kind of class. Those run inside the mod's own code.
                if (generated && (typeof(IEnumerator<object>).IsAssignableFrom(type) || typeof(IAsyncStateMachine).IsAssignableFrom(type)))
                {
                    MethodInfo next = type.GetMethod("MoveNext", Own);
                    if (next != null) found.Add(next);
                    return found;
                }

                bool game = _gameObject.IsAssignableFrom(type);
                foreach (MethodInfo m in type.GetMethods(Own))
                {
                    if (m.IsStatic) continue;
                    if (game && Messages.Contains(m.Name)) found.Add(m);
                    else if (m.IsVirtual && IsOutside(type, m.GetBaseDefinition().DeclaringType)) found.Add(m);
                }

                foreach (Type face in type.GetInterfaces())
                {
                    if (!IsOutside(type, face)) continue;
                    foreach (MethodInfo m in type.GetInterfaceMap(face).TargetMethods)
                        if (m?.DeclaringType == type) found.Add(m);
                }
            }
            catch (Exception)
            {
                // A class that refers to a mod that isn't installed. Whatever was found before that is still good.
            }
            return found;
        }

        /// <summary>From the game or another mod, but not from .NET, whose own calls such as Equals are countless and tiny.</summary>
        private static bool IsOutside(Type type, Type origin)
        {
            if (origin == null || origin.Assembly == type.Assembly) return false;
            string name = origin.Assembly.GetName().Name;
            return name != "mscorlib" && name != "netstandard" && !name.StartsWith("System", StringComparison.Ordinal) &&
                   !name.StartsWith("Microsoft.", StringComparison.Ordinal) && !name.StartsWith("Il2CppInterop", StringComparison.Ordinal) &&
                   !name.StartsWith("BepInEx", StringComparison.Ordinal) && name != "Il2Cppmscorlib";
        }

        private static bool Usable(MethodInfo m)
        {
            try
            {
                return !m.IsAbstract && !m.ContainsGenericParameters && !m.DeclaringType.IsGenericType && m.GetMethodBody() != null &&
                       (m.GetMethodImplementationFlags() & (MethodImplAttributes.InternalCall | MethodImplAttributes.Native)) == 0;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
