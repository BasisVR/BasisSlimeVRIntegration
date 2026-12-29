#if BASIS_FRAMEWORK_EXISTS
using UnityEngine;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// Where SlimeVR's space lies in the playspace. The server hangs its skeleton on the headset pose it read some
    /// milliseconds ago, so both headset poses never belong to the same moment and one pair of them is off by the head's
    /// speed times that delay. The two spaces themselves stand still against each other, so every pair only corrects a kept
    /// placement: much while the head is still, hardly at all while it moves. A tracker the server reports as still
    /// therefore stays still, however the head moves.
    /// </summary>
    public struct BasisSlimeVRPlayspaceAnchor
    {
        /// <summary>How far apart in time the two headset poses of a pair may be, seconds: delivery plus the runtime's prediction.</summary>
        public const float PairDelaySeconds = 0.05f;
        /// <summary>Errors of pairs closer together than this are the same error, so they do not count as separate evidence.</summary>
        private const float PairCorrelationSeconds = 0.5f;
        private const float PositionNoiseMeters = 0.003f, YawNoiseDegrees = 0.3f;
        /// <summary>How far the two spaces may wander against each other in a second (a headset relocalizing).</summary>
        private const float PositionDriftMeters = 0.001f, YawDriftDegrees = 0.05f;
        private const float InitialPositionMeters = 1f, InitialYawDegrees = 90f;
        private const float JumpMeters = 0.03f, JumpDegrees = 3f, JumpSigmas = 3f;
        /// <summary>No head moves this far between two packets at this speed: the space it is measured in was moved.</summary>
        private const float TeleportMeters = 0.1f, TeleportMetersPerSecond = 8f, TeleportDegrees = 10f, TeleportDegreesPerSecond = 1500f;
        /// <summary>A pair that fits this long nowhere near the kept placement means one of the spaces was moved (a recenter).</summary>
        public const float JumpSeconds = 0.25f;
        /// <summary>A live headset is never bit for bit still, so after this long the server has lost it.</summary>
        public const float LostHeadsetSeconds = 0.25f;

        private Vector3 _slimeHead, _playspaceHead;
        private float _yawDegrees;
        private Vector3 _lastSlimeHead, _lastPlayspaceHead;
        private Quaternion _lastSlimeRotation, _lastPlayspaceRotation;
        private float _positionVariance, _yawVariance;
        private float _jumpSeconds, _lostSeconds;

        public bool Valid { get; private set; }
        /// <summary>True while the server's headset pose does not move at all: the placement then follows the headset itself.</summary>
        public readonly bool HeadsetLost => _lostSeconds >= LostHeadsetSeconds;

        public readonly BasisSlimeVRFrameAlign.HmdAnchor Anchor =>
            new BasisSlimeVRFrameAlign.HmdAnchor(_slimeHead, _playspaceHead, Quaternion.AngleAxis(_yawDegrees, Vector3.up), Valid);

        /// <summary>
        /// Takes in one pair: SlimeVR's headset from a new packet (handedness already flipped) and the headset in the
        /// playspace, without any lift added to it. <paramref name="deltaTime"/> is the time since the pair before.
        /// </summary>
        public void Add(Vector3 slimeHead, Quaternion slimeRotation, Vector3 playspaceHead, Quaternion playspaceRotation, float deltaTime)
        {
            bool first = !Valid;
            deltaTime = Mathf.Max(deltaTime, 0.001f);
            bool sameAsBefore = !first && slimeHead.Equals(_lastSlimeHead) && SameRotation(slimeRotation, _lastSlimeRotation);
            _lostSeconds = sameAsBefore ? _lostSeconds + deltaTime : 0f;

            float speed = first ? 0f : (playspaceHead - _lastPlayspaceHead).magnitude / deltaTime;
            float turnSpeed = first ? 0f : TurnDegrees(_lastPlayspaceRotation, playspaceRotation) / deltaTime;
            bool teleported = !first && (Teleported(_lastPlayspaceHead, _lastPlayspaceRotation, playspaceHead, playspaceRotation, deltaTime)
                || Teleported(_lastSlimeHead, _lastSlimeRotation, slimeHead, slimeRotation, deltaTime));
            _lastSlimeHead = slimeHead;
            _lastSlimeRotation = slimeRotation;
            _lastPlayspaceHead = playspaceHead;
            _lastPlayspaceRotation = playspaceRotation;

            if (!TryGetYawDegrees(slimeRotation, playspaceRotation, out float yaw))
            {
                return;
            }
            if (first || teleported || HeadsetLost)
            {
                Restart(slimeHead, playspaceHead, yaw);
                return;
            }

            // Turning and shifting about the head keeps the two corrections apart: a turn does not move the head's place.
            Quaternion kept = Quaternion.AngleAxis(_yawDegrees, Vector3.up);
            Vector3 expected = _playspaceHead + kept * (slimeHead - _slimeHead);
            Vector3 offset = playspaceHead - expected;
            float turn = Mathf.DeltaAngle(_yawDegrees, yaw);

            float positionNoise = Square(PositionNoiseMeters) + Square(speed * PairDelaySeconds);
            float yawNoise = Square(YawNoiseDegrees) + Square(turnSpeed * PairDelaySeconds);
            bool jumped = offset.magnitude > JumpMeters + JumpSigmas * Mathf.Sqrt(_positionVariance + positionNoise)
                || Mathf.Abs(turn) > JumpDegrees + JumpSigmas * Mathf.Sqrt(_yawVariance + yawNoise);
            if (jumped)
            {
                _jumpSeconds += deltaTime;
                if (_jumpSeconds >= JumpSeconds)
                {
                    Restart(slimeHead, playspaceHead, yaw);
                }
                return;
            }
            _jumpSeconds = 0f;

            float evidence = Mathf.Min(1f, deltaTime / PairCorrelationSeconds);
            float positionGain = Correct(ref _positionVariance, Square(PositionDriftMeters) * deltaTime, positionNoise / evidence);
            float yawGain = Correct(ref _yawVariance, Square(YawDriftDegrees) * deltaTime, yawNoise / evidence);
            _yawDegrees += turn * yawGain;
            _slimeHead = slimeHead;
            _playspaceHead = expected + offset * positionGain;
        }

        private static bool Teleported(Vector3 from, Quaternion fromRotation, Vector3 to, Quaternion toRotation, float deltaTime)
        {
            float distance = (to - from).magnitude, turn = TurnDegrees(fromRotation, toRotation);
            return distance > Mathf.Max(TeleportMeters, TeleportMetersPerSecond * deltaTime) || turn > Mathf.Max(TeleportDegrees, TeleportDegreesPerSecond * deltaTime);
        }

        private void Restart(Vector3 slimeHead, Vector3 playspaceHead, float yaw)
        {
            Valid = true;
            _slimeHead = slimeHead;
            _playspaceHead = playspaceHead;
            _yawDegrees = yaw;
            _positionVariance = Square(InitialPositionMeters);
            _yawVariance = Square(InitialYawDegrees);
            _jumpSeconds = 0f;
        }

        private static float Correct(ref float variance, float drift, float noise)
        {
            variance += drift;
            float gain = variance / (variance + noise);
            variance *= 1f - gain;
            return gain;
        }

        /// <summary>
        /// Both spaces are upright, so the turn between the two poses of one headset is a heading alone. Taking it from the
        /// whole turn instead of from the two forwards keeps it steady when looking straight up or down.
        /// </summary>
        private static bool TryGetYawDegrees(Quaternion slimeRotation, Quaternion playspaceRotation, out float degrees)
        {
            Quaternion turn = playspaceRotation * Quaternion.Inverse(slimeRotation);
            degrees = 0f;
            if (!(turn.y * turn.y + turn.w * turn.w > 1e-6f))
            {
                return false;
            }
            degrees = Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(turn.y, turn.w) * Mathf.Rad2Deg);
            return true;
        }

        /// <summary>Quaternion.Angle calls anything below a sixth of a degree zero, which between two frames is a head that turns.</summary>
        private static float TurnDegrees(Quaternion from, Quaternion to)
        {
            Quaternion turn = to * Quaternion.Inverse(from);
            return 2f * Mathf.Atan2(Mathf.Sqrt(turn.x * turn.x + turn.y * turn.y + turn.z * turn.z), Mathf.Abs(turn.w)) * Mathf.Rad2Deg;
        }

        private static bool SameRotation(Quaternion a, Quaternion b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;

        private static float Square(float value) => value * value;
    }
}
#endif
