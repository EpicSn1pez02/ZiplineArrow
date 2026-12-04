using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Alta;
using Alta.Crafting;
using Alta.Inventory;
using Alta.Networking;
using MelonLoader;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// Builds and registers the Zipline Arrow: a clone of the game's Arrow Shaft Wooden (29772), so it keeps all of the
    /// arrow's own code (nocking, flight, sticking into things, its arrowhead and feather slots), with a coil of rope
    /// wound round the shaft and the <see cref="ZipAnchor"/> that carries the line's messages.
    /// Fixed hashes, so server and clients agree without SyncLib (like the user's other item mods).
    /// </summary>
    internal static class ZipItem
    {
        public const string Name = "Zipline Arrow";
        public const uint ItemHash = 0x5A495001;   // "ZIP" 01
        // Fixed: saved arrows are stored by this number, and it must fit in 16 bits (the spawn message sends 16).
        // 46068 and 48769 were checked against the game's own prefab list (SyncLib's ExistingPrefabIDs, 1346 numbers),
        // every number used in the 85 mods installed on 2026-12-03, and SyncLib's low counting range: nothing within 25.
        public const uint PrefabHash = 46068;
        public const uint ArrowShaft = 29772;

        // The second arrow the server loads onto your bow: the same arrow under its own numbers, so the server can tell
        // it apart from a real one. It only exists while its rope does; one found any other way (after a restart, or
        // when its chunk loads again) is removed.
        public const string LoadedName = "Zipline Arrow (loaded)";
        public const uint LoadedItemHash = 0x5A495002;
        public const uint LoadedPrefabHash = 48769;

        /// <summary>The coil's place on the shaft, in the shaft root's frame (worked out from the slots, which every game has).</summary>
        internal static Vector3 CoilCentre, CoilAxis = Vector3.forward;
        internal static float ShaftLength = 0.7f;

        private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private const BindingFlags Stat = BindingFlags.Static | BindingFlags.NonPublic;
        private static GameObject staging;
        internal static NetworkPrefab Prefab, LoadedPrefab;

        public static void Register(MelonLogger.Instance log)
        {
            Prefab = Build(log, Name, ItemHash, PrefabHash) ?? Prefab;
            LoadedPrefab = Build(log, LoadedName, LoadedItemHash, LoadedPrefabHash) ?? LoadedPrefab;
            log.Msg($"Registered {Name} (item {ItemHash:X}, prefab {PrefabHash}). Spawn one with: spawn <player> {PrefabHash}.");
        }

        private static NetworkPrefab Build(MelonLogger.Instance log, string Name, uint ItemHash, uint PrefabHash)
        {
            HashedGeneralValue<Item>.CheckItems();
            PrefabManager.PrepareSpawnSetups();

            Dictionary<uint, Item> items = Registry<Item>();
            if (items.TryGetValue(ItemHash, out Item existing))
            {
                if (existing != null && existing.name == Name) return null;
                throw new InvalidOperationException($"Item hash {ItemHash:X} is already used by {existing?.name}.");
            }
            if (PrefabManager.Exists(PrefabHash))
                throw new InvalidOperationException($"Prefab hash {PrefabHash} is already used.");

            NetworkPrefab shaft = PrefabManager.GetPrefab(ArrowShaft) ?? throw new InvalidOperationException("Arrow Shaft Wooden (29772) isn't loaded.");
            Item shaftItem = shaft.GetComponent<Pickup>()?.Item ?? throw new InvalidOperationException("The arrow shaft has no item.");

            if (staging == null)
            {
                staging = new GameObject("Zipline Arrow template (inactive)");
                staging.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(staging);
            }
            GameObject go = UnityEngine.Object.Instantiate(shaft.gameObject, staging.transform, false);
            go.name = Name;
            go.SetActive(true);   // still asleep: its parent is inactive
            NetworkPrefab prefab = go.GetComponent<NetworkPrefab>();
            Pickup pickup = go.GetComponent<Pickup>();
            NetworkEntity entity = go.GetComponent<NetworkEntity>();
            if (prefab == null || pickup == null || entity == null)
                throw new InvalidOperationException("The arrow shaft has no NetworkPrefab/Pickup/NetworkEntity on its root.");
            if (go.GetComponent<Arrow>() == null) throw new InvalidOperationException("The arrow shaft's root has no Arrow.");
            if (go.GetComponent<Embeddable>() == null) log.Warning("The arrow shaft's root has no Embeddable; zipline arrows may never count as stuck.");

            if (PrefabHash == ZipItem.PrefabHash) MeasureShaft(go, log);
            AddCoil(go, PrefabHash == ZipItem.PrefabHash ? log : null);

            // The line's messages ride on the arrow itself: pull the arrow out and its line goes with it.
            ZipAnchor anchor = go.AddComponent<ZipAnchor>();
            AddBehaviours(entity, anchor);

            // ---- item ----
            Item item = UnityEngine.Object.Instantiate(shaftItem);
            item.name = Name;
            SetHash(item, ItemHash);
            var comps = new List<ItemComponent>();
            foreach (ItemComponent c in shaftItem.Components)
            {
                if (c == null) continue;
                ItemComponent copy = UnityEngine.Object.Instantiate(c);
                ((IItemComponent)copy).Initialize(item);
                comps.Add(copy);
            }
            typeof(Item).GetField("components", Inst).SetValue(item, comps);

            typeof(NetworkPrefab).GetField("hash", Inst).SetValue(prefab, (int)PrefabHash);
            pickup.Item = item;
            item.Prefab = prefab;
            prefab.Initialize();

            typeof(PrefabManager).GetMethod("AddToPrefabMap", Stat).Invoke(null, new object[] { new[] { prefab } });
            items.Add(item.Hash, item);
            return prefab;
        }

        /// <summary>
        /// Where the shaft runs, from its slots (the arrowhead slot at the front, the feather slots at the back). Slots
        /// are plain transforms, so this works on a dedicated server too (it has no mesh data to measure).
        /// </summary>
        private static void MeasureShaft(GameObject go, MelonLogger.Instance log)
        {
            Transform root = go.transform;
            Vector3 fwd = Vector3.forward;   // the Arrow lines its rigidbody's forward up with its flight
            CraftingPart part = go.GetComponentInChildren<CraftingPart>(true);
            var slots = part != null ? part.Slots.Where(s => s != null).Select(s => root.InverseTransformPoint(s.transform.position)).ToList() : new List<Vector3>();
            if (slots.Count >= 2)
            {
                Vector3 tip = slots.OrderByDescending(p => Vector3.Dot(p, fwd)).First();
                Vector3 tail = slots.OrderBy(p => Vector3.Dot(p, fwd)).First();
                ShaftLength = Mathf.Max(0.2f, Vector3.Distance(tip, tail));
                CoilAxis = (tip - tail).normalized;
                // A third of the way back from the arrowhead: clear of the feathers and the nock you hold.
                CoilCentre = Vector3.Lerp(tip, tail, 0.36f);
                if (Core.Verbose.Value) log.Msg($"Arrow shaft: {slots.Count} slots, {ShaftLength * 100f:0.0} cm tip to tail; the rope coil sits {Vector3.Distance(tip, CoilCentre) * 100f:0.0} cm behind the tip.");
            }
            else
            {
                float length = part != null ? (float)typeof(CraftingPart).GetField("length", Inst).GetValue(part) : 0f;
                ShaftLength = length > 0.1f ? length : 0.7f;
                CoilAxis = fwd;
                CoilCentre = fwd * ShaftLength * 0.14f;
                log.Warning($"The arrow shaft has {slots.Count} slot(s); guessing where the rope coil goes ({ShaftLength * 100f:0} cm shaft).");
            }
        }

        /// <summary>The rope coil: three layers of rope wound round the shaft, and a short tail hanging off the back of it.</summary>
        private static void AddCoil(GameObject go, MelonLogger.Instance log)
        {
            var holder = new GameObject("Zipline Rope Coil");
            Renderer shaftRenderer = go.GetComponentsInChildren<Renderer>(true).FirstOrDefault();
            holder.layer = shaftRenderer != null ? shaftRenderer.gameObject.layer : go.layer;
            holder.transform.SetParent(go.transform, false);
            holder.transform.localPosition = CoilCentre;
            holder.transform.localRotation = Quaternion.LookRotation(CoilAxis, Mathf.Abs(CoilAxis.y) < 0.9f ? Vector3.up : Vector3.right);
            if (ApplicationManager.IsHeadless) return;   // looks only

            // v1.3 coil: two neat layers of three-strand rope in touching turns, bound at both ends by a dark
            // seizing, with the loose end laid back along the shaft and whipped at its tip.
            const float ShaftRadius = 0.0055f, RopeRadius = 0.0034f, Cord = 0.0011f;
            float half = Mathf.Clamp(ShaftLength * 0.09f, 0.025f, 0.05f);
            List<Vector3> coil = RopeMesh.NeatCoil(ShaftRadius, RopeRadius, -half, half, 2);
            float outer = ShaftRadius + RopeRadius * (1f + 1.75f) + RopeRadius;

            // The loose end leaves the outer layer, lies flat along the shaft for a few centimetres and stops.
            Vector3 last = coil[coil.Count - 1];
            Vector3 outward = new Vector3(last.x, last.y, 0f).normalized;
            float tailR = ShaftRadius + RopeRadius;
            float tailStart = last.z;
            for (int i = 1; i <= 10; i++)
            {
                float f = i / 10f;
                float r = Mathf.Lerp(new Vector2(last.x, last.y).magnitude, tailR, Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(f * 2.5f)));
                coil.Add(outward * r + Vector3.forward * (tailStart - 0.004f - 0.032f * f));
            }
            Vector3 tailEnd = coil[coil.Count - 1];
            Mesh mesh = RopeMesh.Tube(coil, RopeRadius, 9, 20f, null, true, "Zipline Arrow Coil", 0.024f);
            holder.AddComponent<MeshFilter>().sharedMesh = mesh;
            holder.AddComponent<MeshRenderer>().sharedMaterial = RopeMesh.CoilMaterial;

            // Seizings: one round each end of the coil, and a whipping round the tail's tip.
            var cords = new List<CombineInstance>();
            foreach (float z in new[] { -half + RopeRadius * 2.6f, half - RopeRadius * 2.6f })
                cords.Add(new CombineInstance { mesh = RopeMesh.Tube(RopeMesh.Seizing(outer + Cord * 0.6f, Cord, z, 4), Cord, 6, 40f), transform = Matrix4x4.identity });
            var tipWrap = RopeMesh.Seizing(RopeRadius + Cord, Cord, 0f, 3);
            Matrix4x4 tip = Matrix4x4.TRS(tailEnd + Vector3.forward * 0.005f, Quaternion.identity, Vector3.one);
            cords.Add(new CombineInstance { mesh = RopeMesh.Tube(tipWrap, Cord, 6, 40f), transform = tip });
            var seized = new Mesh { name = "Zipline Arrow Seizings" };
            seized.CombineMeshes(cords.ToArray(), true, true);
            foreach (var c in cords) UnityEngine.Object.Destroy(c.mesh);
            var cordGo = new GameObject("Zipline Rope Seizings");
            cordGo.layer = holder.layer;
            cordGo.transform.SetParent(holder.transform, false);
            cordGo.AddComponent<MeshFilter>().sharedMesh = seized;
            cordGo.AddComponent<MeshRenderer>().sharedMaterial = RopeMesh.WhipMaterial;
            if (Core.Verbose.Value) log?.Msg($"Rope coil: {coil.Count} points, {mesh.vertexCount} vertices, {half * 200f:0.0} cm long.");
        }

        // =====================================================================================================
        // helpers
        // =====================================================================================================

        /// <summary>Lets the entity treat these as its own behaviours, so the game calls their Initialize (network messages).</summary>
        private static void AddBehaviours(NetworkEntity entity, params NetworkEntityBehaviour[] added)
        {
            FieldInfo entityF = typeof(NetworkEntityBehaviour).GetField("entity", Inst);
            foreach (var b in added) entityF.SetValue(b, entity);
            FieldInfo listF = typeof(NetworkEntity).GetField("networkEntityBehaviours", Inst);
            var list = (MonoBehaviour[])listF.GetValue(entity) ?? new MonoBehaviour[0];
            listF.SetValue(entity, list.Concat(added.Cast<MonoBehaviour>()).ToArray());
            typeof(NetworkEntity).GetField("hasNetworkBehaviours", Inst)?.SetValue(entity, true);
        }

        private static void SetHash(HashedGeneralValue value, uint hash)
        {
            typeof(HashedGeneralValue).GetField("hash", Inst).SetValue(value, (int)hash);
            if (value.Hash != hash) throw new InvalidOperationException("Could not assign hash " + hash + ".");
        }

        internal static Dictionary<uint, T> Registry<T>() where T : HashedGeneralValue<T> =>
            (Dictionary<uint, T>)typeof(HashedGeneralValue<T>).GetField("items", Stat).GetValue(null);
    }
}
