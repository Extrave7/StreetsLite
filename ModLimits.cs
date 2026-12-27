using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using BepInEx.Bootstrap;
using BepInEx.Configuration;
using HarmonyLib;

namespace StreetsLite
{
    // Limit reads at the consumer. Saved settings and per-bot caches retain their values.
    internal sealed class ModLimits : IDisposable
    {
        const string Dormancy = "Orbit.Systems.DormancySystem";
        const string Native = "Orbit.Systems.NativeGhostSystem";
        const string Muscle = "VisceralCombat.Ragdolls.Classes.RootMotion.Dynamics.Muscle";
        static volatile bool orbitActive, visceralActive;
        Harmony orbit, visceral;
        Action<string> log;

        public void Install(Action<string> logger)
        {
            log = logger;
            orbit = Connect("com.chazut.orbit", PatchOrbit);
            visceral = Connect("com.servph.VisceralCombat", PatchVisceral);
        }

        Harmony Connect(string guid, Action<Harmony, Assembly> install)
        {
            if (!Chainloader.PluginInfos.TryGetValue(guid, out var plugin) || plugin.Instance == null) return null;
            var owner = new Harmony("extrave.streetslite." + guid);
            try
            {
                install(owner, plugin.Instance.GetType().Assembly);
                log($"Available: {plugin.Metadata.Name} {plugin.Metadata.Version}");
                return owner;
            }
            catch (Exception error)
            {
                log($"Skipping {guid}: {error.GetBaseException().Message}");
                Remove(owner);
                return null;
            }
        }

        static void PatchOrbit(Harmony owner, Assembly assembly)
        {
            Patch(owner, assembly.GetType(Dormancy, true), nameof(OrbitReads),
                "CanSleep", "WakeReason", "FindAwakeBotNear", "UpdateScopeState", "CanVanillaSleep",
                "VanillaWakeReason", "UpdateSleepPreferred", "SpawnBodyFarFromHumans", "ApproachingWakeRing");
            // NativeGhostSystem.Add copies the original radius into each sleeper. Only cap comparisons.
            Patch(owner, assembly.GetType(Native, true), nameof(OrbitReads),
                "CanSleep", "GuardDecision", "RetainSimulatedHealing");
        }

        static void PatchVisceral(Harmony owner, Assembly assembly)
        {
            var handler = assembly.GetType("VisceralCombat.Ragdolls.Patches.RagdollClassPatch", true);
            var coroutine = Array.Find(handler.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public),
                t => t.Name.StartsWith("<RagdollSleepHandler>", StringComparison.Ordinal));
            if (coroutine == null) throw new MissingMemberException("RagdollSleepHandler");
            Patch(owner, coroutine, nameof(VisceralReads), "MoveNext");
            Patch(owner, assembly.GetType(Muscle, true), nameof(VisceralReads), "Update");
            Patch(owner, assembly.GetType("VisceralCombat.Combined.Patches.KillPatch", true), nameof(VisceralReads), "Postfix");
        }

        static void Patch(Harmony owner, Type type, string transpiler, params string[] names)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly |
                                       BindingFlags.Public | BindingFlags.NonPublic;
            var hook = new HarmonyMethod(typeof(ModLimits), transpiler);
            foreach (string name in names)
            {
                var method = type.GetMethod(name, flags);
                if (method == null) throw new MissingMethodException(type.FullName, name);
                owner.Patch(method, transpiler: hook);
            }
        }

        static IEnumerable<CodeInstruction> OrbitReads(IEnumerable<CodeInstruction> instructions)
        {
            int matches = 0;
            foreach (var code in instructions)
            {
                yield return code;
                if (code.opcode != OpCodes.Ldfld || !(code.operand is FieldInfo field) || field.FieldType != typeof(float)) continue;
                float bound;
                switch (field.DeclaringType.FullName + "." + field.Name)
                {
                    case Dormancy + "._sleepDistanceSqr": bound = 150 * 150; break;
                    // ORBIT derives scav sleep as max(wake * 1.1, wake + 15).
                    case Dormancy + "._scavSleepDistanceSqr": bound = 135 * 135; break;
                    case Dormancy + "._wakeDistanceSqr":
                    case Native + "._humanWakeDistanceSqr":
                    case Native + "+Sleeper.HumanWakeDistanceSqr": bound = 120 * 120; break;
                    case Dormancy + "._hostileWakeDistanceSqr": bound = 60 * 60; break;
                    case Dormancy + "._scopedWakeMax": bound = 300; break;
                    default: continue;
                }
                matches++;
                yield return new CodeInstruction(OpCodes.Ldc_R4, bound);
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ModLimits), nameof(OrbitDistance)));
            }
            if (matches == 0) throw new MissingFieldException("ORBIT distance read");
        }

        static IEnumerable<CodeInstruction> VisceralReads(IEnumerable<CodeInstruction> instructions)
        {
            int matches = 0;
            int pending = 0;
            foreach (var code in instructions)
            {
                yield return code;
                if (code.opcode == OpCodes.Ldfld && code.operand is FieldInfo field &&
                    field.DeclaringType.FullName == Muscle && field.Name == "TimeToSleep" && field.FieldType == typeof(float))
                {
                    matches++;
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ModLimits), nameof(MuscleSleep)));
                }
                if (code.opcode == OpCodes.Nop) continue;
                var method = code.operand as MethodInfo;
                if (pending > 0 && code.opcode == OpCodes.Callvirt && method?.Name == "get_Value" &&
                    method.DeclaringType == typeof(ConfigEntry<int>))
                {
                    matches++;
                    yield return new CodeInstruction(OpCodes.Ldc_I4, pending);
                    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(ModLimits), nameof(RagdollLimit)));
                }
                pending = 0;
                if (method?.DeclaringType.FullName != "VisceralCombat.VisceralEntry") continue;
                if (method.Name == "get_RagdollMaxDistance") pending = 15;
                if (method.Name == "get_RagdollSleepTime") pending = 3;
            }
            if (matches == 0) throw new MissingMemberException("Visceral Combat ragdoll read");
        }

        static float OrbitDistance(float value, float limit) => orbitActive && value > limit ? limit : value;
        static float MuscleSleep(float value) => visceralActive && value > 3f ? 3f : value;
        static int RagdollLimit(int value, int limit) => visceralActive && value > limit ? limit : value;

        public void Apply(bool useOrbit, bool useVisceral)
        {
            bool enableOrbit = useOrbit && orbit != null;
            bool enableVisceral = useVisceral && visceral != null;
            if (orbitActive == enableOrbit && visceralActive == enableVisceral) return;
            orbitActive = enableOrbit;
            visceralActive = enableVisceral;
            log($"Streets limits: ORBIT={orbitActive}, Visceral Combat={visceralActive}");
        }

        void Remove(Harmony owner)
        {
            try { owner?.UnpatchSelf(); }
            catch (Exception error) { log($"Optional hook cleanup: {error.Message}"); }
        }

        public void Dispose()
        {
            Apply(false, false);
            Remove(orbit);
            Remove(visceral);
        }
    }
}
