#if BASIS_FRAMEWORK_EXISTS
using System;
using System.Collections.Generic;
using Basis.Scripts.Device_Management;
using solarxr_protocol.datatypes;
using solarxr_protocol.rpc;

namespace Basis.Integration.SlimeVR
{
    /// <summary>What a page shows about one tracker the user wears. Computed trackers have none of it.</summary>
    public struct BasisSlimeVRTrackerInfo
    {
        public BodyPart BodyPart;
        /// <summary>The name the user gave it in SlimeVR, or empty.</summary>
        public string UserName;
        public TrackerStatus Status;
        /// <summary>Lies still and saves its battery, nothing is wrong with it. Only servers from version 22 on tell; Status is TIMED_OUT then.</summary>
        public bool Asleep;
        /// <summary>0 to 100, or -1 while the server does not know it (it has not reported yet, or hangs on a charger).</summary>
        public float BatteryPercent;
        /// <summary>dBm, always below zero, or 0 while the server does not know it.</summary>
        public int SignalDbm;
        /// <summary>Since its rotation last changed, which a worn tracker's does with every packet. -1 before the first one.</summary>
        public double SecondsSinceData;
    }

    public static partial class BasisSlimeVRBridge
    {
        private struct LastData
        {
            public SlimeVRQuat Rotation;
            public double Seconds;
        }

        private static readonly Dictionary<int, LastData> _lastData = new Dictionary<int, LastData>();

        /// <summary>True while the server has a headset with a position. Without one the trackers cannot be placed.</summary>
        public static bool HasHeadset => BasisSlimeVRTrackerSource.TryGetSlimeHmd(out _, out _);

        /// <summary>False until a try to connect failed, then true until one works: "searching" against "not running".</summary>
        public static bool ServerNotFound => _client != null && _client.LastConnectFailed;

        /// <summary>A mounting reset in SlimeVR moved the trackers since the last calibration, whether or not one follows by itself.</summary>
        public static bool CalibrationDue => IsConnected && OffsetsStale;

        /// <summary>SlimeVR trackers Basis reads from the server itself.</summary>
        public static int DirectTrackerCount => BasisSlimeVRTrackerSource.SourcedCount;

        /// <summary>SlimeVR trackers that come through the VR runtime.</summary>
        public static int RuntimeTrackerCount => BasisSlimeVRTrackerSource.RuntimeCount;

        /// <summary>Main thread: a reset asked for here or anywhere else started, or is done.</summary>
        public static event Action<ResetType, ResetStatus> OnResetStatus;

        /// <summary>Fills the list with the trackers the user wears. Main thread.</summary>
        public static void GetTrackerInfos(List<BasisSlimeVRTrackerInfo> infos)
        {
            infos.Clear();
            double now = ClockSeconds;
            for (int i = 0; i < Trackers.Count; i++)
            {
                SlimeVRTrackerSnapshot tracker = Trackers[i];
                if (tracker.IsSynthetic || tracker.IsHmd)
                {
                    continue;
                }
                infos.Add(new BasisSlimeVRTrackerInfo
                {
                    BodyPart = tracker.BodyPart,
                    UserName = tracker.CustomName ?? string.Empty,
                    Status = tracker.Status,
                    Asleep = tracker.IsAsleep,
                    BatteryPercent = tracker.HasBattery ? tracker.BatteryPercent : -1f,
                    SignalDbm = tracker.HasRssi ? tracker.RssiDbm : 0,
                    SecondsSinceData = _lastData.TryGetValue(DataKey(tracker), out LastData last) ? now - last.Seconds : -1.0
                });
            }
        }

        private static int DataKey(SlimeVRTrackerSnapshot tracker) => tracker.DeviceId << 16 | tracker.TrackerId;

        private static void NoteLastData()
        {
            for (int i = 0; i < Trackers.Count; i++)
            {
                SlimeVRTrackerSnapshot tracker = Trackers[i];
                if (tracker.IsSynthetic || !tracker.HasRotation)
                {
                    continue;
                }
                int key = DataKey(tracker);
                SlimeVRQuat rotation = tracker.Rotation;
                if (_lastData.TryGetValue(key, out LastData last)
                    && last.Rotation.X == rotation.X && last.Rotation.Y == rotation.Y && last.Rotation.Z == rotation.Z && last.Rotation.W == rotation.W)
                {
                    continue;
                }
                _lastData[key] = new LastData { Rotation = rotation, Seconds = TrackersArrivalSeconds };
            }
        }

        private static void HandleResetStatus(ResetType type, ResetStatus status) => OnResetStatus?.Invoke(type, status);
    }
}
#endif
