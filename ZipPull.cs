using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// Carries the local player along a line. It plugs into the game's own movement the same way climbing does (a
    /// <see cref="SmoothLocomotionModifier"/> on the player's SmoothLocomotion, like the Clockwork Grapple's pull): while
    /// riding it takes over the movement, with no gravity of its own, and keeps the body hanging under the bow's hook
    /// point as that slides along the line's curve.
    ///
    /// The slide: the slope speeds you up (Gravity x 9.81 x the line's downward slope), friction slows you a little,
    /// MaxSpeed caps it, and the last few metres before either end brake you to a stop 0.8 m short of the arrow.
    /// When the ride ends your speed along the line is handed to the game as your velocity, and fall damage counts from
    /// where you let go.
    ///
    /// The game asks every movement modifier "are you overriding movement?" and only listens to the last answer; when
    /// it isn't riding this one gives Climber's answer, so climbing keeps working.
    /// </summary>
    public sealed class ZipPull : SmoothLocomotionModifier
    {
        private const float EndGap = 0.8f;       // stop this far short of an arrow (m)
        private const float BrakeDecel = 7f;     // how hard you brake into an end (m/s^2)
        private const float StuckSeconds = 0.5f; // held back this long by a wall or the ground: you come off

        private static ZipPull instance;

        private Climber climber;
        private ZipAnchor line;
        private float s, speed, stuckFor;
        private float sideOffset, hang;   // the body's place under the rope: sideways (fades to 0) and how far below
        private System.Func<Vector3> hookPoint;   // where the bow's hook is right now (its arrow rest)

        public override bool CanOverrideMovement => true;

        public bool IsRiding => line != null;
        public ZipAnchor Line => line;
        /// <summary>Speed along the line (m/s); positive is toward B.</summary>
        public float Speed => speed;
        public string StopReason { get; private set; }

        public static ZipPull For(Interactor holder)
        {
            if (instance != null) return instance;
            var player = holder?.Controller?.PlayerController as SmoothLocomotionPlayerController;
            SmoothLocomotion loco = player != null ? player.SmoothLocomotion : null;
            if (loco == null)
            {
                Core.Log.Warning("Couldn't find the local player's movement; the zipline can't carry you.");
                return null;
            }
            instance = loco.gameObject.GetComponent<ZipPull>() ?? loco.gameObject.AddComponent<ZipPull>();
            return instance;
        }

        protected override void Awake()
        {
            base.Awake();
            climber = GetComponent<Climber>();
            locomotion.InitializeModifier(this);
        }

        protected override void OnDisable()
        {
            base.OnDisable();   // the game drops the modifier here
            if (instance == this) instance = null;
            line = null;
        }

        public void Begin(ZipAnchor onto, float at, System.Func<Vector3> hook)
        {
            hookPoint = hook;
            line = onto;
            StopReason = null;
            stuckFor = 0f;
            float length = Mathf.Max(0.1f, onto.Length);
            float gap = Mathf.Min(EndGap / length, 0.45f);
            s = Mathf.Clamp(at, gap, 1f - gap);
            Vector3 t = Tangent(out _);
            Vector3 rope = ZipCurve.Point(onto.A, onto.B, onto.SagMetres, s);
            Vector3 side = Vector3.Cross(Vector3.up, t);
            side = side.sqrMagnitude > 1e-4f ? side.normalized : Vector3.right;
            Vector3 body = locomotion.BodyCenter - rope;
            sideOffset = Mathf.Clamp(Vector3.Dot(body, side), -0.6f, 0.6f);
            hang = Mathf.Clamp(-body.y, 0.25f, 1.9f);
            speed = Vector3.Dot(locomotion.velocity, t);   // keep the speed you had along the line (a running jump)
            speed = Mathf.Clamp(speed, -MaxSpeed, MaxSpeed);
        }

        /// <summary>Stops riding; the player keeps their speed along the line.</summary>
        public void End()
        {
            if (line == null) return;
            Vector3 t = Tangent(out _);
            line = null;
            locomotion.velocity = t * speed;
            locomotion.TreatAsGrounded();
        }

        private static float MaxSpeed => Mathf.Clamp(Core.MaxSpeed.Value, 1f, 40f);

        private Vector3 Tangent(out float metresPerS)
        {
            Vector3 d = ZipCurve.Derivative(line.A, line.B, line.SagMetres, s);
            metresPerS = Mathf.Max(0.01f, d.magnitude);
            return d / metresPerS;
        }

        public override bool MovementOverride()
        {
            if (line == null) return ClimberOverriding();
            if (line.State != ZipAnchor.Mode.Linked || !line.isActiveAndEnabled)
            {
                StopReason = "the line came down";
                End();
                return ClimberOverriding();
            }
            float dt = Mathf.Min(Time.deltaTime, 0.05f);
            Vector3 t = Tangent(out float perS);

            // Slope and friction.
            float pullAlong = -Physics.gravity.magnitude * Mathf.Max(0f, Core.Gravity.Value) * t.y;
            float friction = Mathf.Max(0f, Core.Friction.Value);
            speed += pullAlong * dt;
            if (Mathf.Abs(speed) <= friction * dt) speed = 0f;
            else speed -= Mathf.Sign(speed) * friction * dt;
            speed = Mathf.Clamp(speed, -MaxSpeed, MaxSpeed);

            // Brake into the ends and stop short of the arrows.
            float length = Mathf.Max(0.1f, line.Length);
            float gap = Mathf.Min(EndGap / length, 0.45f);
            float left = speed > 0f ? (1f - gap - s) * perS : (s - gap) * perS;
            float most = Mathf.Sqrt(2f * BrakeDecel * Mathf.Max(0f, left));
            if (Mathf.Abs(speed) > most) speed = Mathf.Sign(speed) * most;
            float sBefore = s;
            s = Mathf.Clamp(s + speed * dt / perS, gap, 1f - gap);
            if (s <= gap + 1e-4f && speed < 0f || s >= 1f - gap - 1e-4f && speed > 0f) speed = 0f;

            // Stay on the rope's course whatever the arm does. Along the line and sideways the body follows the rope
            // point itself; the hand doesn't steer (v1.1 chased the bow sideways, so a bow held off the rope's line
            // pulled you off course). Any sideways offset you hooked on with fades out over about a second, leaving
            // you hanging straight under the line. Only the height follows the bow: the body is raised or lowered so
            // the bow's arrow rest sits HookHeight above the rope (half a frame's worth at a time, since the hand
            // reaches its new place a frame after the body moves).
            Vector3 ropeBefore = ZipCurve.Point(line.A, line.B, line.SagMetres, sBefore);
            Vector3 ropeNow = ZipCurve.Point(line.A, line.B, line.SagMetres, s);
            Vector3 side = Vector3.Cross(Vector3.up, t);
            side = side.sqrMagnitude > 1e-4f ? side.normalized : Vector3.right;
            sideOffset = Mathf.MoveTowards(sideOffset, 0f, dt * 0.6f);
            float wantY = ropeBefore.y + Mathf.Clamp(Core.HookHeight.Value, -0.3f, 0.3f);
            float yGap = 0f;
            try { if (hookPoint != null) yGap = wantY - hookPoint().y; } catch { hookPoint = null; }
            yGap = Mathf.Clamp(yGap, -2f, 2f);   // a wild hand reading (a tracking glitch)
            Vector3 before = locomotion.BodyCenter;
            hang = Mathf.Clamp(hang - yGap * (1f - Mathf.Exp(-dt * 30f)), 0.25f, 1.9f);
            Vector3 target = ropeNow + side * sideOffset - Vector3.up * hang;
            locomotion.CharacterController.Move(target - before);

            // Held back by a wall or the ground (a line that runs into a hillside): you come off.
            float missed = Vector3.Distance(locomotion.BodyCenter, target);
            stuckFor = missed > 0.5f ? stuckFor + dt : 0f;
            if (stuckFor > StuckSeconds)
            {
                StopReason = "something was in the way";
                speed = 0f;
                End();
                return ClimberOverriding();
            }
            locomotion.velocity = (locomotion.BodyCenter - before) / Mathf.Max(dt, 1e-4f);
            locomotion.TreatAsGrounded();
            return true;
        }

        public override bool IsOverridingMovement() => line != null || ClimberOverriding();

        private bool ClimberOverriding() => climber != null && climber.ClimbingHandler != null && climber.IsOverridingMovement();

        public override void GetUpwardGrip(ref float upwardGrip)
        {
            if (line != null) upwardGrip = 1f;
        }

        public override void IsBlockingTeleportation(ref bool isBlocking)
        {
            isBlocking |= line != null;
        }

        public override void GetFrictionMultiplier(ref float friction) { }
        public override void GetHeight(ref float height) { }
        public override void LocomotionUpdate() { }
        public override void DrawGizmos(SmoothLocomotion locomotion) { }
    }
}
