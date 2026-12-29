using System;
using NUnit.Framework;
using UnityEngine;

namespace Basis.Integration.SlimeVR.Tests
{
    public class BasisSlimeVRPartMotionTests
    {
        private const double PacketSeconds = 0.0055;
        private static readonly Vector3 Walk = new Vector3(0.9f, 0f, 1.1f);

        private static BasisSlimeVRPartMotion Fed(Func<double, Vector3> position, Func<double, Quaternion> rotation, Func<double, Vector3> neck, int packets = 40)
        {
            var motion = new BasisSlimeVRPartMotion();
            for (int i = 0; i < packets; i++)
            {
                double time = i * PacketSeconds;
                motion.Add(time, position(time), rotation(time), neck(time));
            }
            return motion;
        }

        private const double Last = 39 * PacketSeconds;

        [Test]
        public void AFreshAndAnOldPacketGiveTheSamePath()
        {
            Quaternion Turn(double time) => Quaternion.AngleAxis((float)(90.0 * time), Vector3.up);
            Vector3 Path(double time) => Walk * (float)time;
            BasisSlimeVRPartMotion motion = Fed(Path, Turn, _ => Vector3.zero);
            for (double age = 0.0; age <= 0.011; age += 0.001)
            {
                Vector3 position = Path(Last);
                Quaternion rotation = Turn(Last);
                motion.Carry(Last + age, 0f, 0f, ref position, ref rotation);
                Assert.Less((position - Path(Last + age)).magnitude, 0.0002f);
                Assert.Less((rotation * Vector3.forward - Turn(Last + age) * Vector3.forward).magnitude, 0.001f);
            }
        }

        [Test]
        public void AStalledFeedStopsTheTracker()
        {
            BasisSlimeVRPartMotion motion = Fed(time => Walk * (float)time, _ => Quaternion.identity, _ => Vector3.zero);
            Vector3 position = Walk * (float)Last, start = position;
            Quaternion rotation = Quaternion.identity;
            motion.Carry(Last + 3.0, 0f, 0f, ref position, ref rotation);
            Assert.Less((position - start).magnitude, Walk.magnitude * BasisSlimeVRPartMotion.LongestCarrySeconds + 0.0005f);
        }

        [Test]
        public void TheHeadsShareOfTheMovementIsLeftToTheHead()
        {
            BasisSlimeVRPartMotion motion = Fed(time => Walk * (float)time, _ => Quaternion.identity, time => Walk * (float)time);
            Vector3 position = Walk * (float)Last, start = position;
            Quaternion rotation = Quaternion.identity;
            motion.Carry(Last + 0.01, 1f, 0f, ref position, ref rotation);
            Assert.Less((position - start).magnitude, 0.0002f);
        }

        [Test]
        public void AResetInTheServerIsNotCarriedOn()
        {
            BasisSlimeVRPartMotion motion = Fed(_ => Vector3.zero, _ => Quaternion.identity, _ => Vector3.zero);
            Vector3 position = new Vector3(0.6f, 0f, 0f), start = position;
            Quaternion rotation = Quaternion.AngleAxis(120f, Vector3.up), turned = rotation;
            motion.Add(Last + PacketSeconds, position, rotation, Vector3.zero);
            motion.Carry(Last + 2 * PacketSeconds, 0f, 0f, ref position, ref rotation);
            Assert.AreEqual(start, position);
            Assert.AreEqual(turned, rotation);
        }

        private static float ShownAhead(float metersPerSecond, float headShare = 0f)
        {
            Vector3 speed = new Vector3(metersPerSecond, 0f, 0f);
            BasisSlimeVRPartMotion motion = Fed(time => speed * (float)time, _ => Quaternion.identity, time => speed * (float)time);
            Vector3 position = speed * (float)Last, start = position;
            Quaternion rotation = Quaternion.identity;
            motion.Carry(Last, headShare, 0.024f, ref position, ref rotation);
            return (position - start).x / metersPerSecond;
        }

