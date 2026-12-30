using System;
using System.Reflection;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace RaidOverlay.ModCost
{
    /// <summary>
    /// Starts a timer before a method and stops it after. SPT wants every patch to be a ModulePatch, and a ModulePatch
    /// can't be told apart by its methods once it runs. So each timed method gets a class of its own, whose three type
    /// arguments spell out its number. .NET turns that number into a constant, which makes it free to read.
    /// </summary>
    internal sealed class TimerPatch<A, B, C> : ModulePatch where A : struct, IDigit where B : struct, IDigit where C : struct, IDigit
    {
        private readonly MethodBase _target;

        public TimerPatch(MethodBase target) : base(TimerPatches.HarmonyId) { _target = target; }

        protected override MethodBase GetTargetMethod() => _target;

        [PatchPrefix]
        [HarmonyPriority(Priority.First)]
        private static void Prefix(out int __state) =>
            __state = Timers.Enter(default(A).Value * 256 + default(B).Value * 16 + default(C).Value);

        [PatchPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(int __state) => Timers.Exit(__state);
    }

    /// <summary>
    /// Makes the game's side of a patch again. That code is compiled the moment a mod patches something, with the mod's
    /// small methods copied into it, so a timer on them would never run. Adding this patch and taking it away again
    /// compiles it anew, this time with calls to the timed methods.
    /// </summary>
    internal sealed class RefreshPatch : ModulePatch
    {
        private readonly MethodBase _target;

        private RefreshPatch(MethodBase target) : base(TimerPatches.HarmonyId) { _target = target; }

        protected override MethodBase GetTargetMethod() => _target;

        [PatchPostfix]
        private static void Postfix() { }

        public static void Run(MethodBase target)
        {
            var patch = new RefreshPatch(target);
            patch.Enable();
            patch.Disable();
        }
    }

    internal static class TimerPatches
    {
        public const string HarmonyId = "com.merkabanine.raidoverlay.modcost";

        private static readonly Type[] Digits =
        {
            typeof(D0), typeof(D1), typeof(D2), typeof(D3), typeof(D4), typeof(D5), typeof(D6), typeof(D7),
            typeof(D8), typeof(D9), typeof(DA), typeof(DB), typeof(DC), typeof(DD), typeof(DE), typeof(DF),
        };

        /// <summary>id is below 4096.</summary>
        public static void Time(MethodBase method, int id)
        {
            Type type = typeof(TimerPatch<,,>).MakeGenericType(Digits[id >> 8], Digits[(id >> 4) & 15], Digits[id & 15]);
            ((ModulePatch)Activator.CreateInstance(type, method)).Enable();
        }
    }

    internal interface IDigit { int Value { get; } }
    internal struct D0 : IDigit { public int Value => 0; }
    internal struct D1 : IDigit { public int Value => 1; }
    internal struct D2 : IDigit { public int Value => 2; }
    internal struct D3 : IDigit { public int Value => 3; }
    internal struct D4 : IDigit { public int Value => 4; }
    internal struct D5 : IDigit { public int Value => 5; }
    internal struct D6 : IDigit { public int Value => 6; }
    internal struct D7 : IDigit { public int Value => 7; }
    internal struct D8 : IDigit { public int Value => 8; }
    internal struct D9 : IDigit { public int Value => 9; }
    internal struct DA : IDigit { public int Value => 10; }
    internal struct DB : IDigit { public int Value => 11; }
    internal struct DC : IDigit { public int Value => 12; }
    internal struct DD : IDigit { public int Value => 13; }
    internal struct DE : IDigit { public int Value => 14; }
    internal struct DF : IDigit { public int Value => 15; }
}
