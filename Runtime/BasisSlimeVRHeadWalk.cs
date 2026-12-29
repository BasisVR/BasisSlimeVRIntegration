#if BASIS_FRAMEWORK_EXISTS
using UnityEngine;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// How much of the head's movement the torso shares. While someone walks, everything above the hips travels with the
    /// head, and the headset knows about it some 25 ms before the server's pose does. In every other movement (nodding,
    /// looking around, dancing on the spot, sitting down) the torso goes its own way and must not be moved by the head.
    /// </summary>
    public struct BasisSlimeVRHeadWalk
    {
        /// <summary>
        /// From the headset down and back to the joint the server hangs the spine from, its default proportions. Turning the
        /// head swings the headset around this point and leaves the point itself nearly still.
        /// </summary>
        public static readonly Vector3 HeadToNeck = new Vector3(0f, -0.1f, -0.1f);
        private const float NoWalkMetersPerSecond = 0.3f, FullWalkMetersPerSecond = 0.6f;
        /// <summary>Longer than a sway or a step back and forth lasts, so only movement that keeps its direction counts.</summary>
        private const float SteadySeconds = 1f;
        private const float LongestStepSeconds = 0.2f, FastestMetersPerSecond = 8f;

        private Vector3 _lastNeck, _velocity;
        private bool _hasLast;

        /// <summary>0 standing, 1 walking.</summary>
        public float Share { get; private set; }

        public static Vector3 Neck(Vector3 headPosition, Quaternion headRotation) => headPosition + headRotation * HeadToNeck;

        /// <summary>Takes in the neck of the current frame, in the playspace.</summary>
        public void Add(Vector3 neck, float deltaTime)
        {
            Vector3 step = neck - _lastNeck;
            step.y = 0f;
            _lastNeck = neck;
            bool usable = _hasLast && deltaTime > 0f && deltaTime <= LongestStepSeconds && step.magnitude <= FastestMetersPerSecond * deltaTime;
            _hasLast = true;
            if (!usable)
            {
                return;
            }
            _velocity += (step / deltaTime - _velocity) * (1f - Mathf.Exp(-deltaTime / SteadySeconds));
            float share = Mathf.Clamp01((_velocity.magnitude - NoWalkMetersPerSecond) / (FullWalkMetersPerSecond - NoWalkMetersPerSecond));
            Share = share * share * (3f - 2f * share);
        }
    }
}
#endif