        [Test]
        public void OnlyAMovingTrackerIsShownAhead()
        {
            Assert.AreEqual(0.024f, ShownAhead(1f), 0.0002f);
            Assert.AreEqual(0.024f, ShownAhead(0.45f), 0.0002f);
            Assert.AreEqual(0f, ShownAhead(0.09f), 0.0002f, "noise at rest");
            Assert.AreEqual(0f, ShownAhead(1f, 1f), 0.0002f, "the headset it follows is ahead already");
            float between = ShownAhead(0.25f);
            Assert.Greater(between, 0.005f);
            Assert.Less(between, 0.019f);
        }

        [Test]
        public void ATurnIsShownAheadWithTheMovement()
        {
            Quaternion Turn(double time) => Quaternion.AngleAxis((float)(90.0 * time), Vector3.up);
            BasisSlimeVRPartMotion motion = Fed(time => Walk * (float)time, Turn, _ => Vector3.zero);
            Vector3 position = Walk * (float)Last;
            Quaternion rotation = Turn(Last);
            motion.Carry(Last, 0f, 0.024f, ref position, ref rotation);
            Assert.Less((rotation * Vector3.forward - Turn(Last + 0.024) * Vector3.forward).magnitude, 0.001f);
        }

        [Test]
        public void SlowerFramesAreShownFurtherAheadAndFeetLessFar()
        {
            Assert.AreEqual(0.024f, BasisSlimeVRPartMotion.AheadSeconds(1f / 90f, false), 0.0002f);
            Assert.AreEqual(0.016f, BasisSlimeVRPartMotion.AheadSeconds(1f / 90f, true), 0.0002f);
            Assert.AreEqual(0.028f, BasisSlimeVRPartMotion.AheadSeconds(1f / 72f, false), 0.0002f);
            Assert.AreEqual(0.018f, BasisSlimeVRPartMotion.AheadSeconds(1f / 144f, false), 0.0002f);
            Assert.AreEqual(0.032f, BasisSlimeVRPartMotion.AheadSeconds(1f / 20f, false), 0.0002f);
        }

        private static float LargestShare(Func<float, Vector3> head, Func<float, Quaternion> rotation, float seconds = 10f)
        {
            var walk = new BasisSlimeVRHeadWalk();
            float largest = 0f;
            for (float time = 0f; time < seconds; time += 1f / 90f)
            {
                Quaternion turn = rotation(time);
                walk.Add(BasisSlimeVRHeadWalk.Neck(head(time) - turn * BasisSlimeVRHeadWalk.HeadToNeck, turn), 1f / 90f);
                largest = Mathf.Max(largest, walk.Share);
            }
            return largest;
        }

        private static float Wave(float time, float hz) => Mathf.Sin(2f * Mathf.PI * hz * time);

        [Test]
        public void WalkingCountsAndEverythingOnTheSpotDoesNot()
        {
            Quaternion Straight(float _) => Quaternion.identity;
            Assert.Greater(LargestShare(time => Walk * time, Straight), 0.99f);
            Assert.AreEqual(0f, LargestShare(_ => Vector3.zero, time => Quaternion.Euler(30f * Wave(time, 1f), 70f * Wave(time, 0.8f), 0f)), "looking around and nodding");
            Assert.AreEqual(0f, LargestShare(time => new Vector3(0.12f * Wave(time, 1f), 0f, 0f), Straight), "swaying");
            Assert.AreEqual(0f, LargestShare(time => new Vector3(0f, -0.4f * Mathf.Clamp01(time), 0f), Straight), "squatting");
        }

        [Test]
        public void ARecenterIsNoWalk()
        {
            Assert.AreEqual(0f, LargestShare(time => time > 1f ? new Vector3(2f, 0f, 0f) : Vector3.zero, _ => Quaternion.identity));
        }
    }
}
