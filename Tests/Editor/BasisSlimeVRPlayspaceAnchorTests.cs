using System;
using NUnit.Framework;
using UnityEngine;

namespace Basis.Integration.SlimeVR.Tests
{
    /// <summary>A foot that stands still in the room, a head that moves, and the server's headset pose always older than ours.</summary>
    public class BasisSlimeVRPlayspaceAnchorTests
    {
        private const float Frame = 1f / 90f;
        private const float HeadsetAhead = 0.035f;
        private static readonly Vector3 Foot = new Vector3(0.12f, 0.08f, 0.03f);

        private Quaternion _turn;
        private Vector3 _shift;
        private BasisSlimeVRPlayspaceAnchor _anchor;

        [SetUp]
        public void SetUp()
        {
            _turn = Quaternion.AngleAxis(37f, Vector3.up);
            _shift = new Vector3(0.8f, 0.02f, -1.7f);
            _anchor = default;
        }

        private static float Wave(float time, float hz) => Mathf.Sin(2f * Mathf.PI * hz * time);

        private static Vector3 HeadPosition(float time, Quaternion rotation) => new Vector3(0.01f * Wave(time, 0.3f), 1.5f, 0f) + rotation * new Vector3(0f, 0.1f, 0.1f);

        private static Quaternion Still(float time) => Quaternion.Euler(2f * Wave(time, 0.2f), 4f * Wave(time, 0.13f), 0f);

        private static Quaternion LookingAround(float time) => Quaternion.Euler(12f * Wave(time, 0.7f), 48f * Wave(time, 0.5f), 0f);

        private Vector3 ToSlime(Vector3 point) => Quaternion.Inverse(_turn) * (point - _shift);

        private void Pair(float time, Func<float, Quaternion> head, Vector3 ownShift = default)
        {
            Quaternion older = head(time - HeadsetAhead), current = head(time);
            _anchor.Add(ToSlime(HeadPosition(time - HeadsetAhead, older)), Quaternion.Inverse(_turn) * older, HeadPosition(time, current) + ownShift, current, Frame);
        }

        private float FootError(Vector3 ownShift = default) => (_anchor.Anchor.ApplyPosition(ToSlime(Foot)) - Foot - ownShift).magnitude;

        private float Run(float from, float seconds, Func<float, Quaternion> head, Vector3 ownShift = default)
        {
            float largest = 0f;
            for (float time = from; time < from + seconds; time += Frame)
            {
                Pair(time, head, ownShift);
                largest = Mathf.Max(largest, FootError(ownShift));
            }
            return largest;
        }

        [Test]
        public void TheFirstPairAlreadyPlacesTheTrackers()
        {
            Assert.That(_anchor.Valid, Is.False);
            Pair(0f, Still);
            Assert.That(_anchor.Valid, Is.True);
            Assert.That(FootError(), Is.LessThan(0.01f));
        }

        [Test]
        public void AStillFootStaysWhileTheHeadLooksAround()
        {
            Run(0f, 5f, Still);
            Vector3 before = _anchor.Anchor.ApplyPosition(ToSlime(Foot));
            float largestStep = 0f;
            for (float time = 5f; time < 25f; time += Frame)
            {
                Pair(time, LookingAround);
                Vector3 now = _anchor.Anchor.ApplyPosition(ToSlime(Foot));
                largestStep = Mathf.Max(largestStep, (now - before).magnitude);
                before = now;
            }
            Assert.That(largestStep, Is.LessThan(0.0005f));
            Assert.That(FootError(), Is.LessThan(0.004f));
        }

        [Test]
        public void ItSettlesWithoutAStillMoment()
        {
            Run(0f, 5f, LookingAround);
            Assert.That(Run(5f, 30f, LookingAround), Is.LessThan(0.01f));
        }

        [Test]
        public void ARecenterOfEitherRoomIsFollowedAtOnce()
        {
            Run(0f, 5f, Still);
            _shift += new Vector3(0.5f, 0f, 0f);
            _turn = Quaternion.AngleAxis(40f, Vector3.up) * _turn;
            Pair(5f, Still);
            Assert.That(FootError(), Is.LessThan(0.01f), "SlimeVR's room");
            Run(5f, 2f, Still);
            Vector3 moved = new Vector3(0f, 0f, 0.6f);
            Pair(7f, Still, moved);
            Assert.That(FootError(moved), Is.LessThan(0.01f), "our own room");
        }

        [Test]
        public void ASmallRecenterIsFollowedWithinHalfASecond()
        {
            Run(0f, 5f, Still);
            Vector3 moved = new Vector3(0.06f, 0f, 0f);
            Run(5f, 0.5f, Still, moved);
            Assert.That(FootError(moved), Is.LessThan(0.01f));
        }

        [Test]
        public void AFrozenHeadsetOfTheServerIsNoticedAndRecoveredFrom()
        {
            Run(0f, 5f, Still);
            Quaternion frozen = Still(5f);
            Vector3 frozenHead = ToSlime(HeadPosition(5f, frozen));
            for (float time = 5f; time < 6f; time += Frame)
            {
                Quaternion current = LookingAround(time);
                _anchor.Add(frozenHead, Quaternion.Inverse(_turn) * frozen, HeadPosition(time, current), current, Frame);
            }
            Assert.That(_anchor.HeadsetLost, Is.True);
            Run(6f, 1f, Still);
            Assert.That(_anchor.HeadsetLost, Is.False);
            Assert.That(FootError(), Is.LessThan(0.005f));
        }

        [Test]
        public void LookingStraightDownDoesNotTurnTheTrackers()
        {
            Run(0f, 5f, Still);
            Quaternion before = _anchor.Anchor.Yaw;
            Run(5f, 5f, time => Quaternion.Euler(90f + 3f * Wave(time, 1f), 4f * Wave(time, 0.5f), 0f));
            Assert.That(Quaternion.Angle(before, _anchor.Anchor.Yaw), Is.LessThan(0.5f));
        }
    }
}
