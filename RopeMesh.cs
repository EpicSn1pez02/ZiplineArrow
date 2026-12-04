using System.Collections.Generic;
using Alta.Networking;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>The line's shape: a straight run from A to B that droops in the middle (a parabola, near enough a catenary).</summary>
    internal static class ZipCurve
    {
        public static Vector3 Point(Vector3 a, Vector3 b, float sag, float s) =>
            Vector3.LerpUnclamped(a, b, s) - Vector3.up * (4f * sag * s * (1f - s));

        /// <summary>dP/ds (not normalised: its length is metres of line per unit of s).</summary>
        public static Vector3 Derivative(Vector3 a, Vector3 b, float sag, float s) =>
            (b - a) - Vector3.up * (4f * sag * (1f - 2f * s));

        /// <summary>The droop in metres for a line from a to b with the given droop share.</summary>
        public static float SagMetres(Vector3 a, Vector3 b, float share) => Vector3.Distance(a, b) * Mathf.Clamp(share, 0f, 0.2f);

        /// <summary>The point of the line nearest <paramref name="p"/>: its s, and how far away it is.</summary>
        public static float Closest(Vector3 a, Vector3 b, float sag, Vector3 p, out float distance)
        {
            const int Steps = 48;
            float bestS = 0f, best = float.MaxValue;
            Vector3 prev = a;
            for (int i = 1; i <= Steps; i++)
            {
                float s1 = (float)i / Steps;
                Vector3 cur = Point(a, b, sag, s1);
                Vector3 seg = cur - prev;
                float t = seg.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector3.Dot(p - prev, seg) / seg.sqrMagnitude) : 0f;
                float d = (prev + seg * t - p).sqrMagnitude;
                if (d < best) { best = d; bestS = (i - 1 + t) / Steps; }
                prev = cur;
            }
            distance = Mathf.Sqrt(best);
            return bestS;
        }
    }

    /// <summary>Rope meshes and the rope material (made in code, so every game builds the same thing).</summary>
    internal static class RopeMesh
    {
        /// <summary>
        /// A tube along <paramref name="pts"/>. The texture runs round the rope once (u) and repeats every
        /// 1/<paramref name="vPerMetre"/> metres along it (v). Reuses <paramref name="mesh"/> if given.
        ///
        /// With <paramref name="lay"/> &gt; 0 it's a laid rope: three strands twisting round each other once every
        /// <paramref name="lay"/> metres, built into the shape itself (deep grooves between round strands, so the
        /// outline twists too, not just the texture). The texture then follows the strands: u = 1/3 per strand, and
        /// v repeats once per lay.
        /// </summary>
        public static Mesh Tube(IList<Vector3> pts, float radius, int sides, float vPerMetre, Mesh mesh = null, bool caps = true, string name = "Zipline Rope", float lay = 0f)
        {
            if (mesh == null) mesh = new Mesh { name = name };
            int n = pts.Count;
            var v = new List<Vector3>(n * (sides + 1) + 2 * (sides + 1));
            var nr = new List<Vector3>(v.Capacity);
            var uv = new List<Vector2>(v.Capacity);
            var tri = new List<int>(n * sides * 6 + sides * 6);
            Vector3 prevNormal = Vector3.zero;
            float along = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector3 dir = i < n - 1 ? pts[i + 1] - pts[i] : pts[i] - pts[i - 1];
                if (i > 0 && i < n - 1) dir = pts[i + 1] - pts[i - 1];
                if (dir.sqrMagnitude < 1e-12f) dir = Vector3.forward;
                dir.Normalize();
                // A frame that turns as little as possible from one ring to the next (no twisting).
                Vector3 normal = i == 0 ? Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right).normalized
                                        : Vector3.ProjectOnPlane(prevNormal, dir).normalized;
                if (normal.sqrMagnitude < 0.5f) normal = Vector3.Cross(dir, Vector3.right).normalized;
                prevNormal = normal;
                Vector3 binormal = Vector3.Cross(dir, normal);
                if (i > 0) along += Vector3.Distance(pts[i], pts[i - 1]);
                float phi = lay > 0f ? Mathf.PI * 2f * along / lay : 0f;
                for (int k = 0; k <= sides; k++)
                {
                    float ang = k * Mathf.PI * 2f / sides;
                    Vector3 o = normal * Mathf.Cos(ang) + binormal * Mathf.Sin(ang);
                    if (lay > 0f)
                    {
                        v.Add(pts[i] + o * LaidRadius(ang - phi, radius));
                        nr.Add(o);   // replaced below with the shape's own normals
                        uv.Add(new Vector2((ang - phi) / (Mathf.PI * 2f), along / lay));
                    }
                    else
                    {
                        v.Add(pts[i] + o * radius);
                        nr.Add(o);
                        uv.Add(new Vector2((float)k / sides, along * vPerMetre));
                    }
                }
            }
            for (int i = 0; i < n - 1; i++)
                for (int k = 0; k < sides; k++)
                {
                    int a = i * (sides + 1) + k, b = a + sides + 1;
                    tri.Add(a); tri.Add(b); tri.Add(a + 1);
                    tri.Add(a + 1); tri.Add(b); tri.Add(b + 1);
                }
            if (caps && n >= 2)
            {
                Cap(v, nr, uv, tri, pts[0], (pts[0] - pts[1]).normalized, radius, sides, 0, false);
                Cap(v, nr, uv, tri, pts[n - 1], (pts[n - 1] - pts[n - 2]).normalized, radius, sides, (n - 1) * (sides + 1), true);
            }
            mesh.Clear();
            if (v.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(v);
            mesh.SetNormals(nr);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(tri, 0);
            if (lay > 0f)
            {
                // The grooves need real normals. The seam (first and last vertex of each ring sit on the same spot)
                // gets their average, so no crease runs along the rope.
                mesh.RecalculateNormals();
                Vector3[] norms = mesh.normals;
                for (int i = 0; i < n; i++)
                {
                    int a = i * (sides + 1), b = a + sides;
                    Vector3 m = (norms[a] + norms[b]).normalized;
                    norms[a] = m;
                    norms[b] = m;
                }
                mesh.normals = norms;
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>
        /// The laid rope's outline: three round strands (radius 0.55 R, centres 0.45 R out), so the surface at angle
        /// <paramref name="rel"/> from a strand's edge is R on a strand's crown and about 0.6 R down in a groove.
        /// </summary>
        private static float LaidRadius(float rel, float radius)
        {
            const float Third = Mathf.PI * 2f / 3f;
            float x = rel % Third;
            if (x < 0f) x += Third;
            float d = x - Third * 0.5f;
            float c = 0.45f * radius, s = 0.55f * radius, sin = Mathf.Sin(d);
            return c * Mathf.Cos(d) + Mathf.Sqrt(Mathf.Max(0f, s * s - c * c * sin * sin));
        }

        /// <summary>Closes a tube end with a fan, using the ring that's already there.</summary>
        private static void Cap(List<Vector3> v, List<Vector3> nr, List<Vector2> uv, List<int> tri, Vector3 centre, Vector3 outward,
                                float radius, int sides, int ring, bool end)
        {
            int c = v.Count;
            v.Add(centre + outward * radius * 0.3f);
            nr.Add(outward);
            uv.Add(new Vector2(0.5f, 0f));
            for (int k = 0; k < sides; k++)
            {
                int a = ring + k, b = ring + k + 1;
                if (end) { tri.Add(c); tri.Add(a); tri.Add(b); }
                else { tri.Add(c); tri.Add(b); tri.Add(a); }
            }
        }

        /// <summary>
        /// The arrow's coil (v1.3): rope wound in neat touching turns round an axis (+z, from z0 to z1), going out
        /// and back in <paramref name="layers"/> layers. Each layer rides in the grooves of the one below, and the
        /// rope climbs to the next layer over half a turn instead of jumping, so there are no crossings.
        /// </summary>
        public static List<Vector3> NeatCoil(float innerRadius, float ropeRadius, float z0, float z1, int layers)
        {
            var pts = new List<Vector3>();
            const int PerTurn = 24;
            float pitch = ropeRadius * 2.02f;
            int turns = Mathf.Max(2, Mathf.FloorToInt((z1 - z0 - pitch) / pitch));
            float angle = 0f, step = Mathf.PI * 2f / PerTurn;
            for (int layer = 0; layer < layers; layer++)
            {
                float r = innerRadius + ropeRadius * (1f + 1.75f * layer);
                float rNext = innerRadius + ropeRadius * (1f + 1.75f * (layer + 1));
                bool forward = layer % 2 == 0;
                float shift = layer % 2 == 0 ? 0f : pitch * 0.5f;   // sit in the grooves of the layer below
                int steps = turns * PerTurn;
                for (int i = 0; i <= steps; i++)
                {
                    if (layer > 0 && i == 0) continue;
                    float f = (float)i / steps;
                    float z = z0 + pitch * 0.5f + shift + (forward ? f : 1f - f) * (turns - (layer % 2)) * pitch;
                    pts.Add(new Vector3(Mathf.Cos(angle) * r, Mathf.Sin(angle) * r, z));
                    angle += step;
                }
                if (layer == layers - 1) break;
                Vector3 lastP = pts[pts.Count - 1];
                for (int i = 1; i <= PerTurn / 2; i++)   // climb onto the next layer
                {
                    float f = (float)i / (PerTurn / 2);
                    float rr = Mathf.Lerp(r, rNext, Mathf.SmoothStep(0f, 1f, f));
                    pts.Add(new Vector3(Mathf.Cos(angle) * rr, Mathf.Sin(angle) * rr, lastP.z));
                    angle += step;
                }
            }
            return pts;
        }

        /// <summary>A few tight turns of thin cord round the +z axis at radius <paramref name="radius"/>, centred on <paramref name="z"/>.</summary>
        public static List<Vector3> Seizing(float radius, float cordRadius, float z, int turns)
        {
            var pts = new List<Vector3>();
            const int PerTurn = 20;
            float pitch = cordRadius * 2.1f;
            int steps = turns * PerTurn;
            for (int i = 0; i <= steps; i++)
            {
                float a = i * Mathf.PI * 2f / PerTurn;
                pts.Add(new Vector3(Mathf.Cos(a) * radius, Mathf.Sin(a) * radius, z - pitch * turns * 0.5f + pitch * i / PerTurn));
            }
            return pts;
        }

        /// <summary>
        /// Rope wound round an axis: <paramref name="layers"/> layers, each going the other way along it, every layer a
        /// little further out, like a coil of rope tied onto a shaft. Points are in the frame where the axis is +z from
        /// z0 to z1.
        /// </summary>
        public static List<Vector3> Coil(float innerRadius, float ropeRadius, float z0, float z1, int layers)
        {
            var pts = new List<Vector3>();
            float pitch = ropeRadius * 2.05f;
            float turns = Mathf.Max(1f, (z1 - z0) / pitch);
            const int PerTurn = 14;
            float angle = 0f;
            for (int layer = 0; layer < layers; layer++)
            {
                float r = innerRadius + ropeRadius * (1f + 1.9f * layer);
                int steps = Mathf.CeilToInt(turns * PerTurn);
                for (int i = 0; i <= steps; i++)
                {
                    if (layer > 0 && i == 0) continue;
                    float f = (float)i / steps;
                    float z = (layer % 2 == 0) ? Mathf.Lerp(z0, z1, f) : Mathf.Lerp(z1, z0, f);
                    angle += Mathf.PI * 2f / PerTurn;
                    pts.Add(new Vector3(Mathf.Cos(angle) * r, Mathf.Sin(angle) * r, z));
                }
            }
            return pts;
        }

        // ------------------------------------------------------------------------------------------------
        //  Material
        // ------------------------------------------------------------------------------------------------

        private static Material material, whipMaterial;
        private static Texture2D texture;
        private static readonly Color TarDark = new Color(0.20f, 0.12f, 0.05f);
        private static readonly Color HempLight = new Color(0.80f, 0.64f, 0.40f);

        private static Material coilMaterial;
        private static Texture2D coilTexture;

        /// <summary>
        /// The arrow's coil only (the line keeps <see cref="Material"/>): the laid-rope texture, with tar-dark
        /// grooves and pale hemp crowns so the strands show at arm's length.
        /// </summary>
        public static Material CoilMaterial
        {
            get
            {
                if (coilMaterial != null) return coilMaterial;
                coilMaterial = new Material(Material) { name = "Zipline Coil" };
                bool ramp = coilMaterial.HasProperty("_ColorA");
                if (coilTexture == null) coilTexture = LaidTexture(ramp);
                foreach (string p in new[] { "_MainTex", "_BaseMap", "_Albedo" })
                    if (coilMaterial.HasProperty(p)) coilMaterial.SetTexture(p, coilTexture);
                if (ramp)
                {
                    coilMaterial.SetColor("_ColorA", TarDark);
                    if (coilMaterial.HasProperty("_Color")) coilMaterial.SetColor("_Color", HempLight);
                }
                return coilMaterial;
            }
        }

        /// <summary>The seizing cord that binds the coil: the rope material in dark tarred cord colours.</summary>
        public static Material WhipMaterial
        {
            get
            {
                if (whipMaterial != null) return whipMaterial;
                whipMaterial = new Material(Material) { name = "Zipline Seizing" };
                if (whipMaterial.HasProperty("_ColorA"))
                {
                    whipMaterial.SetColor("_ColorA", new Color(0.09f, 0.05f, 0.02f));
                    if (whipMaterial.HasProperty("_Color")) whipMaterial.SetColor("_Color", new Color(0.28f, 0.17f, 0.08f));
                }
                else if (whipMaterial.HasProperty("_Color")) whipMaterial.SetColor("_Color", new Color(0.33f, 0.22f, 0.12f));
                return whipMaterial;
            }
        }

        public const uint RopeClump = 43836;

        /// <summary>
        /// A copy of the Rope Clump's own material (same shader, so it's lit like the rest of the game) wearing a
        /// three-strand rope texture that repeats along the line. Players' games only.
        /// </summary>
        public static Material Material
        {
            get
            {
                if (material != null) return material;
                Material baseMat = null;
                NetworkPrefab clump = PrefabManager.GetPrefab(RopeClump);
                if (clump != null)
                    foreach (Renderer r in clump.GetComponentsInChildren<Renderer>(true))
                        if (r.sharedMaterial != null) { baseMat = r.sharedMaterial; break; }
                if (baseMat == null)
                {
                    NetworkPrefab shaft = PrefabManager.GetPrefab(ZipItem.ArrowShaft);
                    if (shaft != null)
                        foreach (Renderer r in shaft.GetComponentsInChildren<Renderer>(true))
                            if (r.sharedMaterial != null) { baseMat = r.sharedMaterial; break; }
                }
                material = baseMat != null ? new Material(baseMat) : new Material(Shader.Find("Standard"));
                material.name = "Zipline Rope";
                // The game's rope shader ("RampLerp") colours the rope itself: it blends from _ColorA (dark) to _Color
                // (light) by the texture's brightness. v1.0 set _Color to white, which is why the coil came out white.
                // So for that shader the rope keeps its own colours and the texture is a grey strand pattern; any other
                // shader gets a coloured rope texture on white.
                bool ramp = material.HasProperty("_ColorA");
                if (texture == null) texture = LineTexture(ramp);
                foreach (string p in new[] { "_MainTex", "_BaseMap", "_Albedo" })
                    if (material.HasProperty(p)) { material.SetTexture(p, texture); material.SetTextureScale(p, Vector2.one); material.SetTextureOffset(p, Vector2.zero); }
                if (!ramp)
                    foreach (string p in new[] { "_Color", "_BaseColor" })
                        if (material.HasProperty(p)) material.SetColor(p, Color.white);
                if (Core.Verbose.Value)
                    Core.Log.Msg($"Rope material: a copy of '{baseMat?.name ?? "Standard"}' ({material.shader?.name})" +
                                 (ramp ? $", its own colours {material.GetColor("_ColorA")} to {(material.HasProperty("_Color") ? material.GetColor("_Color").ToString() : "?")}." : ", rope texture on white."));
                return material;
            }
        }

        /// <summary>
        /// The laid rope's texture: u runs across the three strands (a third each), v along one lay. Each strand has
        /// fine yarns twisting the other way, dark edges where it dives into the groove, and one strand is tarred
        /// darker, so the twist reads from a distance. <paramref name="mask"/>: grey (the rope shader turns brightness
        /// into its two colours); otherwise hemp coloured.
        /// </summary>
        private static Texture2D LaidTexture(bool mask)
        {
            const int W = 64, H = 128;
            var light = mask ? new Color(1f, 1f, 1f) : HempLight;
            var groove = mask ? new Color(0.08f, 0.08f, 0.08f) : TarDark;
            var px = new Color[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float u = (x + 0.5f) / W, v = (y + 0.5f) / H;
                    float s3 = u * 3f;
                    int strand = Mathf.FloorToInt(s3);
                    float f = s3 - strand;
                    float edge = Mathf.Clamp01(f / 0.16f) * Mathf.Clamp01((1f - f) / 0.16f);
                    float yarn = 0.5f + 0.5f * Mathf.Sin(2f * Mathf.PI * (f * 5f - v * 7f));
                    float top = 0.62f + 0.38f * yarn;
                    if (strand == 0) top *= 0.55f;   // the tarred tracer strand
                    top *= 0.92f + 0.08f * Mathf.Sin((u * 61f + v * 37f) * Mathf.PI);
                    float b = Mathf.Lerp(0.08f, top, Mathf.Pow(edge, 0.7f));
                    Color c = mask ? new Color(b, b, b) : Color.Lerp(groove, light, b);
                    c.a = 1f;
                    px[y * W + x] = c;
                }
            var t = new Texture2D(W, H, TextureFormat.RGB24, true) { name = "Zipline Coil", wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
            t.SetPixels(px);
            t.Apply(true, true);
            return t;
        }

        /// <summary>
        /// The line's texture (unchanged since v1.1): three strands twisting along the rope. <paramref name="mask"/>:
        /// grey, bright on the strands and dark in the grooves (the rope shader turns that into its own two colours);
        /// otherwise hemp coloured.
        /// </summary>
        private static Texture2D LineTexture(bool mask)
        {
            const int W = 32, H = 64;
            var light = mask ? new Color(1f, 1f, 1f) : new Color(0.86f, 0.74f, 0.52f);
            var dark = mask ? new Color(0.62f, 0.62f, 0.62f) : new Color(0.62f, 0.49f, 0.30f);
            var groove = mask ? new Color(0.12f, 0.12f, 0.12f) : new Color(0.33f, 0.24f, 0.13f);
            var px = new Color[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float u = (x + 0.5f) / W, v = (y + 0.5f) / H;
                    float phase = (u + v * 1.5f) * 3f;
                    float f = phase - Mathf.Floor(phase);
                    float bump = Mathf.Sin(f * Mathf.PI);
                    Color c = Color.Lerp(groove, Color.Lerp(dark, light, bump), Mathf.Clamp01(bump * 3f));
                    float fibre = 0.9f + 0.1f * Mathf.Sin((u * 29f + v * 53f) * Mathf.PI);
                    c *= fibre;
                    c.a = 1f;
                    px[y * W + x] = c;
                }
            var t = new Texture2D(W, H, TextureFormat.RGB24, true) { name = "Zipline Rope", wrapMode = TextureWrapMode.Repeat, anisoLevel = 4 };
            t.SetPixels(px);
            t.Apply(true, true);
            return t;
        }
    }
}
