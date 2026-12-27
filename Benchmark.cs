using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Unity.Profiling;
using UnityEngine;

namespace StreetsLite
{
    // Symmetric order reduces bias from a steady change in raid load.
    internal sealed class Benchmark : IDisposable
    {
        const double Warmup = 3;
        const double Duration = 6;
        readonly Sample[] samples = { new Sample(), new Sample(), new Sample(), new Sample() };
        readonly FrameTiming[] timing = new FrameTiming[1];
        readonly bool captureTimings = FrameTimingManager.IsFeatureEnabled();
        readonly Group groups;
        readonly bool gpu;
        ProfilerRecorder draws;
        ulong lastTime;
        int phase;
        double elapsed;

        public Benchmark(Group groups, bool gpu)
        {
            this.groups = groups;
            this.gpu = gpu;
            try { draws = ProfilerRecorder.StartNew(ProfilerCategory.Render, "Draw Calls Count", 1); }
            catch (InvalidOperationException) { draws = default; }
            catch (ArgumentException) { draws = default; }
        }

        public bool Matches(Group selected, bool graphics) => groups == selected && gpu == graphics;
        public Group VisibleSetting => phase == 1 || phase == 2 ? groups & ~Group.Debris : groups;

        public bool Step()
        {
            double delta = Time.unscaledDeltaTime;
            if (captureTimings) FrameTimingManager.CaptureFrameTimings();
            elapsed += delta;
            if (elapsed - delta < Warmup || delta <= 0) return false;
            var sample = samples[phase];
            sample.Frames.Add(delta * 1000);
            if (draws.Valid && draws.Count > 0) sample.Draws.Add(draws.LastValue);
            if (captureTimings && FrameTimingManager.GetLatestTimings(1, timing) > 0 &&
                timing[0].frameStartTimestamp != lastTime)
            {
                lastTime = timing[0].frameStartTimestamp;
                sample.Main.Add(timing[0].cpuMainThreadFrameTime);
                sample.Render.Add(timing[0].cpuRenderThreadFrameTime);
                sample.Gpu.Add(timing[0].gpuFrameTime);
            }
            if (elapsed < Warmup + Duration) return false;
            elapsed = 0;
            phase++;
            return phase == samples.Length;
        }

        public string Save()
        {
            var report = new StringBuilder("phase,hideClutter,groups,reduceEffects,frames,avgFPS,p99FrameMs,avgMainMs,avgRenderMs,avgGpuMs,avgDrawCalls");
            for (int i = 0; i < samples.Length; i++)
            {
                var sample = samples[i];
                sample.Frames.Sort();
                double total = 0;
                foreach (double value in sample.Frames) total += value;
                int count = sample.Frames.Count;
                double p99 = sample.Frames[(int)Math.Ceiling(count * 0.99) - 1];
                report.AppendLine();
                report.AppendFormat(CultureInfo.InvariantCulture,
                    "{0},{1},{2},{3},{4},{5:F2},{6:F2},{7},{8},{9},{10}",
                    i + 1, i == 0 || i == 3, groups.ToString().Replace(", ", "+"), gpu,
                    count, count * 1000 / total, p99, sample.Main, sample.Render, sample.Gpu, sample.Draws);
            }
            string directory = Path.Combine(BepInEx.Paths.BepInExRootPath, "StreetsLite");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".csv");
            File.WriteAllText(path, report.ToString());
            return path;
        }

        public void Dispose()
        {
            if (draws.Valid) draws.Dispose();
        }

        sealed class Sample
        {
            public readonly List<double> Frames = new List<double>(1024);
            public readonly Average Main = new Average();
            public readonly Average Render = new Average();
            public readonly Average Gpu = new Average();
            public readonly Average Draws = new Average();
        }

        // Release players can omit profiler counters. Empty fields mean unavailable.
        sealed class Average
        {
            double sum;
            int count;
            public void Add(double value)
            {
                if (value <= 0 || double.IsNaN(value) || double.IsInfinity(value)) return;
                sum += value;
                count++;
            }
            public override string ToString() => count == 0 ? "" : (sum / count).ToString("F2", CultureInfo.InvariantCulture);
        }
    }
}
