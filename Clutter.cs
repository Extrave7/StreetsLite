using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using EFT;
using EFT.AssetsManager;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace StreetsLite
{
    [Flags]
    internal enum Group
    {
        None = 0, Bottles = 1, Litter = 2, Road = 4, Vegetation = 8, Backdrop = 16,
        Debris = Bottles | Litter | Road
    }

    internal sealed class Clutter
    {
        readonly HashSet<string> scenes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Group> names = new Dictionary<string, Group>(StringComparer.Ordinal);
        readonly Queue<Scene> pending = new Queue<Scene>();
        readonly Dictionary<int, List<Candidate>> scanned = new Dictionary<int, List<Candidate>>();
        readonly List<MeshRenderer> batch = new List<MeshRenderer>();
        // A cell exceeds the maximum 15 m visibility range, so only its eight neighbors can overlap.
        readonly Dictionary<(int x, int z), List<Candidate>> smallProps = new Dictionary<(int, int), List<Candidate>>();
        static (int x, int z) Cell(Vector3 point) => ((int)Math.Floor(point.x / 16), (int)Math.Floor(point.z / 16));
        Vector3 viewer;
        float rangeSquared;
        float nextDistanceCheck;
        readonly Action<string> log;
        IEnumerator<bool> work;
        bool reportPending;
        Group selected;
        public bool Ready => scanned.Count > 0 && pending.Count == 0 && work == null && !reportPending;

        // Leave renderer.enabled to the game's culling system and LOD groups.
        sealed class Candidate
        {
            public MeshRenderer Mesh;
            public Group Category;
            public bool Hidden;
            public Vector3 Center;
            public int SceneHandle;

            public void Apply(Group groups, Vector3 eye = default, float distanceSquared = 0)
            {
                bool hide = (groups & Category) != 0;
                if (hide && Category == Group.Bottles && distanceSquared > 0)
                    hide = (Center - eye).sqrMagnitude > distanceSquared;
                if (Hidden == hide || !Mesh) return;
                if (hide && Mesh.forceRenderingOff) return;
                Mesh.forceRenderingOff = hide;
                Hidden = hide;
            }
        }

        public Clutter(Action<string> logger)
        {
            log = logger;
            using (var reader = new StreamReader(typeof(Clutter).Assembly.GetManifestResourceStream("Catalog.tsv")))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    var pair = line.Split('\t');
                    if (pair[0] == "Scene") scenes.Add(pair[1]);
                    else names.Add(pair[1], (Group)Enum.Parse(typeof(Group), pair[0]));
                }
            }
        }

        public void Begin()
        {
            SceneManager.sceneLoaded += Enqueue;
            SceneManager.sceneUnloaded += Remove;
            for (int i = 0; i < SceneManager.sceneCount; ++i)
                Enqueue(SceneManager.GetSceneAt(i), LoadSceneMode.Additive);
        }

        void Enqueue(Scene scene, LoadSceneMode mode)
        {
            if (scenes.Contains(scene.name) && !scanned.ContainsKey(scene.handle))
            {
                scanned.Add(scene.handle, new List<Candidate>());
                pending.Enqueue(scene);
            }
        }

        void Remove(Scene scene)
        {
            if (!scanned.TryGetValue(scene.handle, out var objects)) return;
            foreach (var item in objects) item.Apply(Group.None);
            scanned.Remove(scene.handle);
            foreach (var cell in smallProps.Values) cell.RemoveAll(item => item.SceneHandle == scene.handle);
        }

        public void UpdateDistance(Vector3 position, float meters)
        {
            float threshold = meters * meters;
            if (threshold == rangeSquared && (Time.unscaledTime < nextDistanceCheck ||
                (viewer - position).sqrMagnitude < 0.01f)) return;
            var previous = Cell(viewer);
            bool wasVisible = rangeSquared > 0;
            viewer = position;
            rangeSquared = threshold;
            nextDistanceCheck = Time.unscaledTime + 0.1f;
            if ((selected & Group.Bottles) == 0) return;
            var current = Cell(position);
            if (wasVisible && (previous != current || threshold == 0)) UpdateNearby(previous);
            if (threshold > 0) UpdateNearby(current);
        }

        void UpdateNearby((int x, int z) cell)
        {
            for (int x = cell.x - 1; x <= cell.x + 1; ++x)
            for (int z = cell.z - 1; z <= cell.z + 1; ++z)
            {
                if (!smallProps.TryGetValue((x, z), out var items)) continue;
                foreach (var item in items) item.Apply(selected, viewer, rangeSquared);
            }
        }

        public void SetGroups(Group groups)
        {
            if (selected == groups) return;
            selected = groups;
            foreach (var objects in scanned.Values)
                foreach (var item in objects) item.Apply(groups, viewer, rangeSquared);
            reportPending = true;
        }

        public void Tick(double budgetMs)
        {
            if (selected == Group.None || (work == null && pending.Count == 0))
            {
                if (reportPending) Report();
                return;
            }
            long deadline = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * budgetMs / 1000);
            do
            {
                if (work == null) work = Scan(pending.Dequeue());
                if (!work.MoveNext())
                {
                    work.Dispose();
                    work = null;
                    batch.Clear();
                    reportPending = true;
                    if (pending.Count == 0) return;
                }
            } while (Stopwatch.GetTimestamp() < deadline);
        }

        IEnumerator<bool> Scan(Scene scene)
        {
            if (!scene.IsValid() || !scene.isLoaded || !scanned.TryGetValue(scene.handle, out var objects))
                yield break;
            bool backdrop = scene.name.EndsWith("_buildings_back", StringComparison.OrdinalIgnoreCase) ||
                            scene.name.EndsWith("_building_back", StringComparison.OrdinalIgnoreCase);
            foreach (var root in scene.GetRootGameObjects())
            {
                if (!root) continue;
                root.GetComponentsInChildren(true, batch);
                for (int i = 0; i < batch.Count; ++i)
                {
                    if ((i & 31) == 0)
                    {
                        yield return true;
                        if (!scene.isLoaded || !scanned.ContainsKey(scene.handle)) yield break;
                    }
                    MeshRenderer mesh = batch[i];
                    if (!mesh) continue;
                    Group group = Group.Backdrop;
                    if (!backdrop && !names.TryGetValue(mesh.name, out group)) continue;
                    if (mesh.gameObject.scene != scene || !IsDecoration(mesh, group)) continue;
                    var item = new Candidate { Mesh = mesh, Category = group, SceneHandle = scene.handle };
                    if (group == Group.Bottles)
                    {
                        item.Center = mesh.bounds.center;
                        var cell = Cell(item.Center);
                        if (!smallProps.TryGetValue(cell, out var items))
                            smallProps.Add(cell, items = new List<Candidate>());
                        items.Add(item);
                    }
                    objects.Add(item);
                    item.Apply(selected, viewer, rangeSquared);
                }
                yield return true;
            }
        }

        static bool IsDecoration(MeshRenderer mesh, Group group)
        {
            // Streets includes shadow and distance meshes on CullingMask (21).
            int layer = mesh.gameObject.layer;
            if (layer != 0 && layer != 21 && layer != 26 && layer != 31 &&
                !(group == Group.Backdrop && (layer == 28 || layer == 29))) return false;
            if (mesh.forceRenderingOff) return false;
            var size = mesh.bounds.size;
            float width = Mathf.Max(size.x, size.z);
            if (size.sqrMagnitude <= 0f) return false;
            if (group == Group.Bottles && (width > 1.5f || size.y > 1.2f)) return false;
            if (group == Group.Litter && (width > 4f || size.y > 1.1f)) return false;
            if (group == Group.Road && (width > 14f || size.y > 1.15f)) return false;
            return !mesh.GetComponentInParent<InteractableObject>(true)
                && !mesh.GetComponentInParent<AssetPoolObject>(true)
                && !mesh.GetComponentInParent<Player>(true)
                && !mesh.GetComponentInParent<Rigidbody>(true);
        }

        void Report()
        {
            reportPending = false;
            int bottles = 0, litter = 0, road = 0, vegetation = 0, backdrop = 0;
            foreach (var objects in scanned.Values)
            {
                foreach (var item in objects)
                {
                    if (!item.Hidden || !item.Mesh) continue;
                    if (item.Category == Group.Bottles) bottles++;
                    if (item.Category == Group.Litter) litter++;
                    if (item.Category == Group.Road) road++;
                    if (item.Category == Group.Vegetation) vegetation++;
                    if (item.Category == Group.Backdrop) backdrop++;
                }
            }
            log($"Streets scenes={scanned.Count}, hidden renderers including LODs: bottles={bottles}, litter={litter}, road={road}, vegetation={vegetation}, backdrop={backdrop}");
        }

        public void End()
        {
            SceneManager.sceneLoaded -= Enqueue;
            SceneManager.sceneUnloaded -= Remove;
            work?.Dispose();
            work = null;
            pending.Clear();
            batch.Clear();
            foreach (var objects in scanned.Values)
                foreach (var item in objects) item.Apply(Group.None);
            scanned.Clear();
            smallProps.Clear();
            nextDistanceCheck = 0;
            selected = Group.None;
            reportPending = false;
        }
    }
}
