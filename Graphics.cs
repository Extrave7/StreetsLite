using System.Collections.Generic;
using PostEffects;
using UnityEngine;

namespace StreetsLite
{
    internal sealed class GraphicsOverrides
    {
        readonly HashSet<Behaviour> disabled = new HashSet<Behaviour>();
        readonly HashSet<PrismEffects> bloom = new HashSet<PrismEffects>();
        readonly HashSet<PrismEffects> ao = new HashSet<PrismEffects>();
        ShadowQuality shadows;
        bool reflections;
        bool softParticles;
        bool active;
        float? originalLod;

        public void LimitDetail(bool enabled)
        {
            float current = QualitySettings.lodBias;
            if (enabled && current > 1f)
            {
                originalLod = current;
                QualitySettings.lodBias = 1f;
            }
            else if (!enabled || current < 1f)
            {
                if (originalLod.HasValue && current == 1f) QualitySettings.lodBias = originalLod.Value;
                originalLod = null;
            }
        }

        public void Apply()
        {
            if (!active)
            {
                shadows = QualitySettings.shadows;
                reflections = QualitySettings.realtimeReflectionProbes;
                softParticles = QualitySettings.softParticles;
                active = true;
            }
            if (QualitySettings.shadows != ShadowQuality.Disable)
                QualitySettings.shadows = ShadowQuality.Disable;
            if (QualitySettings.realtimeReflectionProbes) QualitySettings.realtimeReflectionProbes = false;
            if (QualitySettings.softParticles) QualitySettings.softParticles = false;

            foreach (var camera in Camera.allCameras)
            {
                if (camera.cameraType != CameraType.Game) continue;
                Disable(camera.GetComponent<ContactShadows>());
                Disable(camera.GetComponent<HBAO_Core>());
                Disable(camera.GetComponent<PrismSSAO>());
                Disable(camera.GetComponent<UltimateBloom>());
                // Prism also handles exposure, night vision and damage effects.
                var prism = camera.GetComponent<PrismEffects>();
                if (!prism || !prism.enabled) continue;
                if (prism.useBloom)
                {
                    bloom.Add(prism);
                    prism.useBloom = false;
                }
                if (prism.useAmbientObscurance)
                {
                    ao.Add(prism);
                    prism.useAmbientObscurance = false;
                }
            }
        }

        void Disable(Behaviour effect)
        {
            if (!effect || !effect.enabled) return;
            disabled.Add(effect);
            effect.enabled = false;
        }

        public void Restore()
        {
            if (!active) return;
            active = false;
            if (QualitySettings.shadows == ShadowQuality.Disable) QualitySettings.shadows = shadows;
            if (reflections) QualitySettings.realtimeReflectionProbes = true;
            if (softParticles) QualitySettings.softParticles = true;
            foreach (var effect in disabled)
                if (effect) effect.enabled = true;
            foreach (var prism in bloom)
                if (prism) prism.useBloom = true;
            foreach (var prism in ao)
                if (prism) prism.useAmbientObscurance = true;
            disabled.Clear();
            bloom.Clear();
            ao.Clear();
        }
    }
}
