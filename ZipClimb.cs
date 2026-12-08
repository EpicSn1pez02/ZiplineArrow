using System;
using System.Collections.Generic;
using Alta.Global;
using Features.Climbing;
using HarmonyLib;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// Climbing the line (each player's own game).
    ///
    /// The game's climbing grabs any collider on one of its climbing layers that's near your closed hand, and only if
    /// your climbing skill allows it (ClimbingHand checks the unlock itself). So each line gets a row of thin capsule
    /// colliders along its curve, on a climbing layer: players with the skill can grab the rope and pull themselves
    /// along it hand over hand, the game's own way. Players without it can't.
    ///
    /// Holding the rope costs no climbing stamina: while a hand grips one of these colliders its stamina neither
    /// drains nor refills, and a hand that's run out can still grab the rope.
    ///
    /// The colliders are triggers when the game's queries can see triggers, so nothing bumps into the rope. If not,
    /// they're solid, but the local player's own body ignores them (so riding and walking under it aren't blocked).
    /// </summary>
    internal static class ZipClimb
    {
        private static readonly HashSet<Collider> rope = new HashSet<Collider>();
        private static readonly List<GameObject> roots = new List<GameObject>();
        private static readonly AccessTools.FieldRef<ClimbingHand, PlayerUnlock> UnlockOf =
            AccessTools.FieldRefAccess<ClimbingHand, PlayerUnlock>("unlock");
        private static float nextCheck, nextDiag;
        private static readonly Collider[] probe = new Collider[16];
        private static readonly AccessTools.FieldRef<HandStaminaManager, ClimbingHand> HandOf =
            AccessTools.FieldRefAccess<HandStaminaManager, ClimbingHand>("hand");
        private static readonly AccessTools.FieldRef<ClimbingHand, Collider> GripOf =
            AccessTools.FieldRefAccess<ClimbingHand, Collider>("collider");
        private static int layer = -1;
        private static bool logged;

        private const float Segment = 1.2f;   // metres of rope per collider

        public static void Install(HarmonyLib.Harmony harmony)
        {
            try
            {
                harmony.Patch(AccessTools.Method(typeof(HandStaminaManager), nameof(HandStaminaManager.Process)),
                    prefix: new HarmonyMethod(typeof(ZipClimb).GetMethod(nameof(BeforeStamina))));
                harmony.Patch(AccessTools.PropertyGetter(typeof(HandStaminaManager), nameof(HandStaminaManager.HasStamina)),
                    postfix: new HarmonyMethod(typeof(ZipClimb).GetMethod(nameof(AfterHasStamina))));
            }
            catch (Exception e)
            {
                Core.Log.Warning("Couldn't hook climbing stamina; climbing the rope will use stamina: " + e.Message);
            }
        }

        /// <summary>The local player's climbing handler (null until they're in the world).</summary>
        private static ClimbingHandler Handler
        {
            get
            {
                var me = PlayerController.Current as SmoothLocomotionPlayerController;
                Climber c = me != null && me.SmoothLocomotion != null ? me.SmoothLocomotion.GetComponent<Climber>() : null;
                return c != null ? c.ClimbingHandler : null;
            }
        }

        /// <summary>
        /// A layer the local player's hands can climb right now. The handler's mask is the live one (an unlock can
        /// swap in its own), so it wins over the settings' mask.
        /// </summary>
        private static int Layer
        {
            get
            {
                if (layer >= 0) return layer;
                int mask = LiveMask();
                for (int i = 0; i < 32; i++) if ((mask & (1 << i)) != 0) { layer = i; break; }
                if (layer < 0) layer = 0;
                return layer;
            }
        }

        private static int LiveMask()
        {
            int mask = 0;
            try { mask = Handler?.LayerMask.value ?? 0; } catch { }
            if (mask == 0) try { mask = GlobalSettings<ClimbingSettings>.Instance.LayerMask.value; } catch { }
            return mask != 0 ? mask : 9472;   // the game's default climbing layers
        }

        /// <summary>
        /// Every frame (players' games): keeps the rope on a layer the hands can climb, takes it away from climbing
        /// while you ride (the bow hand sits right on the rope and the game grabbed it, fighting the ride), and
        /// logs why a hand reaching for the rope didn't grab it.
        /// </summary>
        public static void Tick()
        {
            DropLostRope();
            if (roots.Count == 0) return;
            roots.RemoveAll(r => r == null);
            bool on = !ZipRider.Riding;
            foreach (GameObject r in roots) if (r.activeSelf != on) r.SetActive(on);

            if (Time.unscaledTime >= nextCheck)
            {
                nextCheck = Time.unscaledTime + 1f;
                int mask = LiveMask();
                if (layer >= 0 && (mask & (1 << layer)) == 0)
                {
                    layer = -1;
                    int now = Layer;
                    foreach (GameObject r in roots)
                        foreach (Transform t in r.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = now;
                    if (Core.Verbose.Value) Core.Log.Msg($"Your climbing layers changed (mask {mask}); the rope is now on layer {now}.");
                }
            }
            if (on && Core.Verbose.Value) Diagnose();
        }

        /// <summary>A free hand closed right by the rope but not holding it: log what the game's grab saw.</summary>
        private static void Diagnose()
        {
            if (Time.unscaledTime < nextDiag) return;
            ClimbingHandler h = Handler;
            if (h == null) return;
            foreach (ClimbingHand hand in new[] { h.LeftHand, h.RightHand })
            {
                try
                {
                    if (hand == null || hand.IsClimbing || hand.Controller == null) continue;
                    if (!(bool)hand.Controller.PlayerInput.ActionsManager[ControllerActionType.Interact]) continue;
                    Vector3 at = hand.Controller.GripPoint.position;
                    float best = float.MaxValue;
                    foreach (ZipAnchor line in ZipRope.Lines)
                        if (line != null && line.State == ZipAnchor.Mode.Linked)
                        { ZipCurve.Closest(line.A, line.B, line.SagMetres, at, out float d); best = Mathf.Min(best, d); }
                    if (best > 0.2f) continue;
                    nextDiag = Time.unscaledTime + 2f;
                    float radius = h.Settings.GrabRadius;
                    int n = Physics.OverlapSphereNonAlloc(at, radius, probe, h.LayerMask);
                    int ropeHits = 0;
                    for (int i = 0; i < n; i++) if (rope.Contains(probe[i])) ropeHits++;
                    bool skill = true;
                    try { PlayerUnlock u = UnlockOf(hand); skill = u == null || hand.Controller.PlayerController.NetworkPlayer.UnlockManager.Check(u); } catch { }
                    int interactables = hand.Controller.Interactor != null ? hand.Controller.Interactor.OverlapInteractables.Count : -1;
                    Core.Log.Msg($"Climb check: {hand.Controller.name} closed {best * 100f:0} cm from the rope but didn't grab. " +
                                 $"Grab radius {radius * 100f:0.#} cm, mask {h.LayerMask.value}, rope layer {Layer}, overlap found {n} collider(s) ({ropeHits} rope), " +
                                 $"climbing skill {(skill ? "yes" : "NO")}, interactables in reach {interactables}, triggers seen {Physics.queriesHitTriggers}.");
                }
                catch (Exception e) { nextDiag = Time.unscaledTime + 5f; Core.Log.Warning("Climb check: " + e.Message); }
            }
        }

        /// <summary>Gives a built line its climbable colliders (replacing any it had).</summary>
        public static void Build(GameObject holder, List<Vector3> curve, float radius)
        {
            Clear(holder);
            if (!Core.Climbable.Value || curve.Count < 2) return;
            var root = new GameObject("Zipline Climb");
            root.layer = Layer;
            root.transform.SetParent(holder.transform, false);
            roots.Add(root);
            root.SetActive(!ZipRider.Riding);
            bool trigger = Physics.queriesHitTriggers;
            Collider[] mine = LocalBodyColliders();
            float r = Mathf.Max(radius, 0.035f);   // a little fatter than it looks, so a hand finds it

            // Walk the curve and drop a capsule every Segment metres.
            int start = 0;
            float run = 0f;
            for (int i = 1; i < curve.Count; i++)
            {
                run += Vector3.Distance(curve[i - 1], curve[i]);
                if (run < Segment && i < curve.Count - 1) continue;
                Vector3 a = curve[start], b = curve[i];
                Vector3 d = b - a;
                if (d.sqrMagnitude > 1e-4f)
                {
                    var go = new GameObject("Rope");
                    go.layer = Layer;
                    go.transform.SetParent(root.transform, false);
                    go.transform.position = (a + b) * 0.5f;
                    go.transform.rotation = Quaternion.LookRotation(d);
                    var c = go.AddComponent<CapsuleCollider>();
                    c.direction = 2;
                    c.radius = r;
                    c.height = d.magnitude + r * 2f;
                    c.isTrigger = trigger;
                    foreach (Collider body in mine) if (body != null) Physics.IgnoreCollision(c, body, true);
                    rope.Add(c);
                }
                start = i;
                run = 0f;
            }
            if (!logged && Core.Verbose.Value)
            {
                logged = true;
                Core.Log.Msg($"Zipline ropes are climbable (layer {Layer}, {(trigger ? "trigger" : "solid")} colliders); holding them costs no stamina.");
            }
        }

        /// <summary>
        /// Lets go of a rope that's gone. The game's climbing keeps hold of its grip point even after the collider
        /// under it is destroyed, so a player climbing a line that came down hung in the air (and drifted the way
        /// they'd been moving). Any hand still gripping one of our colliders once it's destroyed or switched off
        /// breaks its grip, and the player falls as if they'd let go.
        /// </summary>
        private static void DropLostRope()
        {
            if (rope.Count == 0) return;
            ClimbingHandler h = Handler;
            if (h != null)
            {
                foreach (ClimbingHand hand in new[] { h.LeftHand, h.RightHand })
                {
                    try
                    {
                        if (hand == null || !hand.IsClimbing) continue;
                        Collider c = GripOf(hand);
                        if (ReferenceEquals(c, null) || !rope.Contains(c)) continue;
                        if (c != null && c.enabled && c.gameObject.activeInHierarchy) continue;   // still there
                        hand.BreakGrip(isVoluntary: false);
                        if (Core.Verbose.Value) Core.Log.Msg("The rope you were climbing is gone; let go of it.");
                    }
                    catch (Exception e) { if (Core.Verbose.Value) Core.Log.Warning("Letting go of a lost rope: " + e.Message); }
                }
            }
            rope.RemoveWhere(c => c == null);   // destroyed with their line
        }

        /// <summary>Breaks any local hand's grip on colliders under this holder (before they're destroyed).</summary>
        public static void ReleaseFrom(GameObject holder)
        {
            if (holder == null || rope.Count == 0) return;
            ClimbingHandler h = Handler;
            if (h == null) return;
            foreach (ClimbingHand hand in new[] { h.LeftHand, h.RightHand })
            {
                try
                {
                    if (hand == null || !hand.IsClimbing) continue;
                    Collider c = GripOf(hand);
                    if (c != null && rope.Contains(c) && c.transform.IsChildOf(holder.transform)) hand.BreakGrip(isVoluntary: false);
                }
                catch { }
            }
        }

        public static void Clear(GameObject holder)
        {
            if (holder == null) return;
            Transform old = holder.transform.Find("Zipline Climb");
            if (old == null) return;
            ReleaseFrom(holder);
            foreach (Collider c in old.GetComponentsInChildren<Collider>(true)) rope.Remove(c);
            roots.Remove(old.gameObject);
            UnityEngine.Object.Destroy(old.gameObject);
        }

        private static Collider[] LocalBodyColliders()
        {
            PlayerController me = PlayerController.Current;
            return me != null ? me.GetComponentsInChildren<Collider>(true) : new Collider[0];
        }

        private static bool OnRope(ClimbingHand hand)
        {
            if (hand == null || !hand.IsClimbing) return false;
            Collider c = GripOf(hand);
            return c != null && rope.Contains(c);
        }

        /// <summary>Close enough to a rope that a grab would find it (so an empty hand can still take hold).</summary>
        private static bool NearRope(ClimbingHand hand)
        {
            if (hand?.Controller == null || rope.Count == 0) return false;
            Vector3 at = hand.Controller.transform.position;
            foreach (ZipAnchor line in ZipRope.Lines)
            {
                if (line == null || line.State != ZipAnchor.Mode.Linked) continue;
                ZipCurve.Closest(line.A, line.B, line.SagMetres, at, out float d);
                if (d < 0.35f) return true;
            }
            return false;
        }

        /// <summary>Harmony prefix: a hand on the rope neither drains nor refills.</summary>
        public static bool BeforeStamina(HandStaminaManager __instance)
        {
            try { return !OnRope(HandOf(__instance)); }
            catch { return true; }
        }

        /// <summary>Harmony postfix: a hand on (or reaching for) the rope always has stamina for it.</summary>
        public static void AfterHasStamina(HandStaminaManager __instance, ref bool __result)
        {
            if (__result) return;
            try
            {
                ClimbingHand hand = HandOf(__instance);
                if (OnRope(hand) || (!hand.IsClimbing && NearRope(hand))) __result = true;
            }
            catch { }
        }
    }
}
