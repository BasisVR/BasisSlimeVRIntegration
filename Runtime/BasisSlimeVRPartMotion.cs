#if BASIS_FRAMEWORK_EXISTS
using UnityEngine;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// Carries one tracker from the moment its packet arrived to the moment a frame reads it, with its own speed over the last
    /// packets. Packets and frames run at different rates, so the packet a frame finds is sometimes fresh and sometimes nearly
    /// old; without this that difference shows as a tremble on everything that moves. The headset is shown where it will be when
    /// the frame is seen, so a tracker that moves is carried a little further to match it. All poses are in the server's space.
    /// </summary>
    public sealed class BasisSlimeVRPartMotion
    {
        /// <summary>Speed is taken over at least this long: over a single packet it would mostly be noise.</summary>
        public const float SpeedSeconds = 0.024f;
        /// <summary>A packet older than this means the feed stalled, and nobody knows where the tracker went since.</summary>
        public const float LongestCarrySeconds = 0.012f;
        private const float LongestGapSeconds = 0.2f;
        /// <summary>Below the first speed a tracker is not shown ahead, so its noise at rest is not made larger; from the second on it is in full.</summary>
        private const float StillMetersPerSecond = 0.1f, MovingMetersPerSecond = 0.4f;
        /// <summary>No body part is this fast: the server moved it with a reset.</summary>
        private const float FastestMetersPerSecond = 15f, FastestDegreesPerSecond = 2500f;
        private const int Count = 16;

        private struct Sample
        {
            public double Time;
            public Vector3 Position, Neck;
            public Quaternion Rotation;
        }

        private readonly Sample[] _samples = new Sample[Count];
        private int _next, _filled;

        /// <summary>Takes in the pose of a new packet and the neck of the headset in the same packet.</summary>
        public void Add(double arrivalSeconds, Vector3 position, Quaternion rotation, Vector3 neck)
        {
            _samples[_next] = new Sample { Time = arrivalSeconds, Position = position, Rotation = rotation, Neck = neck };
            _next = (_next + 1) % Count;
            _filled = Mathf.Min(_filled + 1, Count);
        }

        /// <summary>
        /// How far ahead a moving tracker is shown at this frame time: 24 ms at 90 frames a second. The headset is predicted
        /// further when frames take longer. A foot stops harder than any other part, so it goes less far and lands without shooting past.
        /// </summary>
        public static float AheadSeconds(float frameSeconds, bool foot)
        {
            float ahead = Mathf.Clamp(0.008f + 1.44f * frameSeconds, 0.016f, 0.032f);
            return foot ? ahead * (2f / 3f) : ahead;
        }

        /// <summary>
        /// The pose at <paramref name="nowSeconds"/>, and <paramref name="aheadSeconds"/> further while the tracker moves.
        /// <paramref name="headShare"/> is the part of its movement the caller takes from the current headset instead; that
        /// part is left out here.
        /// </summary>
        public void Carry(double nowSeconds, float headShare, float aheadSeconds, ref Vector3 position, ref Quaternion rotation)
        {
            if (_filled < 2)
            {
                return;
            }
            Sample last = At(1);
            Sample from = last;
            for (int back = 2; back <= _filled; back++)
            {
                from = At(back);
                if (last.Time - from.Time >= SpeedSeconds)
                {
                    break;
                }
            }
            float span = (float)(last.Time - from.Time);
            float age = Mathf.Clamp((float)(nowSeconds - last.Time), 0f, LongestCarrySeconds);
            if (!(span > 0f) || span > LongestGapSeconds)
            {
                return;
            }
            Vector3 moved = last.Position - from.Position;
            Quaternion turn = last.Rotation * Quaternion.Inverse(from.Rotation);
            if (turn.w < 0f)
            {
                turn = new Quaternion(-turn.x, -turn.y, -turn.z, -turn.w);
            }
            Vector3 axis = new Vector3(turn.x, turn.y, turn.z);
            float sine = axis.magnitude;
            float degrees = 2f * Mathf.Atan2(sine, turn.w) * Mathf.Rad2Deg;
            if (moved.magnitude > FastestMetersPerSecond * span || degrees > FastestDegreesPerSecond * span)
            {
                return;
            }
            Vector3 own = moved - (last.Neck - from.Neck) * headShare;
            float ahead = aheadSeconds * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(StillMetersPerSecond, MovingMetersPerSecond, own.magnitude / span));
            position += own * ((age + ahead * (1f - headShare)) / span);
            if (sine > 1e-7f)
            {
                rotation = Quaternion.AngleAxis(degrees * ((age + ahead) / span), axis / sine) * rotation;
            }
        }

        private Sample At(int back) => _samples[(_next - back + Count) % Count];
    }
}
#endif
