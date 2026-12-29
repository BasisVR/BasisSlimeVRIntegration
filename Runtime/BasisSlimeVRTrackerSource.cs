using Unity.Scripting.LifecycleManagement;
#if BASIS_FRAMEWORK_EXISTS
using System.Collections.Generic;
using Basis.Scripts.BasisSdk.Players;
using Basis.Scripts.Device_Management;
using Basis.Scripts.Device_Management.Devices;
using Basis.Scripts.TransformBinders.BoneControl;
using solarxr_protocol.datatypes;
using UnityEngine;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// Sources SlimeVR's trackers straight from the SlimeVR server (SolarXR) as Basis input devices,
    /// for setups where the OpenVR/OpenXR runtime doesn't surface them. Gated by the TrackerSource
    /// setting: "auto" only fills the gap (creates a server device when no XR device already holds that
    /// body part), "force" always drives from the server and removes any runtime-provided duplicate.
    ///
    /// Every created device carries the same "human://..." serial an OpenVR-sourced SlimeVR tracker
    /// would, so role assignment and calibration run through the existing pipeline unchanged. Poses are
    /// placed into Basis playspace through <see cref="BasisSlimeVRPlayspaceAnchor"/>, learnt from the HMD seen in
    /// both frames, which is why this needs SlimeVR to have an HMD reference.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class BasisSlimeVRTrackerSource
    {
        private const string SubSystem = nameof(BasisSlimeVRTrackerSource);
        private const string SerialPrefix = "human://";
        private const float ScanIntervalSeconds = 1f;

        private static readonly HashSet<BodyPart> _created = new HashSet<BodyPart>();
        private static readonly Dictionary<BodyPart, string> _desired = new Dictionary<BodyPart, string>();
        private static float _nextScanTime;
        private static bool _hooked;

        private static BasisSlimeVRPlayspaceAnchor _playspace;
        private static int _pairedRevision;
        private static double _pairedTime;
        private static BasisSlimeVRHeadWalk _walk;
        private static double _walkTime;
        private static double _frameSeconds;
        private const float LongestFrameSeconds = 0.1f;
        private static float _usualFrameSeconds = 1f / 90f;
        private static Vector3 _packetNeck;
        /// <summary>From where the packet's neck stands in the playspace to where the current headset has it, by the walking share.</summary>
        private static Vector3 _walkShift;
        private static readonly Dictionary<BodyPart, PartFeed> _parts = new Dictionary<BodyPart, PartFeed>();

        // Per-frame memoized anchor so every device shares one solve.
        private static int _anchorFrame = -1;
        private static bool _anchorValid;
        private static BasisSlimeVRFrameAlign.HmdAnchor _anchor;
        private static float _anchorLift;

        private sealed class PartFeed
        {
            public readonly BasisSlimeVRPartMotion Motion = new BasisSlimeVRPartMotion();
            public int Revision = -1;
        }

        /// <summary>True while at least one server-sourced tracker device exists (for status display).</summary>
        public static bool IsSourcing => _created.Count > 0;
        public static int SourcedCount => _created.Count;

        /// <summary>SlimeVR trackers the VR runtime provides, told by the serial its SlimeVR driver gives them.</summary>
        public static int RuntimeCount
        {
            get
            {
                if (BasisDeviceManagement.Instance == null)
                {
                    return 0;
                }
                int count = 0;
                var devices = BasisDeviceManagement.Instance.AllInputDevices;
                for (int i = 0; i < devices.Count; i++)
                {
                    BasisInput input = devices[i];
                    if (input != null
                        && input.SubSystemIdentifier != SubSystem
                        && input.DeviceSerial != null
                        && input.DeviceSerial.StartsWith(SerialPrefix, System.StringComparison.OrdinalIgnoreCase))
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Bootstrap()
        {
            switch (Application.platform)
            {
                case RuntimePlatform.WindowsPlayer:
                case RuntimePlatform.WindowsEditor:
                case RuntimePlatform.LinuxPlayer:
                case RuntimePlatform.LinuxEditor:
                case RuntimePlatform.OSXPlayer:
                case RuntimePlatform.OSXEditor:
                    break;
                default:
                    return;
            }
            if (_hooked)
            {
                return;
            }
            _hooked = true;
            BasisDeviceManagement.OnDeviceManagementLoop += Scan;
        }

        /// <summary>Whether the setting currently asks for any server sourcing.</summary>
        public static bool WantsPoseFeed()
        {
            string mode = BasisSlimeVRSettings.TrackerSource.RawValue;
            return mode == BasisSlimeVRSettings.TrackerSourceAuto || mode == BasisSlimeVRSettings.TrackerSourceForce;
        }

        private static void Scan()
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextScanTime)
            {
                return;
            }
            _nextScanTime = now + ScanIntervalSeconds;

            string mode = BasisSlimeVRSettings.TrackerSource.RawValue;
            // No SlimeVR HMD in the feed means SlimeVR has no anchor for its solve (e.g. no SteamVR), so
            // its poses can't be placed — create nothing rather than phantom pose-less devices.
            bool active = WantsPoseFeed()
                && BasisSlimeVRBridge.IsConnected
                && BasisDeviceManagement.Instance != null
                && BasisLocalPlayer.Instance != null
                && TryGetSlimeHmd(out _, out _);
            if (!active)
            {
                RemoveAll();
                return;
            }

            bool force = mode == BasisSlimeVRSettings.TrackerSourceForce;

            BasisSlimeVRTrackerSelection.Collect(BasisSlimeVRBridge.Trackers, _desired);

            // Drop devices whose tracker is gone from the feed.
            _staleParts.Clear();
            foreach (BodyPart part in _created)
            {
                if (!_desired.ContainsKey(part))
                {
                    _staleParts.Add(part);
                }
            }
            for (int i = 0; i < _staleParts.Count; i++)
            {
                RemoveDevice(_staleParts[i]);
            }

            foreach (KeyValuePair<BodyPart, string> entry in _desired)
            {
                string serial = SerialPrefix + entry.Value;
                BasisInput xrHolder = FindXrHolder(serial);
                if (xrHolder != null)
                {
                    if (!force)
                    {
                        // The runtime already provides this body part; stay out of its way.
                        if (_created.Contains(entry.Key))
                        {
                            RemoveDevice(entry.Key);
                        }
                        continue;
                    }
                    // Force: take the body part over from the runtime device.
                    BasisDeviceManagement.Instance.RemoveDevicesFrom(xrHolder.SubSystemIdentifier, xrHolder.UniqueDeviceIdentifier);
                }
                if (!_created.Contains(entry.Key))
                {
                    CreateDevice(entry.Key, serial);
                }
            }
        }

        private static readonly List<BodyPart> _staleParts = new List<BodyPart>();

        private static void CreateDevice(BodyPart part, string serial)
        {
            var go = new GameObject(UniqueId(part))
            {
                transform = { parent = BasisLocalPlayer.Instance.transform }
            };
            var input = go.AddComponent<BasisSlimeVRTrackerInput>();
            input.ClassName = nameof(BasisSlimeVRTrackerInput);
            input.Initialize(UniqueId(part), "slimevr_tracker", SubSystem, serial, part);
            BasisDeviceManagement.Instance.TryAdd(input);
            _created.Add(part);
            BasisDebug.Log($"SlimeVR: sourcing {part} from the server ({serial})", BasisDebug.LogTag.Device);
        }

        private static void RemoveDevice(BodyPart part)
        {
            BasisDeviceManagement.Instance?.RemoveDevicesFrom(SubSystem, UniqueId(part));
            _created.Remove(part);
            _parts.Remove(part);
        }

        private static void RemoveAll()
        {
            if (_created.Count == 0)
            {
                return;
            }
            _staleParts.Clear();
            _staleParts.AddRange(_created);
            for (int i = 0; i < _staleParts.Count; i++)
            {
                RemoveDevice(_staleParts[i]);
            }
        }

        private static string UniqueId(BodyPart part) => SubSystem + "|" + part;

        private static BasisInput FindXrHolder(string serial)
        {
            var devices = BasisDeviceManagement.Instance.AllInputDevices;
            for (int i = 0; i < devices.Count; i++)
            {
                BasisInput input = devices[i];
                if (input != null
                    && input.SubSystemIdentifier != SubSystem
                    && string.Equals(input.DeviceSerial, serial, System.StringComparison.OrdinalIgnoreCase))
                {
                    return input;
                }
            }
            return null;
        }

        // ---- Per-frame pose resolution (called by each device's RenderPollData) ----

        /// <summary>The pose in unscaled playspace; <paramref name="lift"/> is the vertical lift already in it (seated mode, play-space drag).</summary>
        public static bool TryGetTrackerPose(BodyPart part, out Vector3 position, out Quaternion rotation, out float lift)
        {
            position = default;
            rotation = Quaternion.identity;
            EnsureAnchor();
            lift = _anchorLift;
            if (!_anchorValid)
            {
                return false;
            }
            if (!TryGetSlimePose(part, out SlimeVRVec3 slimePos, out bool hasRot, out SlimeVRQuat slimeRot))
            {
                return false;
            }
            Vector3 slimePosition = BasisSlimeVRFrameAlign.FlipHandedness(slimePos);
            Quaternion slimeRotation = hasRot ? BasisSlimeVRFrameAlign.FlipHandedness(slimeRot) : Quaternion.identity;
            float headShare = SharesHeadWalk(part) ? _walk.Share : 0f;
            Carry(part, headShare, ref slimePosition, ref slimeRotation);
            position = _anchor.ApplyPosition(slimePosition);
            if (headShare > 0f)
            {
                position += _walkShift;
            }
            position.y += lift;
            rotation = _anchor.ApplyRotation(slimeRotation);
            return true;
        }

        private static void Carry(BodyPart part, float headShare, ref Vector3 position, ref Quaternion rotation)
        {
            if (!_parts.TryGetValue(part, out PartFeed feed))
            {
                feed = new PartFeed();
                _parts[part] = feed;
            }
            if (feed.Revision != BasisSlimeVRBridge.TrackersRevision)
            {
                feed.Revision = BasisSlimeVRBridge.TrackersRevision;
                feed.Motion.Add(BasisSlimeVRBridge.TrackersArrivalSeconds, position, rotation, _packetNeck);
            }
            feed.Motion.Carry(_frameSeconds, headShare, BasisSlimeVRPartMotion.AheadSeconds(_usualFrameSeconds, IsFoot(part)), ref position, ref rotation);
        }

        private static bool IsFoot(BodyPart part) => part == BodyPart.LEFT_FOOT || part == BodyPart.RIGHT_FOOT;

        private static bool SharesHeadWalk(BodyPart part)
        {
            switch (part)
            {
                case BodyPart.HIP:
                case BodyPart.WAIST:
                case BodyPart.CHEST:
                case BodyPart.UPPER_CHEST:
                case BodyPart.LEFT_UPPER_ARM:
                case BodyPart.RIGHT_UPPER_ARM:
                case BodyPart.LEFT_LOWER_ARM:
                case BodyPart.RIGHT_LOWER_ARM:
                    return true;
                default:
                    return false;
            }
        }

        private static void EnsureAnchor()
        {
            if (_anchorFrame == Time.frameCount)
            {
                return;
            }
            _anchorFrame = Time.frameCount;
            _anchorValid = false;

            if (!TryGetBasisHmd(out BasisInput hmd))
            {
                return;
            }
            if (!TryGetSlimeHmd(out SlimeVRVec3 slimePos, out SlimeVRQuat slimeRot))
            {
                _playspace = default;
                _walk = default;
                return;
            }
            // The lift moves with a menu switch or a drag. Outside the placement it reaches the trackers in the same frame.
            _anchorLift = hmd.PoseVerticalLift;
            Vector3 basisPos = hmd.UnscaledDeviceCoord.position;
            basisPos.y -= _anchorLift;
            Quaternion basisRot = hmd.UnscaledDeviceCoord.rotation;

            if (_pairedRevision != BasisSlimeVRBridge.TrackersRevision && (!hmd.PoseLost || !_playspace.Valid))
            {
                double now = Time.unscaledTimeAsDouble;
                _playspace.Add(BasisSlimeVRFrameAlign.FlipHandedness(slimePos), BasisSlimeVRFrameAlign.FlipHandedness(slimeRot), basisPos, basisRot, (float)(now - _pairedTime));
                _pairedRevision = BasisSlimeVRBridge.TrackersRevision;
                _pairedTime = now;
            }
            // With no live headset the server's skeleton stands around a frozen head, so it has to be carried on the real one.
            _anchor = _playspace.HeadsetLost ? BasisSlimeVRFrameAlign.BuildHmdAnchor(basisPos, basisRot, slimePos, slimeRot) : _playspace.Anchor;
            _anchorValid = _anchor.Valid;

            _frameSeconds = BasisSlimeVRBridge.ClockSeconds;
            _packetNeck = BasisSlimeVRHeadWalk.Neck(BasisSlimeVRFrameAlign.FlipHandedness(slimePos), BasisSlimeVRFrameAlign.FlipHandedness(slimeRot));
            Vector3 neck = BasisSlimeVRHeadWalk.Neck(basisPos, basisRot);
            float frameSeconds = (float)(_frameSeconds - _walkTime);
            _walk.Add(neck, frameSeconds);
            if (frameSeconds > 0f && frameSeconds < LongestFrameSeconds)
            {
                // Over about a second: a single slow frame must not move the trackers.
                _usualFrameSeconds = Mathf.Lerp(_usualFrameSeconds, frameSeconds, frameSeconds);
            }
            _walkTime = _frameSeconds;
            _walkShift = (neck - _anchor.ApplyPosition(_packetNeck)) * _walk.Share;
            if (_playspace.HeadsetLost)
            {
                _walk = default;
                _walkShift = Vector3.zero;
            }
        }

        private static bool TryGetBasisHmd(out BasisInput hmd)
        {
            hmd = null;
            if (BasisDeviceManagement.Instance == null)
            {
                return false;
            }
            var devices = BasisDeviceManagement.Instance.AllInputDevices;
            for (int i = 0; i < devices.Count; i++)
            {
                BasisInput input = devices[i];
                if (input == null || !input.TryGetRole(out BasisBoneTrackedRole role))
                {
                    continue;
                }
                if (role == BasisBoneTrackedRole.CenterEye || role == BasisBoneTrackedRole.Head)
                {
                    hmd = input;
                    return true;
                }
            }
            return false;
        }

        internal static bool TryGetSlimeHmd(out SlimeVRVec3 position, out SlimeVRQuat rotation)
        {
            position = default;
            rotation = default;
            List<SlimeVRTrackerSnapshot> trackers = BasisSlimeVRBridge.Trackers;
            for (int i = 0; i < trackers.Count; i++)
            {
                SlimeVRTrackerSnapshot t = trackers[i];
                if (t.IsHmd && t.HasPosition && t.HasRotation)
                {
                    position = t.Position;
                    rotation = t.Rotation;
                    return true;
                }
            }
            return false;
        }

        private static bool TryGetSlimePose(BodyPart part, out SlimeVRVec3 position, out bool hasRotation, out SlimeVRQuat rotation)
        {
            position = default;
            rotation = default;
            hasRotation = false;
            List<SlimeVRTrackerSnapshot> trackers = BasisSlimeVRBridge.Trackers;
            bool found = false;
            for (int i = 0; i < trackers.Count; i++)
            {
                SlimeVRTrackerSnapshot t = trackers[i];
                if (t.BodyPart != part || !t.HasPosition)
                {
                    continue;
                }
                position = t.Position;
                hasRotation = t.HasRotation;
                rotation = t.Rotation;
                found = true;
                if (!t.IsSynthetic)
                {
                    break; // prefer a real tracker over a computed one
                }
            }
            return found;
        }
    }
}
#endif
