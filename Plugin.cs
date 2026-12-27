using System;
using BepInEx;
using BepInEx.Configuration;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace StreetsLite
{
    [BepInPlugin("extrave.streetslite", "StreetsLite 街区优化", "0.4.0")]
    [BepInProcess("EscapeFromTarkov.exe")]
    public sealed class Plugin : BaseUnityPlugin
    {
        static ConfigEntry<bool> master;
        ConfigEntry<bool> graphics, bottles, litter, road;
        ConfigEntry<bool> orbit, visceral, lod;
        readonly ModLimits limits = new ModLimits();
        ConfigEntry<float> budget, flySpeed;
        ConfigEntry<bool> vegetation, particles, allowFlight;
        ConfigEntry<bool> wind, reflections, backdrop;
        ConfigEntry<int> mipLevel;
        static ConfigEntry<int> botCap;
        readonly Harmony spawnHooks = new Harmony("extrave.streetslite.spawn");
        int peakAI;
        ConfigEntry<float> bottleRange;
        Surfaces surfaces;
        EnvironmentOverrides environment;
        Flight flight;
        ConfigEntry<bool> measure;
        Benchmark benchmark;
        Group configured;
        readonly GraphicsOverrides effects = new GraphicsOverrides();
        Clutter clutter;
        GameWorld current;
        GameWorld disposed;
        float nextPoll;

        void Awake()
        {
            master = Config.Bind("街区", "总开关", true, "仅在塔科夫街区生效。关闭时撤销画面和可选模组限制。");
            orbit = Config.Bind("模组联动", "ORBIT 休眠距离限制", true,
                "仅在 ORBIT 已启用休眠时生效。休眠、普通唤醒、敌对唤醒、开镜唤醒最远分别为 150、120、60、300 米。保留更短的距离。");
            visceral = Config.Bind("模组联动", "Visceral Combat 尸体物理限制", true,
                "主动布娃娃触发距离最多 15 米，休眠等待最多 3 秒。已开始的等待沿用启动时的值。");
            lod = Config.Bind("街区", "缩短模型细节距离", true, "临时将 Unity LOD Bias 限制到 1，已有更低值优先。");
            graphics = Config.Bind("街区", "降低特效", true, "关闭 Unity 实时阴影、接触阴影、实时反射探针、软粒子、环境光遮蔽及泛光。");
            bottles = Config.Bind("杂物", "瓶罐和杯子", true, "限制装饰瓶罐及小餐具的显示距离。");
            bottleRange = Config.Bind("杂物", "瓶罐可见距离", 2f, new ConfigDescription(
                "单位米。设为 0 时始终隐藏。", new AcceptableValueRange<float>(0f, 15f)));
            litter = Config.Bind("杂物", "零散垃圾", true, "隐藏小张纸片、碎玻璃、烟头等装饰。");
            road = Config.Bind("杂物", "地面垃圾", true, "隐藏路面垃圾、碎砖、石膏和垃圾堆等装饰物。");
            backdrop = Config.Bind("街区", "隐藏远景建筑", true, "隐藏地图外背景楼群和天际线模型。");
            wind = Config.Bind("街区", "关闭植被风动", true, "停止树枝、树叶和草地风动。");
            reflections = Config.Bind("街区", "关闭反射", true, "关闭环境探针，压低金属、玻璃与水面的材质反射和高光。");
            botCap = Config.Bind("性能测试", "街区 AI 上限", 0, new ConfigDescription(
                "0 跟随游戏。大于 0 时包括已计入刷怪器的护航和首领，下局生效。", new AcceptableValueRange<int>(0, 80)));
            if (botCap.Value > 0)
            {
                spawnHooks.Patch(AccessTools.Method(typeof(BotsController), "SetSettings"),
                    new HarmonyMethod(typeof(Plugin), nameof(ApplyBotLimit)));
                spawnHooks.Patch(AccessTools.Method(typeof(BotSpawner), "TryToSpawnInZoneInner"),
                    new HarmonyMethod(typeof(Plugin), nameof(CheckWaveLimit)));
            }
            mipLevel = Config.Bind("街区", "贴图降级", 3, new ConfigDescription(
                "0 为游戏设置，3 和 4 另对常用环境材质使用最长边 64 和 32 像素的贴图副本。",
                new AcceptableValueRange<int>(0, 4)));
            budget = Config.Bind("杂物", "每帧扫描预算", 0.8f, new ConfigDescription(
                "单位毫秒。按批次检查，单次引擎查询可能超过预算。", new AcceptableValueRange<float>(0.2f, 4f)));
            measure = Config.Bind("性能测试", "杂物对照测试", false,
                "进街区后勾选并关闭菜单，固定视角约 36 秒。自动切换杂物显示并复原，结果保存到 BepInEx/StreetsLite。取消勾选可中止。");
            measure.Value = false;
            vegetation = Config.Bind("街区", "隐藏草丛", true, "关闭地形细节、GPU 实例草和装饰灌木。");
            particles = Config.Bind("街区", "隐藏粒子", true, "隐藏粒子渲染、雪花与雨滴。");
            allowFlight = Config.Bind("性能测试", "F4 本体飞行", false, "F4 起飞或落地。WASD 平移，空格升，左 Ctrl 降，左 Shift 加速。");
            flySpeed = Config.Bind("性能测试", "飞行速度", 12f, new ConfigDescription(
                "米每秒，左 Shift 三倍速。", new AcceptableValueRange<float>(1f, 50f)));
            environment = new EnvironmentOverrides(message => Logger.LogInfo(message));
            surfaces = new Surfaces(message => Logger.LogInfo(message));
            flight = new Flight(message => Logger.LogInfo(message));
            clutter = new Clutter(message => Logger.LogInfo(message));
            Logger.LogInfo("StreetsLite ready for TarkovStreets");
        }

        void Start() => limits.Install(message => Logger.LogInfo(message));

        void Update()
        {
            try
            {
                if (Time.unscaledTime >= nextPoll)
                {
                    nextPoll = Time.unscaledTime + 0.75f;
                    Poll();
                }
                if (current)
                {
                    surfaces.Tick();
                    if (current.MainPlayer && current.MainPlayer.MovementContext != null)
                        clutter.UpdateDistance(current.MainPlayer.MovementContext.TransformPosition, bottleRange.Value);
                    clutter.Tick(budget.Value);
                    if (measure.Value || benchmark != null) RunBenchmark();
                }
                else if (measure.Value) measure.Value = false;
            }
            catch (Exception error)
            {
                Logger.LogError(error);
                enabled = false;
            }
        }

        void LateUpdate()
        {
            if (!current) return;
            try { flight.Tick(current.MainPlayer, master.Value && allowFlight.Value, flySpeed.Value); }
            catch (Exception error)
            {
                Logger.LogError(error);
                flight.Stop(true);
            }
        }

        void Poll()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            if (!world || world != disposed) disposed = null;
            bool streets = world && world != disposed && world.MainPlayer && IsStreets(world);
            if (!ReferenceEquals(current, null) && (!streets || world != current || !master.Value))
                Leave(land: streets && world == current);
            if (!streets || !master.Value) return;
            if (world.AllAlivePlayersList != null)
            {
                int count = 0;
                foreach (var actor in world.AllAlivePlayersList)
                    if (actor && actor.IsAI) count++;
                if (count > peakAI)
                {
                    peakAI = count;
                    Logger.LogInfo($"Streets AI observed peak={peakAI}");
                }
            }
            if (!current)
            {
                current = world;
                GameWorld.OnDispose += WorldDisposed;
                clutter.Begin();
                Logger.LogInfo("Entered TarkovStreets");
            }

            limits.Apply(orbit.Value, visceral.Value);
            effects.LimitDetail(lod.Value);
            if (graphics.Value) effects.Apply();
            else effects.Restore();
            environment.Apply(vegetation.Value, particles.Value);
            environment.SetWindSuppression(wind.Value);
            surfaces.Apply(mipLevel.Value, reflections.Value, wind.Value);
            Group groups = Group.None;
            if (bottles.Value) groups |= Group.Bottles;
            if (litter.Value) groups |= Group.Litter;
            if (road.Value) groups |= Group.Road;
            if (vegetation.Value) groups |= Group.Vegetation;
            if (backdrop.Value) groups |= Group.Backdrop;
            configured = groups;
            if (benchmark == null) clutter.SetGroups(configured);
        }

        void RunBenchmark()
        {
            try
            {
                if (!measure.Value || (configured & Group.Debris) == Group.None || !Application.isFocused)
                {
                    StopBenchmark();
                    return;
                }
                if (benchmark == null)
                {
                    if (!clutter.Ready || surfaces.Busy) return;
                    benchmark = new Benchmark(configured, graphics.Value);
                    Logger.LogInfo("Clutter benchmark started");
                    return;
                }
                if (!benchmark.Matches(configured, graphics.Value) || !clutter.Ready)
                {
                    StopBenchmark();
                    return;
                }
                if (benchmark.Step())
                {
                    Logger.LogInfo("Clutter benchmark saved: " + benchmark.Save());
                    StopBenchmark();
                    return;
                }
                clutter.SetGroups(benchmark.VisibleSetting);
            }
            catch (Exception error)
            {
                Logger.LogError(error);
                StopBenchmark();
            }
        }

        void StopBenchmark()
        {
            benchmark?.Dispose();
            benchmark = null;
            measure.Value = false;
            clutter.SetGroups(configured);
        }

        static int CurrentLimit()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            return master.Value && world && IsStreets(world) ? botCap.Value : 0;
        }

        static void ApplyBotLimit(ref int maxCount)
        {
            int limit = CurrentLimit();
            if (limit > 0 && maxCount > 0) maxCount = limit;
        }

        // Fika can use its global preset and escort spawns can raise MaxBots temporarily.
        // Route excess waves through EFT's existing delay queue, including forced waves.
        static void CheckWaveLimit(BotSpawner __instance, int count, ref bool withCheckMinMax, ref bool forcedSpawn)
        {
            int limit = CurrentLimit();
            if (limit <= 0) return;
            if (__instance.MaxBots != limit) __instance.MaxBots = limit;
            if (__instance.AllBotsWithLoaded + count <= limit) return;
            withCheckMinMax = true;
            forcedSpawn = false;
        }

        static bool IsStreets(GameWorld world)
        {
            string location = world.LocationId;
            if (string.IsNullOrEmpty(location) && world.MainPlayer) location = world.MainPlayer.Location;
            return string.Equals(location, "TarkovStreets", StringComparison.OrdinalIgnoreCase);
        }

        void WorldDisposed()
        {
            disposed = current;
            Leave();
        }

        void OnDestroy()
        {
            limits.Dispose();
            spawnHooks.UnpatchSelf();
            environment?.Unpatch();
        }

        void OnDisable()
        {
            try { flight?.Stop(true); }
            finally { Leave(); }
        }

        void Leave(bool land = false)
        {
            limits.Apply(false, false);
            effects.LimitDetail(false);
            if (ReferenceEquals(current, null)) return;
            GameWorld.OnDispose -= WorldDisposed;
            current = null;
            peakAI = 0;
            configured = Group.None;
            if (benchmark != null || measure.Value) StopBenchmark();
            try { flight.Stop(land); }
            finally
            {
                try { surfaces.Restore(); }
                finally
                {
                    environment.Restore();
                    effects.Restore();
                    clutter.End();
                }
            }
            Logger.LogInfo("StreetsLite restored");
        }
    }
}
