using System.Collections.Generic;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// Draws the rope (players' games only).
    ///
    /// Waiting: a slack rope from the stuck arrow back to the archer (to their bow in their own game). Once they shoot
    /// the second arrow, their own game draws it paying out behind that arrow in flight.
    /// Linked: the line from A to B, drooping by the same curve the rider follows.
    /// </summary>
    internal static class ZipRope
    {
        private sealed class View
        {
            public ZipAnchor Anchor;
            public GameObject Go;
            public Mesh Mesh;
            public ZipAnchor.Mode BuiltMode = (ZipAnchor.Mode)99;
            public Vector3 BuiltA, BuiltB;
        }

        private static readonly Dictionary<ZipAnchor, View> views = new Dictionary<ZipAnchor, View>();
        private static readonly List<Vector3> pts = new List<Vector3>();
        private static readonly List<KeyValuePair<ZipAnchor, View>> gone = new List<KeyValuePair<ZipAnchor, View>>();

        // the local archer's second arrow, while it flies
        private static Transform carried;
        private static float carriedUntil;

        /// <summary>Every line that's up, for the rider.</summary>
        public static readonly List<ZipAnchor> Lines = new List<ZipAnchor>();

        private static float Radius => Mathf.Clamp(Core.RopeThickness.Value, 0.5f, 10f) / 200f;

        public static void Changed(ZipAnchor anchor)
        {
            if (anchor == null) return;
            if (anchor.State == ZipAnchor.Mode.Idle) { Forget(anchor); return; }
            if (!views.ContainsKey(anchor)) views[anchor] = new View { Anchor = anchor };
            Lines.Remove(anchor);
            if (anchor.State == ZipAnchor.Mode.Linked)
            {
                Lines.Add(anchor);
                if (carried != null && anchor.Archer == Me) carried = null;
            }
        }

        public static void Forget(ZipAnchor anchor)
        {
            Lines.Remove(anchor);
            if (anchor == null || !views.TryGetValue(anchor, out View v)) return;
            views.Remove(anchor);
            if (v.Go != null) { ZipClimb.ReleaseFrom(v.Go); Object.Destroy(v.Go); }
            if (v.Mesh != null) Object.Destroy(v.Mesh);
            ZipRider.LineGone(anchor);
        }

        /// <summary>This game's player shot an arrow: if their rope is loaded, it pays out behind this one.</summary>
        public static void LocalShot(Pickup pickup)
        {
            foreach (View v in views.Values)
                if (v.Anchor != null && v.Anchor.State == ZipAnchor.Mode.Waiting && v.Anchor.Archer == Me && v.Anchor.gameObject != pickup.gameObject)
                {
                    carried = pickup.transform;
                    carriedUntil = Time.time + 10f;
                    return;
                }
        }

        private static int Me => Player.Current?.UserInfo?.Identifier ?? -1;

        public static void DrawAll()
        {
            if (views.Count == 0 || ApplicationManager.IsHeadless) return;
            gone.Clear();
            foreach (var kv in views)
            {
                if (kv.Value.Anchor == null) { gone.Add(kv); continue; }
                Draw(kv.Value);
            }
            foreach (var kv in gone)
            {
                views.Remove(kv.Key);
                Lines.Remove(kv.Key);
                if (kv.Value.Go != null) { ZipClimb.ReleaseFrom(kv.Value.Go); Object.Destroy(kv.Value.Go); }
                if (kv.Value.Mesh != null) Object.Destroy(kv.Value.Mesh);
            }
        }

        private static void Draw(View v)
        {
            ZipAnchor anchor = v.Anchor;
            if (v.Go == null)
            {
                v.Go = new GameObject("Zipline Rope");
                v.Mesh = new Mesh { name = "Zipline Rope" };
                v.Mesh.MarkDynamic();
                v.Go.AddComponent<MeshFilter>().sharedMesh = v.Mesh;
                v.Go.AddComponent<MeshRenderer>().sharedMaterial = RopeMesh.Material;
            }

            // Tie the rope on at the coil when the arrow is where the server says (it is, unless it's just been pulled).
            Vector3 a = anchor.A;
            Vector3 coil = anchor.transform.TransformPoint(ZipItem.CoilCentre);
            if ((coil - a).sqrMagnitude < 1f) a = coil;

            if (anchor.State == ZipAnchor.Mode.Linked)
            {
                if (v.BuiltMode == ZipAnchor.Mode.Linked && v.BuiltA == a && v.BuiltB == anchor.B) return;
                float length = Vector3.Distance(a, anchor.B);
                int n = Mathf.Clamp(Mathf.CeilToInt(length / 0.4f), 12, 320);
                pts.Clear();
                for (int i = 0; i <= n; i++) pts.Add(ZipCurve.Point(a, anchor.B, anchor.SagMetres, (float)i / n));
                RopeMesh.Tube(pts, Radius, 7, 6f, v.Mesh, false);
                ZipClimb.Build(v.Go, pts, Radius);
                v.BuiltMode = ZipAnchor.Mode.Linked;
                v.BuiltA = a;
                v.BuiltB = anchor.B;
                return;
            }

            // Waiting: hangs slack from the arrow to the archer. Only a tight line can be climbed.
            if (v.BuiltMode == ZipAnchor.Mode.Linked) ZipClimb.Clear(v.Go);
            Vector3 b;
            bool mine = anchor.Archer == Me;
            if (mine && carried != null && Time.time < carriedUntil) b = carried.position;
            else if (mine && ZipRider.TryLocalBowPoint(out Vector3 bow)) b = bow;
            else if (!TryPlayerHand(anchor.Archer, out b)) { v.Go.SetActive(false); return; }
            v.Go.SetActive(true);
            float span = Vector3.Distance(a, b);
            float slack = Mathf.Clamp(span * 0.06f + 0.3f, 0.3f, 4f);
            int m = Mathf.Clamp(Mathf.CeilToInt(span / 0.5f), 8, 120);
            pts.Clear();
            for (int i = 0; i <= m; i++) pts.Add(ZipCurve.Point(a, b, slack, (float)i / m));
            RopeMesh.Tube(pts, Radius * 0.85f, 6, 6f, v.Mesh, false);
            v.BuiltMode = ZipAnchor.Mode.Waiting;
        }

        /// <summary>Roughly where another player's bow hand is (their body, chest high).</summary>
        private static bool TryPlayerHand(int id, out Vector3 at)
        {
            foreach (var ip in Player.AllPlayers)
                if (ip is Player p && p.UserInfo != null && p.UserInfo.Identifier == id && p.PlayerController != null)
                {
                    Transform head = p.PlayerController.Head;
                    at = head != null ? head.position - Vector3.up * 0.45f + head.forward * 0.3f : p.PlayerController.transform.position + Vector3.up * 1.2f;
                    return true;
                }
            at = Vector3.zero;
            return false;
        }
    }
}
