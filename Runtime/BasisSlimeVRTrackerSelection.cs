#if BASIS_FRAMEWORK_EXISTS
using System.Collections.Generic;
using solarxr_protocol.datatypes;
using Unity.Scripting.LifecycleManagement;

namespace Basis.Integration.SlimeVR
{
    /// <summary>Which of the server's trackers become Basis devices, and the body part each one announces.</summary>
    [AutoStaticsCleanup]
    public static partial class BasisSlimeVRTrackerSelection
    {
        /// <summary>
        /// SolarXR body part to the serial token BasisSlimeVRTrackerRoles maps. The server's knee and elbow sit at the lower end
        /// of the upper bone and are named after it. Servers up to 0.6 named the elbow after the lower arm.
        /// </summary>
        private static readonly Dictionary<BodyPart, string> TokenByBodyPart = new Dictionary<BodyPart, string>
        {
            { BodyPart.WAIST, "WAIST" },
            { BodyPart.HIP, "WAIST" },
            { BodyPart.CHEST, "CHEST" },
            { BodyPart.UPPER_CHEST, "CHEST" },
            { BodyPart.LEFT_FOOT, "LEFT_FOOT" },
            { BodyPart.RIGHT_FOOT, "RIGHT_FOOT" },
            { BodyPart.LEFT_UPPER_LEG, "LEFT_KNEE" },
            { BodyPart.RIGHT_UPPER_LEG, "RIGHT_KNEE" },
            { BodyPart.LEFT_LOWER_LEG, "LEFT_KNEE" },
            { BodyPart.RIGHT_LOWER_LEG, "RIGHT_KNEE" },
            { BodyPart.LEFT_UPPER_ARM, "LEFT_ELBOW" },
            { BodyPart.RIGHT_UPPER_ARM, "RIGHT_ELBOW" },
            { BodyPart.LEFT_LOWER_ARM, "LEFT_ELBOW" },
            { BodyPart.RIGHT_LOWER_ARM, "RIGHT_ELBOW" },
        };

        private static readonly Dictionary<string, SlimeVRTrackerSnapshot> _byToken = new Dictionary<string, SlimeVRTrackerSnapshot>();

        /// <summary>
        /// Fills <paramref name="desired"/> with one body part per token. A tracker with a position of its own wins over a
        /// computed one, otherwise the first in the feed stays.
        /// </summary>
        public static void Collect(List<SlimeVRTrackerSnapshot> trackers, Dictionary<BodyPart, string> desired)
        {
            desired.Clear();
            _byToken.Clear();
            for (int i = 0; i < trackers.Count; i++)
            {
                SlimeVRTrackerSnapshot tracker = trackers[i];
                if (!tracker.HasPosition || !TokenByBodyPart.TryGetValue(tracker.BodyPart, out string token))
                {
                    continue;
                }
                if (tracker.IsSynthetic && !IsWorn(trackers, tracker.BodyPart))
                {
                    continue;
                }
                if (!_byToken.TryGetValue(token, out SlimeVRTrackerSnapshot chosen) || (chosen.IsSynthetic && !tracker.IsSynthetic))
                {
                    _byToken[token] = tracker;
                }
            }
            foreach (KeyValuePair<string, SlimeVRTrackerSnapshot> entry in _byToken)
            {
                desired[entry.Value.BodyPart] = entry.Key;
            }
        }

        /// <summary>
        /// The server always computes knees and elbows, also for limbs nobody wears a tracker on, where they only repeat the
        /// torso. Its own SteamVR output leaves those out in the same way.
        /// </summary>
        private static bool IsWorn(List<SlimeVRTrackerSnapshot> trackers, BodyPart part)
        {
            if (!IsLimb(part))
            {
                return true;
            }
            for (int i = 0; i < trackers.Count; i++)
            {
                SlimeVRTrackerSnapshot tracker = trackers[i];
                if (!tracker.IsSynthetic
                    && tracker.BodyPart == part
                    && tracker.Status != TrackerStatus.DISCONNECTED
                    && tracker.Status != TrackerStatus.ERROR)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool IsLimb(BodyPart part)
        {
            switch (part)
            {
                case BodyPart.LEFT_UPPER_LEG:
                case BodyPart.RIGHT_UPPER_LEG:
                case BodyPart.LEFT_LOWER_LEG:
                case BodyPart.RIGHT_LOWER_LEG:
                case BodyPart.LEFT_UPPER_ARM:
                case BodyPart.RIGHT_UPPER_ARM:
                case BodyPart.LEFT_LOWER_ARM:
                case BodyPart.RIGHT_LOWER_ARM:
                    return true;
                default:
                    return false;
            }
        }
    }
}
#endif
