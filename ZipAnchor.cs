using Alta.Networking;
using Alta.Networking.Scripts.Player;
using Alta.Serialization;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// Rides on every Zipline Arrow and carries its line's state to the games nearby. The server decides everything
    /// (<see cref="ZipServer"/>); players' games only draw the rope (<see cref="ZipRope"/>) and ride it (<see cref="ZipRider"/>).
    ///
    ///   Idle:    nothing (an arrow in a quiver, or one whose line was cut).
    ///   Waiting: stuck at A; the rope trails back to the archer, loaded for their next shot.
    ///   Linked:  the line runs from A to B.
    ///
    ///   server -> clients (SyncDebugCommandFull): State
    ///   client -> server (SyncDebugCommand):     AskState (a game that sees the arrow before hearing its state)
    /// </summary>
    public sealed class ZipAnchor : NetworkEntityBehaviour
    {
        public enum Mode : uint { Idle = 0, Waiting = 1, Linked = 2 }

        private MethodSync request, report;

        public Mode State { get; private set; }
        public int Archer { get; private set; }
        public Vector3 A { get; private set; }
        public Vector3 B { get; private set; }
        /// <summary>The droop in the middle of the line, in metres.</summary>
        public float SagMetres { get; private set; }
        public float Length => Vector3.Distance(A, B);

        // client
        private bool heard;
        private float nextAsk;

        public override void Initialize()
        {
            base.Initialize();
            // The game may reuse a removed entity's object for a new spawn: start clean.
            SetLocal(Mode.Idle, 0, Vector3.zero, Vector3.zero, 0f);
            heard = false;
            nextAsk = 0f;
            if (NetworkSceneManager.IsServer) ZipServer.AnchorAppeared(this);
            request = new MethodSync(Entity, EntityMessageType.SyncDebugCommand, SerializeRequest);
            report = new MethodSync(Entity, EntityMessageType.SyncDebugCommandFull, SerializeReport);
        }

        private void OnDisable()
        {
            ZipRope.Forget(this);
            if (NetworkSceneManager.IsServer) ZipServer.AnchorGone(this);
        }

        private void Update()
        {
            if (request == null || Entity == null || Entity.IsBeingDestroyed || NetworkSceneManager.IsServer) return;
            // Ask once what this arrow's line is (the server answers; later changes are sent to everyone nearby anyway).
            if (!heard && Time.unscaledTime >= nextAsk)
            {
                nextAsk = Time.unscaledTime + 3f;
                request.SendToChunks();
            }
        }

        // =====================================================================================
        //  Server
        // =====================================================================================

        /// <summary>Server: sets the state and tells every game near the arrow.</summary>
        public void SetOnServer(Mode mode, int archer, Vector3 a, Vector3 b, float sagMetres)
        {
            SetLocal(mode, archer, a, b, sagMetres);
            if (report != null) report.SendToChunks();
        }

        private void SetLocal(Mode mode, int archer, Vector3 a, Vector3 b, float sagMetres)
        {
            State = mode;
            Archer = archer;
            A = a;
            B = b;
            SagMetres = sagMetres;
            if (!ApplicationManager.IsHeadless) ZipRope.Changed(this);
        }

        // =====================================================================================
        //  Messages
        // =====================================================================================

        private void SerializeRequest(IPlayer player, Stream stream)
        {
            uint ask = 0;
            stream.SerializeUnsignedInt(ref ask);
            if (stream.IsReading && NetworkSceneManager.IsServer && player != null && report != null) report.SendToPlayer(player);
        }

        private void SerializeReport(IPlayer player, Stream stream)
        {
            uint mode = (uint)State, who = (uint)Archer;
            Vector3 a = A, b = B;
            float sag = SagMetres;
            stream.SerializeUnsignedInt(ref mode);
            stream.SerializeUnsignedInt(ref who);
            stream.SerializeVector3(ref a);
            stream.SerializeVector3(ref b);
            stream.SerializeFloat(ref sag);
            if (!stream.IsReading || NetworkSceneManager.IsServer) return;
            heard = true;
            if (mode > (uint)Mode.Linked || !Finite(a) || !Finite(b) || float.IsNaN(sag) || float.IsInfinity(sag)) return;
            SetLocal((Mode)mode, (int)who, a, b, Mathf.Clamp(sag, 0f, 30f));
            if (Core.Verbose.Value && (Mode)mode != Mode.Idle)
                Core.Log.Msg((Mode)mode == Mode.Linked ? $"Zipline: a {Vector3.Distance(a, b):0.#} m line from {a} to {b}." : $"Zipline: an arrow at {a} is waiting for its second shot.");
        }

        internal static bool Finite(Vector3 v) =>
            !float.IsNaN(v.x) && !float.IsInfinity(v.x) && !float.IsNaN(v.y) && !float.IsInfinity(v.y) && !float.IsNaN(v.z) && !float.IsInfinity(v.z);
    }
}
