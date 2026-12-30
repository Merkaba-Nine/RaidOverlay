using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace RaidOverlay.ModCost
{
    /// <summary>Puts the calls to Timers at the start and end of a method, by rewriting it with Harmony.</summary>
    internal static class TimerPatches
    {
        public const string HarmonyId = "com.merkabanine.raidoverlay.modcost";

        private static readonly Harmony Patcher = new Harmony(HarmonyId);
        private static readonly MethodInfo EnterMethod = typeof(Timers).GetMethod("Enter", BindingFlags.Public | BindingFlags.Static);
        private static readonly MethodInfo ExitMethod = typeof(Timers).GetMethod("Exit", BindingFlags.Public | BindingFlags.Static);
        private static readonly HarmonyMethod Rewriter =
            new HarmonyMethod(typeof(TimerPatches).GetMethod(nameof(Rewrite), BindingFlags.NonPublic | BindingFlags.Static)) { priority = Priority.Last };
        private static readonly Dictionary<MethodBase, int> Ids = new Dictionary<MethodBase, int>();

        public static void Time(MethodBase method, int id)
        {
            Ids[method] = id;
            Patcher.Patch(method, transpiler: Rewriter);
        }

        private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> code, ILGenerator il, MethodBase original)
        {
            LocalBuilder state = il.DeclareLocal(typeof(int));
            yield return new CodeInstruction(OpCodes.Ldc_I4, Ids[original]);
            yield return new CodeInstruction(OpCodes.Call, EnterMethod);
            yield return new CodeInstruction(OpCodes.Stloc, state);
            foreach (CodeInstruction c in code)
            {
                if (c.opcode == OpCodes.Ret)
                {
                    // Jumps to the return, and the end of a try block just before it, must now lead here.
                    var load = new CodeInstruction(OpCodes.Ldloc, state);
                    load.labels.AddRange(c.labels);
                    load.blocks.AddRange(c.blocks);
                    c.labels.Clear();
                    c.blocks.Clear();
                    yield return load;
                    yield return new CodeInstruction(OpCodes.Call, ExitMethod);
                }
                yield return c;
            }
        }
    }

    /// <summary>
    /// Makes the game's side of a patch again. That code may hold copies of a mod's small methods from before they had
    /// timers. Adding this patch and taking it away again builds it anew.
    /// </summary>
    internal static class RefreshPatch
    {
        private static readonly Harmony Patcher = new Harmony(TimerPatches.HarmonyId + ".refresh");
        private static readonly MethodInfo Nothing = typeof(RefreshPatch).GetMethod(nameof(Postfix), BindingFlags.NonPublic | BindingFlags.Static);

        public static void Run(MethodBase target)
        {
            Patcher.Patch(target, postfix: new HarmonyMethod(Nothing));
            Patcher.Unpatch(target, Nothing);
        }

        private static void Postfix() { }
    }
}
