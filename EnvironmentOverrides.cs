using System;
using System.Collections.Generic;
using GPUInstancer;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace StreetsLite
{
    internal sealed class EnvironmentOverrides
    {
        readonly Action<string> log;
        readonly Dictionary<Terrain, float> terrainDistances = new Dictionary<Terrain, float>();
        readonly Dictionary<GPUInstancerPrototype, Vector3> distances = new Dictionary<GPUInstancerPrototype, Vector3>();
        readonly HashSet<Renderer> hidden = new HashSet<Renderer>();
        readonly HashSet<Behaviour> disabled = new HashSet<Behaviour>();
        static bool particles;
        static bool freezeWind;
        readonly Dictionary<WindZone, Vector4> windZones = new Dictionary<WindZone, Vector4>();
        readonly Harmony hooks = new Harmony("extrave.streetslite.particles");
        float scanAt;

        public EnvironmentOverrides(Action<string> logger)
        {
            log = logger;
            // The custom indirect renderer bypasses ParticleSystemRenderer entirely.
            Patch(typeof(AbsolutDecals.MBOITParticlesManager), "RenderParticles");
            Patch(typeof(ParticleSystemAdapter), "Emit");
            Patch(typeof(EFT.Particles.BasicParticleSystemMediator), "Emit");
            Patch(typeof(MyParticleSystem), "Play");
            Patch(typeof(EFT.Weather.WindController), "ApplyWindToPlants", nameof(PlantWind));
            Patch(typeof(EFT.Weather.WindCalculator), "SetupFoliage", nameof(AnimateWind));
            Patch(typeof(EFT.Weather.WindCalculator), "SetupImpostors", nameof(AnimateWind));
        }

        void Patch(Type type, string methodName, string prefixName = nameof(RenderParticles))
        {
            var prefix = new HarmonyMethod(typeof(EnvironmentOverrides), prefixName);
            foreach (var method in AccessTools.GetDeclaredMethods(type))
            {
                if (method.Name != methodName || method.ReturnType != typeof(void)) continue;
                try { hooks.Patch(method, prefix); }
                catch (Exception e) { log($"Hook unavailable: {type.Name}.{methodName} {e.Message}"); }
            }
        }

        static bool RenderParticles() => !particles;
        static bool AnimateWind() => !freezeWind;
        static void PlantWind(ref Vector2 __0)
        {
            if (freezeWind) __0 = Vector2.zero;
        }

        public void SetWindSuppression(bool enabled)
        {
            if (freezeWind == enabled) return;
            freezeWind = enabled;
            if (enabled)
            {
                foreach (var zone in Object.FindObjectsOfType<WindZone>(true))
                {
                    windZones[zone] = new Vector4(zone.windMain, zone.windTurbulence,
                        zone.windPulseMagnitude, zone.windPulseFrequency);
                    zone.windMain = zone.windTurbulence = zone.windPulseMagnitude = zone.windPulseFrequency = 0;
                }
                foreach (var controller in Object.FindObjectsOfType<EFT.Weather.WindController>())
                    controller.ApplyWindToPlants(Vector2.zero);
                log($"Vegetation wind suppressed, wind zones={windZones.Count}");
            }
            else
            {
                foreach (var pair in windZones)
                {
                    if (!pair.Key) continue;
                    pair.Key.windMain = pair.Value.x;
                    pair.Key.windTurbulence = pair.Value.y;
                    pair.Key.windPulseMagnitude = pair.Value.z;
                    pair.Key.windPulseFrequency = pair.Value.w;
                }
                windZones.Clear();
            }
        }

        public void Unpatch() => hooks.UnpatchSelf();

        public void Apply(bool vegetation, bool hideParticles)
        {
            if (vegetation) HideVegetation();
            else RestoreVegetation();
            if (!hideParticles)
            {
                RestoreParticles();
                return;
            }
            if (!particles)
            {
                particles = true;
                SceneManager.sceneLoaded += OnLoaded;
                HideParticles();
                // Include pooled effects created late in the raid loading sequence.
                scanAt = Time.unscaledTime + 8f;
            }
            else if (Time.unscaledTime >= scanAt)
            {
                HideParticles();
                scanAt = float.PositiveInfinity;
            }
        }

        void OnLoaded(Scene scene, LoadSceneMode mode) => scanAt = Time.unscaledTime + 2f;

        void HideParticles()
        {
            foreach (var renderer in Object.FindObjectsOfType<ParticleSystemRenderer>(true))
                Hide(renderer);
            foreach (var snow in Object.FindObjectsOfType<SnowFlakes>(true))
                foreach (var mesh in snow.GetComponentsInChildren<MeshRenderer>(true)) Hide(mesh);
            foreach (var rain in Object.FindObjectsOfType<RainFallDrops>(true))
                foreach (var mesh in rain.GetComponentsInChildren<MeshRenderer>(true)) Hide(mesh);
            foreach (var drops in Object.FindObjectsOfType<RainScreenDrops>(true))
            {
                if (!drops.enabled) continue;
                disabled.Add(drops);
                drops.enabled = false;
            }
            log($"FX hidden={hidden.Count}, terrain={terrainDistances.Count}, vegetation prototypes={distances.Count}");
        }

        void Hide(Renderer renderer)
        {
            if (renderer.forceRenderingOff) return;
            hidden.Add(renderer);
            renderer.forceRenderingOff = true;
        }

        void HideVegetation()
        {
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (!terrain || terrain.detailObjectDistance <= 0f) continue;
                if (!terrainDistances.ContainsKey(terrain)) terrainDistances.Add(terrain, terrain.detailObjectDistance);
                terrain.detailObjectDistance = 0f;
            }
            // Disabling the manager itself releases buffers that other systems still reference.
            if (GPUInstancerManager.activeManagerList == null) return;
            foreach (var manager in GPUInstancerManager.activeManagerList)
            {
                if (!manager || manager.prototypeList == null) continue;
                foreach (var prototype in manager.prototypeList)
                {
                    if (!prototype) continue;
                    if (!distances.ContainsKey(prototype))
                    {
                        if (!(manager is GPUInstancerDetailManager) && !IsBrush(prototype)) continue;
                        distances.Add(prototype, new Vector3(prototype.maxDistance, prototype.maxDistanceOptic,
                                                           prototype.shadowDistance));
                    }
                    prototype.maxDistance = 0f;
                    prototype.maxDistanceOptic = 0f;
                    prototype.shadowDistance = 0f;
                }
            }
        }

        static bool IsBrush(GPUInstancerPrototype prototype)
        {
            var name = prototype.prefabObject ? prototype.prefabObject.name : prototype.name;
            return name.IndexOf("bush", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("grass", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("shrub", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("fern", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   name.IndexOf("hedge", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void RestoreVegetation()
        {
            foreach (var pair in terrainDistances)
                if (pair.Key) pair.Key.detailObjectDistance = pair.Value;
            terrainDistances.Clear();
            foreach (var pair in distances)
            {
                if (!pair.Key) continue;
                pair.Key.maxDistance = pair.Value.x;
                pair.Key.maxDistanceOptic = pair.Value.y;
                pair.Key.shadowDistance = pair.Value.z;
            }
            distances.Clear();
        }

        void RestoreParticles()
        {
            if (!particles) return;
            particles = false;
            SceneManager.sceneLoaded -= OnLoaded;
            foreach (var renderer in hidden)
                if (renderer) renderer.forceRenderingOff = false;
            hidden.Clear();
            foreach (var effect in disabled)
                if (effect) effect.enabled = true;
            disabled.Clear();
        }

        public void Restore()
        {
            SetWindSuppression(false);
            RestoreParticles();
            RestoreVegetation();
        }
    }
}
