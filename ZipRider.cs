using System.Collections.Generic;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// Riding a line with your bow (each player's own game).
    ///
    /// Hold your bow up to a line, close enough that it touches (GrabReach), and pull the bow hand's trigger: the bow
    /// hooks over the rope like a zipline handle and you slide along it, hanging under it. Let go of the trigger to drop
    /// off (with HookWithTrigger off, touching the line hooks you on and a trigger press drops you off).
    /// Downhill you speed up (Gravity), on the level you coast and slowly stop (Friction), and you brake to a stop just
    /// short of either end and hang there until you let go. Letting go keeps your speed, so you fly off the line.
    /// </summary>
    internal static class ZipRider
    {
        private sealed class HeldBow
        {
            public Bow Bow;
            public Interactor Hand;
        }

        private static readonly List<Bow> bows = new List<Bow>();
        private static readonly List<HeldBow> held = new List<HeldBow>();
        private static float nextScan;

        // riding
        private static ZipPull pull;
        private static HeldBow riding;
        private static bool wasPressed = true;
        private static float releasedFor;
        private const float ReleaseGrace = 0.2f;
        private static ZipAnchor blockedLine;   // just dropped off this one: it doesn't grab again until the bow leaves it

        // the trigger: the bow hand's trigger hooks on, so it mustn't also toggle the grab while near a line
        private static Interactor blockedHand;
        private static ControllerActionProxy toggleAction;
        private static bool previousToggleEnabled;

        public static bool Riding => riding != null;

        public static void Tick()
        {
            if (ApplicationManager.IsHeadless) return;
            FindHeldBows();

            if (riding != null)
            {
                RideTick();
                return;
            }
            if (ZipRope.Lines.Count == 0 || held.Count == 0) { BlockToggle(null); wasPressed = true; return; }

            HeldBow near = null;
            ZipAnchor nearLine = null;
            float nearS = 0f, nearD = float.MaxValue;
            foreach (HeldBow h in held)
                foreach (ZipAnchor line in ZipRope.Lines)
                {
                    if (line == null || line.State != ZipAnchor.Mode.Linked) continue;
                    float s = ZipCurve.Closest(line.A, line.B, line.SagMetres, Point(h), out float d);
                    if (d < nearD) { nearD = d; near = h; nearLine = line; nearS = s; }
                }
            float reach = Mathf.Clamp(Core.GrabReach.Value, 0.05f, 2f);
            BlockToggle(nearD < 3f ? near?.Hand : null);
            if (near == null) return;

            bool pressed = Pressed(near.Hand);
            wasPressed = pressed;
            if (blockedLine != null && (nearLine != blockedLine || nearD > reach * 1.5f)) blockedLine = null;
            if (nearD > reach || nearLine == blockedLine) return;

            // Trigger mode: touching the line while the trigger is held hooks on. Auto mode: touching it with the trigger up.
            if (Core.HookWithTrigger.Value ? !pressed : pressed) return;
            Hook(near, nearLine, nearS);
        }

        // =====================================================================================

        private static void Hook(HeldBow h, ZipAnchor line, float s)
        {
            pull = ZipPull.For(h.Hand);
            if (pull == null) return;
            riding = h;
            releasedFor = 0f;
            pull.Begin(line, s, () => Point(h));
            Sounds.Play(SoundEffect.ClimbGrab, Point(h));
            h.Hand.Controller?.TriggerHaptic(0.8f, 0.07f);
            if (Core.Verbose.Value) Core.Log.Msg($"Hooked onto a {line.Length:0.#} m zipline {s * 100f:0}% of the way along.");
        }

        private static void RideTick()
        {
            HeldBow h = riding;
            string why = null;
            if (h.Bow == null || h.Hand == null || !Holds(h.Hand, h.Bow)) why = "the bow left your hand";
            else if (pull == null || !pull.IsRiding) why = pull != null ? pull.StopReason : "the ride stopped";
            else
            {
                bool pressed = Pressed(h.Hand);
                bool pulled = pressed && !wasPressed;
                wasPressed = pressed;
                // The trigger has to stay up for a moment: a flicker of the finger (rides of 0.1 s in the last
                // test) doesn't drop you.
                releasedFor = pressed ? 0f : releasedFor + Time.unscaledDeltaTime;
                if (Core.HookWithTrigger.Value ? releasedFor > ReleaseGrace : pulled) why = "you let go";
            }
            if (why == null)
            {
                float speed = Mathf.Abs(pull.Speed);
                h.Hand.Controller?.TriggerHaptic(0.04f + 0.25f * Mathf.Clamp01(speed / 14f), 0.02f);
                return;
            }
            Drop(why);
        }

        private static void Drop(string why)
        {
            HeldBow h = riding;
            riding = null;
            if (pull != null)
            {
                blockedLine = pull.Line;
                pull.End();
            }
            if (h?.Bow != null) Sounds.Play(SoundEffect.ClimbGrab, Point(h));
            wasPressed = true;
            if (Core.Verbose.Value) Core.Log.Msg("Off the zipline: " + why + ".");
        }

        /// <summary>The line was taken down; anyone on it falls off.</summary>
        public static void LineGone(ZipAnchor line)
        {
            if (riding != null && pull != null && pull.Line == line) Drop("the line came down");
        }

        // =====================================================================================
        //  The local player's bows
        // =====================================================================================

        private static void FindHeldBows()
        {
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + 1f;
                bows.Clear();
                bows.AddRange(Object.FindObjectsOfType<Bow>());
            }
            held.Clear();
            foreach (Bow b in bows)
            {
                if (b == null || b.Pickup == null || b.Pickup.IsDocked) continue;
                foreach (Interactor i in b.Pickup.Interactors)
                    if (i != null && i.IsLocal && i.Controller != null && i.Input != null) { held.Add(new HeldBow { Bow = b, Hand = i }); break; }
            }
            if (riding != null)
                foreach (HeldBow h in held)
                    if (h.Bow == riding.Bow) { riding.Hand = h.Hand; break; }
        }

        private static bool Holds(Interactor hand, Bow bow)
        {
            foreach (HeldBow h in held) if (h.Bow == bow && h.Hand == hand) return true;
            return false;
        }

        /// <summary>The bit of the bow that goes over the rope: the arrow rest just above your hand.</summary>
        private static Vector3 Point(HeldBow h)
        {
            Transform rest = h.Bow.RightHandRest;
            return rest != null ? rest.position : h.Hand.transform.position;
        }

        /// <summary>Where this game's player is holding a bow (for the loaded rope to trail to).</summary>
        public static bool TryLocalBowPoint(out Vector3 at)
        {
            if (held.Count > 0 && held[0].Bow != null) { at = Point(held[0]); return true; }
            at = Vector3.zero;
            return false;
        }

        private static bool Pressed(Interactor hand)
        {
            ControllerInput input = hand.Input.RawInput;
            return input.SecondaryAxis > (wasPressed ? 0.35f : 0.65f) || input.GrabAssist.State;
        }

        /// <summary>While the bow is near a line, its trigger is ours: it doesn't toggle the grab or use grab assist.</summary>
        private static void BlockToggle(Interactor hand)
        {
            if (hand == blockedHand) return;
            if (blockedHand != null)
            {
                blockedHand.GetGrabAssistBlock -= BlockAssist;
                if (toggleAction != null) toggleAction.IsEnabled = previousToggleEnabled;
            }
            blockedHand = hand;
            toggleAction = null;
            if (hand == null) return;
            hand.GetGrabAssistBlock += BlockAssist;
            toggleAction = hand.Actions[ControllerActionType.ToggleGrab];
            if (toggleAction != null)
            {
                previousToggleEnabled = toggleAction.IsEnabled;
                toggleAction.IsEnabled = false;
            }
        }

        private static void BlockAssist(ref bool blocked) => blocked = true;
    }
}
