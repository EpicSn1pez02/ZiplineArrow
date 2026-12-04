using System;
using UnityEngine;

namespace ZiplineArrow
{
    /// <summary>
    /// The game's own sounds (Wwise). Unity's audio is switched off in ATT, so sounds made in code can't play through it.
    /// </summary>
    internal static class Sounds
    {
        private static GameObject emitter;

        public static void Play(SoundEffect sound, Vector3 at)
        {
            try
            {
                if (ApplicationManager.IsHeadless) return;
                if (emitter == null)
                {
                    emitter = new GameObject("Zipline Sound Emitter");
                    UnityEngine.Object.DontDestroyOnLoad(emitter);
                }
                emitter.transform.position = at;
                sound.Resolve(emitter)?.PlayAtPosition(at);
            }
            catch (Exception e)
            {
                if (Core.Verbose.Value) Core.Log.Warning($"Couldn't play {sound}: {e.Message}");
            }
        }
    }
}
