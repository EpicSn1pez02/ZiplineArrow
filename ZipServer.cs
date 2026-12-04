using System;
using System.Collections.Generic;
using System.Linq;
using Alta.Crafting;
using Alta.Inventory;
using Alta.Networking;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// Server side. It follows every shot:
    ///
    /// 1. A Zipline Arrow is shot. When it sticks into something that doesn't move, its end of the rope is fixed there
    ///    (point A) and the rope is loaded on the archer's bow: the arrow goes to Waiting.
    /// 2. The archer's next shot (any arrow, or only another Zipline Arrow if SecondMustBeZipline) carries the rope.
    ///    When that arrow sticks (point B) between MinLength and MaxLength away, the rope pulls tight: the first arrow
    ///    goes to Linked with A and B. If the second arrow doesn't stick, the rope stays loaded for another try.
    /// 3. The line lasts until either arrow is pulled out or knocked loose.
    ///
    /// Waiting runs out after WaitSeconds, or when the archer leaves.
    /// </summary>
    internal static class ZipServer
    {
        private sealed class Flight
        {
            public Arrow Arrow;
            public ZipAnchor Anchor;      // the first arrow's anchor (a first shot), or the waiting anchor (a second shot)
            public bool IsSecond;
            public Player Shooter;
            public float StartTime, StoppedAt = -1f;
        }

        private sealed class Waiting
        {
            public ZipAnchor Anchor;
            public Player Archer;
            public float Until;
            public NetworkEntity Carrier;   // the second arrow the server loaded into their bow (null if none)
        }

        private sealed class Line
        {
            public ZipAnchor Anchor;
            public Arrow Far;
            public Vector3 A, B;
            public NetworkEntity Carrier;   // the far arrow, when it was the one the server made (it goes when the line does)
        }

        private static readonly List<Flight> flights = new List<Flight>();
        private static readonly Dictionary<int, Waiting> waiting = new Dictionary<int, Waiting>();
        private static readonly List<Line> lines = new List<Line>();

        // Server-made second arrows and every part the server fitted to them. A part pulled off its arrow is removed
        // at once, and when the arrow goes its parts go with it wherever they are, so a loaded arrow can't be
        // stripped for free arrowheads and feathers.
        private static readonly Dictionary<NetworkEntity, List<NetworkEntity>> carriers = new Dictionary<NetworkEntity, List<NetworkEntity>>();
        // Loaded copies that appeared in the world, to be checked once they've had a moment to be claimed by a rope.
        private static readonly List<KeyValuePair<NetworkEntity, float>> appeared = new List<KeyValuePair<NetworkEntity, float>>();
        private static float nextCheck;
        private const float MaxFlightSeconds = 10f;
        /// <summary>How long after the flight ends the arrow has to be stuck (the embed can land a moment later).</summary>
        private const float SettleSeconds = 0.6f;
        /// <summary>How far an end may move before the line counts as pulled loose.</summary>
        private const float Slip = 0.3f;

        // =====================================================================================
        //  Shots
        // =====================================================================================

        /// <summary>Harmony postfix on <see cref="Shooter.Shoot"/>. Runs on the server when the shot reaches it, and in the archer's own game.</summary>
        public static void AfterShoot(Shooter __instance, Pickup pickup, bool isFromNetwork)
        {
            try
            {
                if (!NetworkSceneManager.IsServer)
                {
                    if (!isFromNetwork && pickup != null) ZipRope.LocalShot(pickup);
                    return;
                }
                if (pickup == null) return;
                Arrow arrow = pickup.GetComponent<Arrow>();
                if (arrow == null) return;
                Player shooter = pickup.LastPlayerInteractor != null ? pickup.LastPlayerInteractor.NetworkPlayer : null;
                if (shooter == null && __instance != null) shooter = NearestPlayer(__instance.transform.position, 3f);
                if (shooter?.UserInfo == null) return;
                int id = shooter.UserInfo.Identifier;
                string name = shooter.UserInfo.Username;
                ZipAnchor own = pickup.GetComponent<ZipAnchor>();

                // A rope loaded and waiting: this shot carries it.
                if (waiting.TryGetValue(id, out Waiting w) && w.Anchor != null && w.Anchor != own)
                {
                    if (own == null && Core.SecondMustBeZipline.Value)
                    {
                        if (Core.Verbose.Value) Core.Log.Msg($"{name} shot a plain arrow; the rope stays loaded for a Zipline Arrow (SecondMustBeZipline).");
                        return;
                    }
                    flights.RemoveAll(f => f.Shooter == shooter && f.IsSecond);
                    flights.Add(new Flight { Arrow = arrow, Anchor = w.Anchor, IsSecond = true, Shooter = shooter, StartTime = Time.time });
                    if (Core.Verbose.Value) Core.Log.Msg($"{name} shot the rope's second arrow.");
                    return;
                }
                if (own == null) return;

                // A new Zipline Arrow: its end of the rope goes wherever it sticks.
                Cut(own, "shot again");
                flights.Add(new Flight { Arrow = arrow, Anchor = own, IsSecond = false, Shooter = shooter, StartTime = Time.time });
                if (Core.Verbose.Value) Core.Log.Msg($"{name} shot a Zipline Arrow.");
            }
            catch (Exception e)
            {
                Core.Log.Error("Zipline shot check failed: " + e);
            }
        }

        public static void Tick()
        {
            if (!NetworkSceneManager.IsServer) return;
            TickFlights();
            if (Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 0.25f;
            TickWaiting();
            TickLines();
            TickCarriers();
        }

        private static void TickFlights()
        {
            for (int i = flights.Count - 1; i >= 0; i--)
            {
                Flight f = flights[i];
                string name = f.Shooter?.UserInfo?.Username ?? "?";
                if (f.Arrow == null || f.Arrow.Entity == null || f.Arrow.Entity.IsBeingDestroyed || f.Anchor == null)
                {
                    flights.RemoveAt(i);
                    continue;
                }
                float age = Time.time - f.StartTime;
                if (f.Arrow.IsInFlight && age < MaxFlightSeconds) continue;
                if (f.StoppedAt < 0f) f.StoppedAt = Time.time;

                string refused = StuckProblem(f.Arrow);
                if (refused != null && Time.time - f.StoppedAt < SettleSeconds) continue;   // give the embed a moment
                flights.RemoveAt(i);
                Vector3 at = f.Arrow.transform.position;

                if (!f.IsSecond)
                {
                    if (refused != null)
                    {
                        if (Core.Verbose.Value) Core.Log.Msg($"{name}'s Zipline Arrow {refused}: no anchor.");
                        continue;
                    }
                    StartWaiting(f.Anchor, f.Shooter, at);
                    continue;
                }

                // The second arrow.
                if (!waiting.TryGetValue(f.Shooter.UserInfo.Identifier, out Waiting w) || w.Anchor != f.Anchor) continue;   // the wait ran out meanwhile
                if (refused != null)
                {
                    if (Core.Verbose.Value) Core.Log.Msg($"{name}'s second arrow {refused}; the rope stays loaded.");
                    w.Until = Mathf.Max(w.Until, Time.time + 15f);
                    continue;
                }
                float length = Vector3.Distance(f.Anchor.A, at);
                if (length < Core.MinLength.Value || length > Core.MaxLength.Value)
                {
                    if (Core.Verbose.Value) Core.Log.Msg($"{name}'s second arrow stuck {length:0.#} m from the first (allowed {Core.MinLength.Value:0.#}-{Core.MaxLength.Value:0.#} m); the rope stays loaded.");
                    w.Until = Mathf.Max(w.Until, Time.time + 15f);
                    continue;
                }
                waiting.Remove(f.Shooter.UserInfo.Identifier);
                NetworkEntity carrier = w.Carrier != null && !w.Carrier.IsBeingDestroyed ? w.Carrier : null;
                bool farIsCarrier = carrier != null && carrier == f.Arrow.Entity;
                if (carrier != null && !farIsCarrier) DestroyCarrier(carrier, "another arrow carried the rope");
                Link(f.Anchor, f.Arrow, f.Anchor.A, at, f.Shooter, farIsCarrier ? carrier : null);
            }
        }

        /// <summary>Null when the arrow is stuck fast in something that doesn't move; otherwise why not.</summary>
        private static string StuckProblem(Arrow arrow)
        {
            Embeddable e = EmbeddableOf(arrow);
            if (e == null || !e.IsEmbedded) return "didn't stick into anything";
            if (e.EmbeddedInto != null && !e.EmbeddedInto.isKinematic) return "stuck into something that moves";
            if (arrow.Entity.CommonPickup != null && arrow.Entity.CommonPickup.Interactors.Count > 0) return "is being held";
            return null;
        }

        /// <summary>The arrow's own Embeddable, or its arrowhead's.</summary>
        private static Embeddable EmbeddableOf(Component arrow)
        {
            if (arrow == null) return null;
            Embeddable e = arrow.GetComponent<Embeddable>();
            if (e != null && e.IsEmbedded) return e;
            foreach (Embeddable c in arrow.GetComponentsInChildren<Embeddable>(true))
                if (c.IsEmbedded) return c;
            return e;
        }

        internal static bool IsEmbedded(Component arrow)
        {
            Embeddable e = EmbeddableOf(arrow);
            return e != null && e.IsEmbedded;
        }

        // =====================================================================================
        //  Waiting for the second shot
        // =====================================================================================

        private static void StartWaiting(ZipAnchor anchor, Player archer, Vector3 at)
        {
            int id = archer.UserInfo.Identifier;
            if (waiting.TryGetValue(id, out Waiting old))
            {
                if (old.Anchor != null && old.Anchor != anchor) old.Anchor.SetOnServer(ZipAnchor.Mode.Idle, 0, Vector3.zero, Vector3.zero, 0f);   // one loaded rope at a time
                DestroyCarrier(old.Carrier, "a new rope was loaded");
            }
            var w = new Waiting { Anchor = anchor, Archer = archer, Until = Time.time + Mathf.Max(5f, Core.WaitSeconds.Value) };
            waiting[id] = w;
            anchor.SetOnServer(ZipAnchor.Mode.Waiting, id, at, at, 0f);
            w.Carrier = LoadCarrier(anchor, archer);
            if (Core.Verbose.Value) Core.Log.Msg($"{archer.UserInfo.Username}'s Zipline Arrow stuck at {at}; the rope is loaded for their next shot ({Core.WaitSeconds.Value:0} s).");
        }

        private static void TickWaiting()
        {
            foreach (int id in waiting.Keys.ToList())
            {
                Waiting w = waiting[id];
                string why = null;
                if (w.Anchor == null || w.Anchor.Entity == null || w.Anchor.Entity.IsBeingDestroyed) why = "the arrow is gone";
                else if (w.Archer == null || w.Archer.PlayerController == null) why = "the archer left";
                else if (Time.time > w.Until && !flights.Any(f => f.Anchor == w.Anchor)) why = "nobody shot the second arrow in time";
                else if (Moved(w.Anchor, w.Anchor.A)) why = "the first arrow was pulled out";
                if (why == null) continue;
                waiting.Remove(id);
                DestroyCarrier(w.Carrier, why);
                if (w.Anchor != null && w.Anchor.State == ZipAnchor.Mode.Waiting) w.Anchor.SetOnServer(ZipAnchor.Mode.Idle, 0, Vector3.zero, Vector3.zero, 0f);
                if (Core.Verbose.Value) Core.Log.Msg($"A loaded zipline rope was dropped: {why}.");
            }
        }

        // =====================================================================================
        //  Lines
        // =====================================================================================

        private static void Link(ZipAnchor anchor, Arrow far, Vector3 a, Vector3 b, Player archer, NetworkEntity carrier)
        {
            float sag = ZipCurve.SagMetres(a, b, Core.Sag.Value);
            lines.RemoveAll(l => l.Anchor == anchor);
            lines.Add(new Line { Anchor = anchor, Far = far, A = a, B = b, Carrier = carrier });
            anchor.SetOnServer(ZipAnchor.Mode.Linked, archer.UserInfo.Identifier, a, b, sag);
            if (Core.Verbose.Value) Core.Log.Msg($"{archer.UserInfo.Username} strung a {Vector3.Distance(a, b):0.#} m zipline from {a} to {b} (drop {a.y - b.y:0.#} m).");
        }

        private static void TickLines()
        {
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                Line l = lines[i];
                string why = null;
                if (l.Anchor == null || l.Anchor.Entity == null || l.Anchor.Entity.IsBeingDestroyed) why = "the first arrow is gone";
                else if (l.Anchor.State != ZipAnchor.Mode.Linked) why = "replaced";
                else if (Moved(l.Anchor, l.A)) why = "the first arrow was pulled out";
                else if (l.Far == null || l.Far.Entity == null || l.Far.Entity.IsBeingDestroyed) why = "the second arrow is gone";
                else if (Moved(l.Far, l.B)) why = "the second arrow was pulled out";
                if (why == null) continue;
                lines.RemoveAt(i);
                DestroyCarrier(l.Carrier, "its line came down");
                if (l.Anchor != null && l.Anchor.State == ZipAnchor.Mode.Linked) l.Anchor.SetOnServer(ZipAnchor.Mode.Idle, 0, Vector3.zero, Vector3.zero, 0f);
                if (Core.Verbose.Value) Core.Log.Msg($"A zipline came down: {why}.");
            }
        }

        private static bool Moved(Component arrow, Vector3 at) =>
            arrow == null || (arrow.transform.position - at).sqrMagnitude > Slip * Slip || !IsEmbedded(arrow);

        /// <summary>Server: the arrow is being shot again (or reused); its old line, if any, goes.</summary>
        private static void Cut(ZipAnchor anchor, string why)
        {
            foreach (Line l in lines.Where(l => l.Anchor == anchor)) DestroyCarrier(l.Carrier, why);
            bool had = lines.RemoveAll(l => l.Anchor == anchor) > 0;
            foreach (int id in waiting.Where(kv => kv.Value.Anchor == anchor).Select(kv => kv.Key).ToList()) { DestroyCarrier(waiting[id].Carrier, why); waiting.Remove(id); had = true; }
            if (anchor.State != ZipAnchor.Mode.Idle) anchor.SetOnServer(ZipAnchor.Mode.Idle, 0, Vector3.zero, Vector3.zero, 0f);
            if (had && Core.Verbose.Value) Core.Log.Msg($"A zipline was taken down: {why}.");
        }

        /// <summary>The arrow was removed (picked into a quiver, destroyed, unloaded with its chunk).</summary>
        public static void AnchorGone(ZipAnchor anchor)
        {
            foreach (Line l in lines.Where(l => l.Anchor == anchor)) DestroyCarrier(l.Carrier, "the first arrow is gone");
            lines.RemoveAll(l => l.Anchor == anchor);
            foreach (int id in waiting.Where(kv => kv.Value.Anchor == anchor).Select(kv => kv.Key).ToList()) { DestroyCarrier(waiting[id].Carrier, "the first arrow is gone"); waiting.Remove(id); }
            flights.RemoveAll(f => f.Anchor == anchor);
        }

        // =====================================================================================
        //  The second arrow, loaded into the bow by the server
        // =====================================================================================

        /// <summary>
        /// Puts a copy of the first arrow (a Zipline Arrow with the same arrowhead and feathers) on the archer's bow
        /// string, nocked and ready, so the second end needs no arrow of their own. It only lasts while the rope does:
        /// if the rope is dropped, or the line it made comes down, the copy goes too (so it can't be kept as a free
        /// arrow). Returns null when there's no free bow to load (the archer's next shot carries the rope instead).
        /// </summary>
        private static NetworkEntity LoadCarrier(ZipAnchor first, Player archer)
        {
            if (!Core.AutoLoadSecond.Value) return null;
            string name = archer.UserInfo?.Username ?? "?";
            NetworkEntity shaft = null;
            try
            {
                BowString bow = HeldBowString(archer);
                if (bow == null || bow.StringDock == null)
                {
                    if (Core.Verbose.Value) Core.Log.Msg($"{name} isn't holding a bow, so no arrow was loaded; their next shot carries the rope.");
                    return null;
                }
                if (bow.StringDock.HasDockedPickup)
                {
                    if (Core.Verbose.Value) Core.Log.Msg($"{name} already has an arrow nocked; that one carries the rope.");
                    return null;
                }

                shaft = SpawnHelper.SpawnUnchunked(ZipItem.LoadedPrefabHash, SpawnData.Default);
                var parts = new List<NetworkEntity>();
                carriers[shaft] = parts;
                NeverSave(shaft);
                CraftingPart to = PartOf(shaft.gameObject), from = PartOf(first.gameObject);
                int fitted = 0;
                if (to != null && from != null)
                    for (int i = 0; i < from.Slots.Length && i < to.Slots.Length; i++)
                    {
                        CraftingPart had = from.Slots[i] != null ? from.Slots[i].ConnectedPart : null;
                        if (had == null || had.Entity == null || had.Entity.Prefab == null) continue;
                        NetworkEntity part = SpawnHelper.SpawnUnchunked(had.Entity.Prefab.Hash, SpawnData.Default);
                        CraftingPart cp = PartOf(part.gameObject);
                        if (cp != null && to.Slots[i].TryConnect(cp, false)) { fitted++; parts.Add(part); }
                        else part.SceneDestroy();
                    }
                // Docking fires the bow's "arrow knocked" handler, which plays a sound; the server has no audio, so
                // that handler is patched (BeforeArrowKnocked). If it still throws, the arrow may well be on the
                // string anyway, so judge by where it ended up, not by the exception.
                PickupDock.AllowedResult result;
                try { result = shaft.CommonPickup.DockInto(null, bow.StringDock, 1, isInstantMovementForced: true); }
                catch (Exception e)
                {
                    result = shaft.CommonPickup.IsDocked ? PickupDock.AllowedResult.Ok : PickupDock.AllowedResult.NoDock;
                    Core.Log.Warning("Nocking the second arrow threw; it " + (result == PickupDock.AllowedResult.Ok ? "is nocked anyway: " : "isn't nocked: ") + e);
                }
                if (result == PickupDock.AllowedResult.Ok && !shaft.CommonPickup.IsDocked) result = PickupDock.AllowedResult.NoDock;
                if (result != PickupDock.AllowedResult.Ok)
                {
                    Core.Log.Warning($"Couldn't nock the second arrow on {name}'s bow ({result}); their next shot carries the rope.");
                    DestroyCarrier(shaft, "it couldn't be nocked");
                    return null;
                }
                if (Core.Verbose.Value) Core.Log.Msg($"Loaded the rope's second arrow onto {name}'s bow ({fitted} part(s) copied from the first).");
                return shaft;
            }
            catch (Exception e)
            {
                Core.Log.Error("Loading the second arrow failed: " + e);
                DestroyCarrier(shaft, "loading it failed");
                return null;
            }
        }

        /// <summary>
        /// Harmony prefix on BowString.ArrowKnocked. Its last line plays the knock sound. A dedicated server does have
        /// an AudioManager, but switched off with its sound list cleared (AudioManager.Awake on headless), so
        /// SoundEffect.ArrowKnock.Resolve throws a NullReferenceException there. v1.2 only checked for a missing
        /// AudioManager, so the server still threw on every server-side nock. On a headless server this does the rest
        /// (the hand swap) and skips the sound.
        /// </summary>
        public static bool BeforeArrowKnocked(BowString __instance, Interactor interactor)
        {
            var audio = Alta.Utilities.SingletonBehaviour<AudioManager>.Instance;
            if (!ApplicationManager.IsHeadless && audio != null && audio.isActiveAndEnabled) return true;
            try { if (interactor != null && interactor.IsLocal) interactor.SwapInteract(__instance.Pickup); } catch { }
            return false;
        }

        private static CraftingPart PartOf(GameObject go) =>
            go.GetComponent<CraftingPart>() ?? go.GetComponentInChildren<CraftingPart>(true);

        /// <summary>The bow string of the bow this player is holding (server).</summary>
        private static BowString HeldBowString(Player player)
        {
            foreach (BowString s in UnityEngine.Object.FindObjectsOfType<BowString>())
            {
                Pickup bow = s.Bow != null ? s.Bow.Pickup : null;
                if (bow == null || bow.IsDocked) continue;
                if (bow.Interactors.Count > 0 && bow.LastPlayerInteractor != null && bow.LastPlayerInteractor.NetworkPlayer == player) return s;
            }
            return null;
        }

        /// <summary>Removes a server-made second arrow, with everything fitted to it and every part it was given.</summary>
        private static void DestroyCarrier(NetworkEntity carrier, string why)
        {
            if (carrier == null) return;
            try
            {
                if (carriers.TryGetValue(carrier, out List<NetworkEntity> parts))
                {
                    carriers.Remove(carrier);
                    foreach (NetworkEntity part in parts) Remove(part);
                }
                if (!carrier.IsBeingDestroyed)
                {
                    var all = carrier.GetComponentsInChildren<NetworkEntity>(true).Reverse().ToList();   // fitted parts first
                    foreach (NetworkEntity e in all) Remove(e);
                }
                if (Core.Verbose.Value) Core.Log.Msg($"Removed the rope's loaded second arrow: {why}.");
            }
            catch (Exception e)
            {
                Core.Log.Error("Removing the second arrow failed: " + e);
            }
        }

        /// <summary>
        /// Keeps a loaded arrow out of every save (the game's own SaveMode.Ignore, as fire bugs and seed spray use):
        /// a world save skips it, and its fitted parts with it, and when its chunk unloads it's removed instead of
        /// stored. So a server restart can't turn it into a free arrow.
        /// </summary>
        private static void NeverSave(NetworkEntity e)
        {
            if (e?.Prefab == null) return;
            if (e.CommonPickup != null) e.CommonPickup.BaseSaveMode = ATT.Saving.SaveMode.Ignore;
            if (e.Prefab.SaveMode != ATT.Saving.SaveMode.Ignore) e.Prefab.SaveMode = ATT.Saving.SaveMode.Ignore;
        }

        private static void Remove(NetworkEntity e)
        {
            if (e != null && !e.IsBeingDestroyed) e.SceneDestroy();
        }

        /// <summary>
        /// Every 0.25 s: a part pulled off a loaded arrow is removed at once; a loaded arrow that's gone takes its parts
        /// with it; and a loaded arrow no rope owns (one that came back from a save) is removed.
        /// </summary>
        private static void TickCarriers()
        {
            foreach (NetworkEntity carrier in carriers.Keys.ToList())
            {
                List<NetworkEntity> parts = carriers[carrier];
                if (carrier == null || carrier.IsBeingDestroyed)
                {
                    carriers.Remove(carrier);
                    foreach (NetworkEntity part in parts) Remove(part);
                    continue;
                }
                NeverSave(carrier);   // docking and sticking into things switch it back to saving with its parent
                for (int i = parts.Count - 1; i >= 0; i--)
                {
                    NetworkEntity part = parts[i];
                    if (part == null || part.IsBeingDestroyed) { parts.RemoveAt(i); continue; }
                    if (part.transform.IsChildOf(carrier.transform)) continue;
                    parts.RemoveAt(i);
                    Remove(part);
                    if (Core.Verbose.Value) Core.Log.Msg($"A part was pulled off a loaded second arrow ({part.name}); it was removed.");
                }
            }

            for (int i = appeared.Count - 1; i >= 0; i--)
            {
                if (Time.time < appeared[i].Value) continue;
                NetworkEntity e = appeared[i].Key;
                appeared.RemoveAt(i);
                if (e == null || e.IsBeingDestroyed || carriers.ContainsKey(e)) continue;
                var all = e.GetComponentsInChildren<NetworkEntity>(true).Reverse().ToList();
                foreach (NetworkEntity x in all) Remove(x);
                Core.Log.Msg("Removed a loaded zipline arrow that no rope owns (left over from a save).");
            }
        }

        /// <summary>A Zipline Arrow came into the world (server). A loaded copy gets checked a moment later.</summary>
        public static void AnchorAppeared(ZipAnchor anchor)
        {
            NetworkEntity e = anchor != null ? anchor.Entity : null;
            if (e?.Prefab == null || e.Prefab.Hash != ZipItem.LoadedPrefabHash) return;
            appeared.Add(new KeyValuePair<NetworkEntity, float>(e, Time.time + 3f));
        }

        private static Player NearestPlayer(Vector3 at, float within)
        {
            Player best = null;
            float bestD = within * within;
            foreach (var ip in Player.AllPlayers)
            {
                var p = ip as Player;
                if (p?.PlayerController == null) continue;
                Transform head = p.PlayerController.Head;
                Vector3 pos = head != null ? head.position : p.PlayerController.transform.position;
                float d = (pos - at).sqrMagnitude;
                if (d < bestD) { bestD = d; best = p; }
            }
            return best;
        }
    }
}
