using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace StreetsLite
{
    internal sealed class Surfaces
    {
        static readonly HashSet<string> ReflectionProperties = new HashSet<string>
        {
            "_ReflectColor", "_ReflectionColor", "_GlobalReflectionStrength", "_ReflectionStrength",
            "_SpecColor", "_SpecularColor", "_Specular", "_Specularness", "_SpecVals", "_Glossness",
            "_AdditionalCubemapReflection", "_AdditionalReflection", "_AdditionalReflectionStrength",
            "_SunReflectionStrength", "_FresnelIntensity", "_FresAdd", "_CubemapColor", "_reflectivity",
            "_WetDropSpecular", "_WetDropGlossness", "_DropsSpec", "_SpecularHighlights", "_GlossyReflections",
            "_Metallic", "_Smoothness", "_Gloss", "_Glossiness", "_SpecSmoothness", "_Cube", "_CubeTex",
            "_ReflectionTex", "_Smoothness0", "_Smoothness1", "_Smoothness2", "_Smoothness3",
            "_Specular0", "_Specular1", "_Specular2", "_Metallic0", "_Metallic1", "_Metallic2", "_Metallic3"
        };
        static readonly HashSet<string> WindProperties = new HashSet<string>
        {
            "_WindWavesOn", "_WindWaveSway", "_WindIdleSway", "_WindQuality", "_DetailWindAmp"
        };

        struct Property
        {
            public int Id;
            public UnityEngine.Rendering.ShaderPropertyType Type;
            public Texture Replacement;
            public bool Downsample;
        }

        struct Change
        {
            public Material Material;
            public Property Property;
            public Vector4 Value;
            public Texture Texture;

            public void Write(bool restore)
            {
                if (!Material) return;
                int id = Property.Id;
                switch (Property.Type)
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        Material.SetTexture(id, restore ? Texture : Property.Replacement);
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        Material.SetColor(id, restore ? (Color)Value : Color.clear);
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector:
                        Material.SetVector(id, restore ? Value : Vector4.zero);
                        break;
                    default:
                        Material.SetFloat(id, restore ? Value.x : 0f);
                        break;
                }
            }
        }

        readonly Action<string> log;
        readonly Dictionary<Shader, List<Property>> plans = new Dictionary<Shader, List<Property>>();
        readonly HashSet<Material> seen = new HashSet<Material>();
        readonly Dictionary<Texture2D, RenderTexture> reduced = new Dictionary<Texture2D, RenderTexture>();
        readonly List<Change> changes = new List<Change>();
        readonly List<Action> resetWater = new List<Action>();
        readonly HashSet<object> waters = new HashSet<object>();
        readonly HashSet<ReflectionProbe> probes = new HashSet<ReflectionProbe>();
        Material[] pending;
        int index;
        float rescan;
        Cubemap black;
        float oldIntensity;
        int originalLimit, appliedLimit;
        bool reflections, wind;
        public bool Busy => pending != null;

        public Surfaces(Action<string> logger) => log = logger;

        public void Apply(int limit, bool reduceReflections, bool freezeWind)
        {
            if (reflections != reduceReflections || wind != freezeWind || appliedLimit != limit)
            {
                ResetMaterials();
                SetLimit(limit);
                reflections = reduceReflections;
                wind = freezeWind;
                if (!wind && !reflections && limit < 3) return;
                if (reflections)
                {
                    oldIntensity = RenderSettings.reflectionIntensity;
                    black = new Cubemap(1, TextureFormat.RGBA32, false);
                    for (int side = 0; side < 6; side++) black.SetPixel((CubemapFace)side, 0, 0, Color.black);
                    black.Apply();
                }
                SceneManager.sceneLoaded += SceneLoaded;
                Collect();
                rescan = Time.unscaledTime + 12f;
            }
            if (reflections && RenderSettings.reflectionIntensity != 0f) RenderSettings.reflectionIntensity = 0f;
            if ((wind || reflections || appliedLimit >= 3) && pending == null && Time.unscaledTime >= rescan)
            {
                Collect();
                rescan = float.PositiveInfinity;
            }
        }

        void SetLimit(int level)
        {
            if (level == appliedLimit) return;
            if (appliedLimit == 0) originalLimit = QualitySettings.globalTextureMipmapLimit;
            int value = level == 0 ? originalLimit : Math.Max(originalLimit, level);
            if (QualitySettings.globalTextureMipmapLimit != value) QualitySettings.globalTextureMipmapLimit = value;
            appliedLimit = level;
            log($"Texture mip limit={QualitySettings.globalTextureMipmapLimit}, original={originalLimit}");
        }

        void SceneLoaded(Scene scene, LoadSceneMode mode) => rescan = Time.unscaledTime + 2f;

        void Collect()
        {
            pending = Resources.FindObjectsOfTypeAll<Material>();
            index = 0;
            if (!reflections) return;
            foreach (var probe in Object.FindObjectsOfType<ReflectionProbe>(true))
            {
                if (!probe.enabled) continue;
                probes.Add(probe);
                probe.enabled = false;
            }
            // The older water passes rebuild their material from these fields every frame.
            foreach (var water in Object.FindObjectsOfType<WaterForSSR>(true))
            {
                if (!waters.Add(water)) continue;
                var color = water.ReflectionColor;
                float fresnel = water.FresnelIntensity;
                float low = water.AdditionalCubemapReflectionMinWetting;
                float high = water.AdditionalCubemapReflectionMaxWetting;
                resetWater.Add(() => {
                    if (!water) return;
                    water.ReflectionColor = color;
                    water.FresnelIntensity = fresnel;
                    water.AdditionalCubemapReflectionMinWetting = low;
                    water.AdditionalCubemapReflectionMaxWetting = high;
                });
                water.ReflectionColor = Color.clear;
                water.FresnelIntensity = 0f;
                water.AdditionalCubemapReflectionMinWetting = 0f;
                water.AdditionalCubemapReflectionMaxWetting = 0f;
            }
            foreach (var water in Object.FindObjectsOfType<WaterForSSRv2>(true))
            {
                if (!waters.Add(water)) continue;
                var color = water.ReflectionColor;
                float fresnel = water.FresnelIntensity;
                float low = water.AdditionalCubemapReflectionMinWetting;
                float high = water.AdditionalCubemapReflectionMaxWetting;
                resetWater.Add(() => {
                    if (!water) return;
                    water.ReflectionColor = color;
                    water.FresnelIntensity = fresnel;
                    water.AdditionalCubemapReflectionMinWetting = low;
                    water.AdditionalCubemapReflectionMaxWetting = high;
                });
                water.ReflectionColor = Color.clear;
                water.FresnelIntensity = 0f;
                water.AdditionalCubemapReflectionMinWetting = 0f;
                water.AdditionalCubemapReflectionMaxWetting = 0f;
            }
            foreach (var water in Object.FindObjectsOfType<WaterSSR.WaterForSSRv3>(true))
            {
                var settings = water.Settings;
                if (settings == null || !waters.Add(settings)) continue;
                var color = settings.ReflectionColor;
                float fresnel = settings.FresnelIntensity;
                float low = settings.AdditionalCubemapReflectionMinWetting;
                float high = settings.AdditionalCubemapReflectionMaxWetting;
                resetWater.Add(() => {
                    settings.ReflectionColor = color;
                    settings.FresnelIntensity = fresnel;
                    settings.AdditionalCubemapReflectionMinWetting = low;
                    settings.AdditionalCubemapReflectionMaxWetting = high;
                    settings.IsDirty = true;
                });
                settings.ReflectionColor = Color.clear;
                settings.FresnelIntensity = 0f;
                settings.AdditionalCubemapReflectionMinWetting = 0f;
                settings.AdditionalCubemapReflectionMaxWetting = 0f;
                settings.IsDirty = true;
            }
        }

        List<Property> Plan(Shader shader)
        {
            if (plans.TryGetValue(shader, out var properties)) return properties;
            properties = new List<Property>();
            plans.Add(shader, properties);
            string name = shader.name.ToLowerInvariant();
            if (name.Contains("optic") || name.Contains("collimator") || name.Contains("weapon") ||
                name.Contains("scope") || name.Contains("visor") || name.Contains("ui/") ||
                name.Contains("textmeshpro") || name.Contains("_icon")) return properties;
            bool scenery = appliedLimit >= 3 && (name.StartsWith("p0/") || name.StartsWith("gpuinstancer/p0/") ||
                name.StartsWith("terrain/") || name.StartsWith("vertex paint/") || name.StartsWith("eft/road") ||
                name.StartsWith("rainyshaders/") || name.StartsWith("standard"));
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string key = shader.GetPropertyName(i);
                if (scenery && (key == "_MainTex" || key == "_MainTex2" || key == "_Splat0" ||
                    key == "_Splat1" || key == "_Splat2" || key == "_Splat3" || key == "_DetailAlbedoMap") &&
                    shader.GetPropertyType(i) == UnityEngine.Rendering.ShaderPropertyType.Texture &&
                    shader.GetPropertyTextureDimension(i) == UnityEngine.Rendering.TextureDimension.Tex2D)
                {
                    properties.Add(new Property { Id = shader.GetPropertyNameId(i), Type = shader.GetPropertyType(i), Downsample = true });
                    continue;
                }
                if (!(wind && WindProperties.Contains(key)) && !(reflections && ReflectionProperties.Contains(key))) continue;
                var prop = new Property { Id = shader.GetPropertyNameId(i), Type = shader.GetPropertyType(i) };
                if (prop.Type == UnityEngine.Rendering.ShaderPropertyType.Texture)
                {
                    if (shader.GetPropertyTextureDimension(i) == UnityEngine.Rendering.TextureDimension.Cube) prop.Replacement = black;
                    else if (key == "_ReflectionTex") prop.Replacement = Texture2D.blackTexture;
                    else continue;
                }
                properties.Add(prop);
            }
            return properties;
        }

        // GPU-only copy. Shared materials using the same source share one small texture.
        RenderTexture Downsample(Texture2D source)
        {
            if (!source) return null;
            if (reduced.TryGetValue(source, out var cached)) return cached;
            int size = appliedLimit == 3 ? 64 : 32;
            int longest = Math.Max(source.width, source.height);
            if (longest <= size) return null;
            var texture = new RenderTexture(Math.Max(1, source.width * size / longest),
                Math.Max(1, source.height * size / longest), 0, RenderTextureFormat.ARGB32)
            {
                filterMode = FilterMode.Point,
                wrapModeU = source.wrapModeU,
                wrapModeV = source.wrapModeV
            };
            var previous = RenderTexture.active;
            try
            {
                UnityEngine.Graphics.Blit(source, texture);
                reduced.Add(source, texture);
                return texture;
            }
            catch
            {
                Object.Destroy(texture);
                throw;
            }
            finally { RenderTexture.active = previous; }
        }

        public void Tick()
        {
            if (pending == null) return;
            int end = Math.Min(index + 256, pending.Length);
            int textureBudget = reduced.Count + 24;
            for (; index < end; index++)
            {
                if (reduced.Count >= textureBudget) break;
                var mat = pending[index];
                if (!mat || !mat.shader || !seen.Add(mat)) continue;
                foreach (var prop in Plan(mat.shader))
                {
                    var change = new Change { Material = mat, Property = prop };
                    switch (prop.Type)
                    {
                        case UnityEngine.Rendering.ShaderPropertyType.Texture:
                            change.Texture = mat.GetTexture(prop.Id);
                            if (prop.Downsample)
                            {
                                change.Property.Replacement = Downsample(change.Texture as Texture2D);
                                if (!change.Property.Replacement) continue;
                            }
                            break;
                        case UnityEngine.Rendering.ShaderPropertyType.Color:
                            change.Value = mat.GetColor(prop.Id);
                            break;
                        case UnityEngine.Rendering.ShaderPropertyType.Vector:
                            change.Value = mat.GetVector(prop.Id);
                            break;
                        default:
                            change.Value.x = mat.GetFloat(prop.Id);
                            break;
                    }
                    changes.Add(change);
                    change.Write(false);
                }
            }
            if (index < pending.Length) return;
            pending = null;
            log($"Surface properties={changes.Count}, water settings={waters.Count}, probes={probes.Count}, reduced textures={reduced.Count}");
        }

        void ResetMaterials()
        {
            SceneManager.sceneLoaded -= SceneLoaded;
            pending = null;
            foreach (var change in changes) change.Write(true);
            foreach (var texture in reduced.Values)
            {
                texture.Release();
                Object.Destroy(texture);
            }
            reduced.Clear();
            changes.Clear();
            plans.Clear();
            seen.Clear();
            foreach (var reset in resetWater) reset();
            resetWater.Clear();
            waters.Clear();
            foreach (var probe in probes) if (probe) probe.enabled = true;
            probes.Clear();
            if (reflections) RenderSettings.reflectionIntensity = oldIntensity;
            if (black) Object.Destroy(black);
            wind = reflections = false;
        }

        public void Restore()
        {
            ResetMaterials();
            SetLimit(0);
        }
    }
}
