using System;
using System.Collections.Generic;
using System.Linq;
using Alta;
using Alta.Crafting;
using Alta.Networking;
using Alta.Pages;
using MelonLoader;
using SyncLib.Crafting;
using SyncLib.Items;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// The workbench recipe: an arrow shaft and a rope clump make a Zipline Arrow. It's added through SyncLib's workbench
    /// support, the same way the Town Fishing rod and the Round Parachute add theirs (SyncLib gives the recipe its number
    /// from the server, and makes the recipe page).
    ///
    /// SyncLib only takes ingredients the game's own workbench already uses. If the arrow shaft isn't one of them, the
    /// recipe falls back to a stick (the shaft's own material) and says so in the log.
    /// </summary>
    internal static class BenchRecipe
    {
        private const string Key = "ZiplineArrow/Workbench/v1";
        private const string PageName = "ATT_ZiplineArrowRecipe";
        private const uint Stick = 61674;

        private static MelonMod owner;
        private static bool done;

        public static void Hook(MelonMod mod)
        {
            owner = mod;
            NetworkPrefabRegistry.RegisterPrefabs += Register;
            Core.Log.Msg("The workbench recipe will be added through SyncLib once the server's item list arrives.");
        }

        private static void Register()
        {
            if (done) return;
            try
            {
                NetworkPrefab result = ZipItem.Prefab;
                if (result == null) { Core.Log.Warning("No workbench recipe: the Zipline Arrow didn't register."); return; }
                // SyncLib's join check wants a recipe's result in the list of items each game reports having, and that
                // list only holds items SyncLib numbered itself. The arrow has a fixed number, so it goes in by hand;
                // without this the server turned every player away ("Missing crafting page/result prefab").
                NetworkPrefabRegistry.RegisteredCustomPrefabs[(int)result.Hash] = result;
                Glyph glyph = MakeGlyph();
                RegisteredWorkbenchRecipe r;
                string arrowPart = "an arrow shaft";
                try
                {
                    r = WorkbenchRecipeRegistry.Register(owner, Definition(result, glyph, ZipItem.ArrowShaft));
                }
                catch (ArgumentException e) when (e.Message.Contains("#" + ZipItem.ArrowShaft))
                {
                    Core.Log.Warning("The game's workbench doesn't take arrow shafts as an ingredient, so the recipe uses a stick instead (" + e.Message + ").");
                    arrowPart = "a stick";
                    r = WorkbenchRecipeRegistry.Register(owner, Definition(result, glyph, Stick));
                }
                done = true;
                if (Core.Verbose.Value) Core.Log.Msg($"Workbench recipe ready: {arrowPart} + a rope clump = a Zipline Arrow. Recipe page '{PageName}' is prefab {r.Page.Hash} " +
                             $"(spawn it with: spawn <player> {r.Page.Hash}); native recipe {r.RecipeHash}.");
            }
            catch (Exception e)
            {
                Core.Log.Error("The Zipline Arrow's workbench recipe couldn't be added (spawn the arrow instead): " + e);
            }
        }

        private static WorkbenchRecipeDefinition Definition(NetworkPrefab result, Glyph glyph, uint arrowIngredient) => new WorkbenchRecipeDefinition
        {
            Key = Key,
            PagePrefabName = PageName,
            Result = result,
            ResultGlyph = glyph,
            Stages = new[]
            {
                Stage(arrowIngredient, 0, ShaftMesh()),
                Stage(RopeMesh.RopeClump, 1, CoilMesh()),
            },
            SpawnOffset = new SerializedTransform
            {
                position = new Vector3(0f, 0.25f, 0f),
                rotation = Quaternion.Euler(0f, 90f, 0f),
                scale = Vector3.one
            }
        };

        // ---- what lies on the bench (made in code, so the server, which has no mesh data, builds the same) ----

        private static readonly Vector3 Bench = new Vector3(0f, 0.03f, 0f);

        /// <summary>The arrow shaft lying across the bench, 60 cm long.</summary>
        private static Mesh ShaftMesh()
        {
            var pts = new List<Vector3>();
            for (int i = 0; i <= 8; i++) pts.Add(Bench + new Vector3(-0.3f + 0.6f * i / 8f, 0f, 0f));
            return RopeMesh.Tube(pts, 0.007f, 8, 1f, null, true, "Zipline Arrow bench shaft");
        }

        /// <summary>The rope wound round it, a third of the way from its tip.</summary>
        private static Mesh CoilMesh()
        {
            List<Vector3> coil = RopeMesh.Coil(0.007f, 0.0045f, -0.045f, 0.045f, 3);
            // The coil is made along +z; turn it to lie along the shaft (+x), centred 10 cm toward the tip.
            Quaternion turn = Quaternion.Euler(0f, 90f, 0f);
            for (int i = 0; i < coil.Count; i++) coil[i] = Bench + new Vector3(0.1f, 0f, 0f) + turn * coil[i];
            return RopeMesh.Tube(coil, 0.0045f, 6, 20f, null, true, "Zipline Arrow bench rope");
        }

        private static WorkbenchStage Stage(uint ingredient, int level, Mesh mesh) => new WorkbenchStage
        {
            IngredientPrefabHash = ingredient,
            Level = level,
            Mesh = mesh,
            CollisionMesh = Box(mesh.bounds, mesh.name + " collision"),
            Nails = null
        };

        private static Mesh Box(Bounds b, string name)
        {
            Vector3 size = b.size + Vector3.one * 0.004f;
            for (int i = 0; i < 3; i++) size[i] = Mathf.Max(0.018f, size[i]);
            Vector3 lo = b.center - size * 0.5f, hi = b.center + size * 0.5f;
            var mesh = new Mesh { name = name };
            mesh.vertices = new[]
            {
                new Vector3(lo.x, lo.y, lo.z), new Vector3(hi.x, lo.y, lo.z), new Vector3(hi.x, hi.y, lo.z), new Vector3(lo.x, hi.y, lo.z),
                new Vector3(lo.x, lo.y, hi.z), new Vector3(hi.x, lo.y, hi.z), new Vector3(hi.x, hi.y, hi.z), new Vector3(lo.x, hi.y, hi.z),
            };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        // ---- the drawing on the recipe card: an arrow with a coil of rope and a line running off it ----

        private static Glyph glyph;

        private static Glyph MakeGlyph()
        {
            if (glyph != null) return glyph;
            uint hash = 2166136261u;
            foreach (char c in "ZiplineArrow/Glyph/v1") hash = (hash ^ c) * 16777619;
            hash = 1 + hash % 65533;
            Dictionary<uint, Glyph> all = ZipItem.Registry<Glyph>();
            if (all.TryGetValue(hash, out Glyph taken))
            {
                if (taken != null && taken.name == "Zipline Arrow") return glyph = taken;
                throw new InvalidOperationException("The recipe drawing's number " + hash + " is taken by " + taken?.name + ".");
            }
            glyph = ScriptableObject.CreateInstance<Glyph>();
            glyph.name = "Zipline Arrow";
            typeof(HashedGeneralValue).GetField("hash", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).SetValue(glyph, (int)hash);
            typeof(Glyph).GetField("sprite", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public).SetValue(glyph, Sprite());
            all.Add(hash, glyph);
            typeof(HashedGeneralValue<Glyph>).GetField("itemsByName", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)?.SetValue(null, null);
            return glyph;
        }

        private static Sprite Sprite()
        {
            const int N = 128;
            var px = new Color32[N * N];
            // The arrow, corner to corner: shaft, head, feathers.
            Ink(px, N, new Vector2(18, 30), new Vector2(104, 96), 2.2f);
            Ink(px, N, new Vector2(104, 96), new Vector2(92, 98), 2f);
            Ink(px, N, new Vector2(104, 96), new Vector2(101, 84), 2f);
            for (int k = 0; k < 3; k++)
            {
                Vector2 at = new Vector2(20, 32) + new Vector2(5.4f, 4.1f) * k;
                Ink(px, N, at, at + new Vector2(-2, 10), 1.4f);
                Ink(px, N, at, at + new Vector2(9, -3), 1.4f);
            }
            // The coil: little loops across the shaft.
            for (int k = 0; k < 6; k++)
            {
                Vector2 c = Vector2.Lerp(new Vector2(62, 64), new Vector2(78, 76), k / 5f);
                Ring(px, N, c, 5.5f, 1.3f);
            }
            // The line running off the coil, drooping.
            Vector2 prev = new Vector2(70, 70);
            for (int i = 1; i <= 24; i++)
            {
                float f = i / 24f;
                Vector2 p = new Vector2(70 - 58 * f, 70 - 46 * f - Mathf.Sin(f * Mathf.PI) * 10f);
                Ink(px, N, prev, p, 1.2f);
                prev = p;
            }
            var tex = new Texture2D(N, N, TextureFormat.RGBA32, false)
            {
                name = "Zipline Arrow recipe ink",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave
            };
            tex.SetPixels32(px);
            tex.Apply(false, true);
            return UnityEngine.Sprite.Create(tex, new Rect(0, 0, N, N), new Vector2(0.5f, 0.5f), 100f);
        }

        private static void Ring(Color32[] px, int n, Vector2 c, float r, float w)
        {
            Vector2 prev = c + new Vector2(r, 0);
            for (int i = 1; i <= 20; i++)
            {
                float a = i / 20f * Mathf.PI * 2f;
                Vector2 p = c + new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r * 0.55f);
                Ink(px, n, prev, p, w);
                prev = p;
            }
        }

        private static void Ink(Color32[] px, int n, Vector2 a, Vector2 b, float radius)
        {
            int x0 = Math.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x) - radius - 1)), x1 = Math.Min(n - 1, Mathf.CeilToInt(Mathf.Max(a.x, b.x) + radius + 1));
            int y0 = Math.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y) - radius - 1)), y1 = Math.Min(n - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y) + radius + 1));
            Vector2 d = b - a;
            float len2 = d.sqrMagnitude;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    Vector2 p = new Vector2(x + 0.5f, y + 0.5f);
                    float t = len2 < 1e-5f ? 0f : Mathf.Clamp01(Vector2.Dot(p - a, d) / len2);
                    float cover = Mathf.Clamp01(radius + 0.6f - Vector2.Distance(p, a + d * t));
                    byte alpha = (byte)Mathf.RoundToInt(cover * 255f);
                    int i = y * n + x;
                    if (alpha > px[i].a) px[i] = new Color32(40, 28, 17, alpha);
                }
        }
    }
}
