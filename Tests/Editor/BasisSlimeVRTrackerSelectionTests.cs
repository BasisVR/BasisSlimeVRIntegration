using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using solarxr_protocol.datatypes;

namespace Basis.Integration.SlimeVR.Tests
{
    /// <summary>The feed always holds the server's whole computed set; which of it is worn shows only in the real trackers.</summary>
    public class BasisSlimeVRTrackerSelectionTests
    {
        private static readonly BodyPart[] Computed =
        {
            BodyPart.RIGHT_HAND, BodyPart.LEFT_HAND, BodyPart.RIGHT_UPPER_ARM, BodyPart.LEFT_UPPER_ARM, BodyPart.RIGHT_FOOT, BodyPart.LEFT_FOOT,
            BodyPart.RIGHT_UPPER_LEG, BodyPart.LEFT_UPPER_LEG, BodyPart.HIP, BodyPart.UPPER_CHEST, BodyPart.HEAD,
        };

        private static readonly BodyPart[] FiveWorn =
        {
            BodyPart.CHEST, BodyPart.LEFT_UPPER_LEG, BodyPart.RIGHT_UPPER_LEG, BodyPart.LEFT_LOWER_LEG, BodyPart.RIGHT_LOWER_LEG,
        };

        private static SlimeVRTrackerSnapshot Tracker(BodyPart part, bool synthetic, bool position, TrackerStatus status = TrackerStatus.OK)
        {
            return new SlimeVRTrackerSnapshot { BodyPart = part, IsSynthetic = synthetic, HasPosition = position, HasRotation = true, IsImu = !synthetic, Status = status };
        }

        private static List<SlimeVRTrackerSnapshot> Feed(IEnumerable<BodyPart> worn, IEnumerable<BodyPart> computed = null)
        {
            List<SlimeVRTrackerSnapshot> feed = worn.Select(part => Tracker(part, false, false)).ToList();
            feed.AddRange((computed ?? Computed).Select(part => Tracker(part, true, true)));
            return feed;
        }

        private static Dictionary<BodyPart, string> Collect(List<SlimeVRTrackerSnapshot> feed)
        {
            var desired = new Dictionary<BodyPart, string>();
            BasisSlimeVRTrackerSelection.Collect(feed, desired);
            return desired;
        }

        [Test]
        public void KneesAreFoundUnderTheUpperLeg()
        {
            Dictionary<BodyPart, string> desired = Collect(Feed(FiveWorn));
            Assert.AreEqual("LEFT_KNEE", desired[BodyPart.LEFT_UPPER_LEG]);
            Assert.AreEqual("RIGHT_KNEE", desired[BodyPart.RIGHT_UPPER_LEG]);
            Assert.That(desired.Values, Is.EquivalentTo(new[] { "WAIST", "CHEST", "LEFT_FOOT", "RIGHT_FOOT", "LEFT_KNEE", "RIGHT_KNEE" }));
        }

        [Test]
        public void ElbowsAreFoundUnderTheUpperArm()
        {
            Dictionary<BodyPart, string> desired = Collect(Feed(FiveWorn.Concat(new[] { BodyPart.LEFT_UPPER_ARM })));
            Assert.AreEqual("LEFT_ELBOW", desired[BodyPart.LEFT_UPPER_ARM]);
            Assert.IsFalse(desired.ContainsValue("RIGHT_ELBOW"));
        }

        [Test]
        public void AnOldServersElbowUnderTheLowerArmStillCounts()
        {
            IEnumerable<BodyPart> computed = Computed.Select(part => part == BodyPart.LEFT_UPPER_ARM ? BodyPart.LEFT_LOWER_ARM : part);
            Dictionary<BodyPart, string> desired = Collect(Feed(new[] { BodyPart.LEFT_LOWER_ARM }, computed));
            Assert.AreEqual("LEFT_ELBOW", desired[BodyPart.LEFT_LOWER_ARM]);
        }

        [Test]
        public void ComputedLimbsNobodyWearsAreLeftOut()
        {
            Assert.That(Collect(Feed(new[] { BodyPart.CHEST })).Values, Is.EquivalentTo(new[] { "WAIST", "CHEST", "LEFT_FOOT", "RIGHT_FOOT" }));
        }

        [Test]
        public void BothNamesOfOneLimbMakeOneTracker()
        {
            List<SlimeVRTrackerSnapshot> feed = Feed(FiveWorn);
            feed.Add(Tracker(BodyPart.LEFT_LOWER_LEG, true, true));
            Assert.AreEqual(1, Collect(feed).Values.Count(token => token == "LEFT_KNEE"));

            feed.Add(Tracker(BodyPart.LEFT_LOWER_LEG, false, true));
            Dictionary<BodyPart, string> desired = Collect(feed);
            Assert.AreEqual(1, desired.Values.Count(token => token == "LEFT_KNEE"));
            Assert.IsTrue(desired.ContainsKey(BodyPart.LEFT_LOWER_LEG), "a tracker with its own position wins over the computed one");
        }

        [Test]
        public void ALimbFollowsItsTrackerOffAndOn()
        {
            List<SlimeVRTrackerSnapshot> feed = Feed(FiveWorn);
            SlimeVRTrackerSnapshot thigh = feed.First(tracker => tracker.BodyPart == BodyPart.LEFT_UPPER_LEG && !tracker.IsSynthetic);

            thigh.Status = TrackerStatus.TIMED_OUT;
            Assert.IsTrue(Collect(feed).ContainsValue("LEFT_KNEE"), "a short dropout keeps the tracker");
            thigh.Status = TrackerStatus.DISCONNECTED;
            Assert.IsFalse(Collect(feed).ContainsValue("LEFT_KNEE"));
            thigh.Status = TrackerStatus.OK;
            Assert.IsTrue(Collect(feed).ContainsValue("LEFT_KNEE"));
            thigh.BodyPart = BodyPart.NONE;
            Assert.IsFalse(Collect(feed).ContainsValue("LEFT_KNEE"));
        }
    }
}
