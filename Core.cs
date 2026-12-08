using System;
using MelonLoader;
using UnityEngine;

[assembly: MelonInfo(typeof(ZiplineArrow.Core), "Zipline Arrow", "1.5.4", "Epic")]
[assembly: MelonGame("Alta", "A Township Tale")]
[assembly: MelonOptionalDependencies("SyncLib")]

namespace ZiplineArrow
{
    /// <summary>
    /// Zipline Arrow: an arrow shaft with a coil of rope tied round it, made at the workbench from an arrow shaft and a
    /// rope clump. Shoot it into something and it sticks there, holding one end of the rope; the rope then trails back
    /// to your bow and loads onto the next arrow you shoot. Where that one sticks, the rope pulls tight between the two:
    /// a zipline. Hook your bow over the line (touch it while holding the trigger) and ride it down.
    /// Install on the server and on every client.
    /// </summary>
    public sealed class Core : MelonMod
    {
        internal static Core Instance { get; private set; }
        internal static MelonLogger.Instance Log => Instance.LoggerInstance;

        // server
        internal static MelonPreferences_Entry<float> MaxLength;
        internal static MelonPreferences_Entry<float> MinLength;
        internal static MelonPreferences_Entry<float> WaitSeconds;
        internal static MelonPreferences_Entry<bool> SecondMustBeZipline;
        internal static MelonPreferences_Entry<bool> AutoLoadSecond;
        // shared look (server sends it with the line, so every game draws the same curve the rider follows)
        internal static MelonPreferences_Entry<float> Sag;
        // riding (each player's own game)
        internal static MelonPreferences_Entry<float> GrabReach;
        internal static MelonPreferences_Entry<bool> HookWithTrigger;
        internal static MelonPreferences_Entry<float> MaxSpeed;
        internal static MelonPreferences_Entry<float> Gravity;
        internal static MelonPreferences_Entry<float> Friction;
        internal static MelonPreferences_Entry<float> HookHeight;
        internal static MelonPreferences_Entry<float> RopeThickness;
        internal static MelonPreferences_Entry<bool> Climbable;
        internal static MelonPreferences_Entry<bool> Verbose;

        public override void OnInitializeMelon()
        {
            Instance = this;
            var cat = MelonPreferences.CreateCategory("ZiplineArrow", "Zipline Arrow");
            MaxLength = cat.CreateEntry("MaxLength", 120f,
                description: "Longest zipline in metres. A second arrow that lands further away than this doesn't take the rope. Server.");
            MinLength = cat.CreateEntry("MinLength", 3f,
                description: "Shortest zipline in metres. Server.");
            WaitSeconds = cat.CreateEntry("WaitSeconds", 90f,
                description: "How long the rope stays loaded on your bow after the first arrow sticks, waiting for the second shot. Server.");
            SecondMustBeZipline = cat.CreateEntry("SecondMustBeZipline", false,
                description: "false: the rope loads onto whatever arrow you shoot next. true: the far end needs a second Zipline Arrow. Server.");
            AutoLoadSecond = cat.CreateEntry("AutoLoadSecond", true,
                description: "true: when the first arrow sticks, a copy of it (same arrowhead and feathers) appears nocked on your bow to carry the rope. It vanishes again if the rope is dropped or its line comes down. false: your own next arrow carries it. Server.");
            Sag = cat.CreateEntry("Sag", 0.02f,
                description: "How much the line droops in the middle, as a share of its length (0.02 = 2 m on a 100 m line). You ride along the same curve. Server.");
            GrabReach = cat.CreateEntry("GrabReach", 0.3f,
                description: "How close (m) your bow has to be to the line to hook on. Your game.");
            HookWithTrigger = cat.CreateEntry("HookWithTrigger", true,
                description: "true: touch the line with your bow while holding the trigger to hook on; let go of the trigger to drop off. false: touching the line hooks on by itself; press the trigger to drop off. Your game.");
            MaxSpeed = cat.CreateEntry("MaxSpeed", 16f,
                description: "Top speed on the line (m/s). Your game.");
            Gravity = cat.CreateEntry("Gravity", 1f,
                description: "How strongly a slope speeds you up (1 = real gravity along the line). Your game.");
            Friction = cat.CreateEntry("Friction", 0.6f,
                description: "Rolling friction (m/s every second). On a level line you slowly coast to a stop. Your game.");
            // v1.0 hung the body a fixed distance under the line, so the bow could sink through the rope.
            cat.DeleteEntry("HangDrop");
            HookHeight = cat.CreateEntry("HookHeight", 0.04f,
                description: "While riding, how far (m) above the rope your bow's arrow rest is kept, so the bow sits over the line. Your game.");
            Climbable = cat.CreateEntry("Climbable", true,
                description: "true: players with the climbing skill can grab the line and climb along it, using no climbing stamina. Your game.");
            RopeThickness = cat.CreateEntry("RopeThickness", 2.4f,
                description: "Rope thickness in cm. Looks only.");
            Verbose = cat.CreateEntry("Verbose", false,
                description: "Log shots, anchors, lines and rides (handy while testing).");
            cat.SaveToFile(false);

            HarmonyInstance.Patch(typeof(Shooter).GetMethod("Shoot", new[] { typeof(Pickup), typeof(float), typeof(bool), typeof(Vector3) }),
                postfix: new HarmonyLib.HarmonyMethod(typeof(ZipServer).GetMethod(nameof(ZipServer.AfterShoot))));

            ZipClimb.Install(HarmonyInstance);

            // A server-side nock (the auto-loaded second arrow) ran the bow's knock sound, which throws on a server.
            var knocked = HarmonyLib.AccessTools.Method(typeof(BowString), "ArrowKnocked");
            if (knocked != null) HarmonyInstance.Patch(knocked, prefix: new HarmonyLib.HarmonyMethod(typeof(ZipServer).GetMethod(nameof(ZipServer.BeforeArrowKnocked))));
            else LoggerInstance.Warning("Couldn't find BowString.ArrowKnocked; the server may fail to load the second arrow.");

            // The workbench recipe goes through SyncLib (the same way the Town Fishing rod and Round Parachute add
            // theirs). Without SyncLib the arrow still works; it's just spawn-only.
            try { HookBench(); }
            catch (Exception e) { LoggerInstance.Warning("SyncLib isn't installed, so there's no workbench recipe (spawn the arrow instead): " + e.GetType().Name); }
        }

        // Kept in its own method so a missing SyncLib.dll only fails here, not the whole mod.
        private void HookBench() => BenchRecipe.Hook(this);

        public override void OnLateInitializeMelon()
        {
            try
            {
                ZipItem.Register(LoggerInstance);
            }
            catch (Exception e)
            {
                LoggerInstance.Error("The Zipline Arrow failed to register; the mod is disabled: " + e);
            }
        }

        public override void OnUpdate()
        {
            try { ZipServer.Tick(); } catch (Exception e) { LoggerInstance.Error("Zipline server tick: " + e); }
            try { ZipRider.Tick(); } catch (Exception e) { LoggerInstance.Error("Zipline ride tick: " + e); }
            try { if (!ApplicationManager.IsHeadless) ZipClimb.Tick(); } catch (Exception e) { LoggerInstance.Error("Zipline climb tick: " + e); }
        }

        public override void OnLateUpdate()
        {
            try { ZipRope.DrawAll(); } catch (Exception e) { LoggerInstance.Error("Zipline rope drawing: " + e); }
        }
    }
}
