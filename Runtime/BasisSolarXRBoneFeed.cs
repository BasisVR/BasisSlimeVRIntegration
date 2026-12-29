#if BASIS_FRAMEWORK_EXISTS
using System;
using System.Collections.Generic;
using Google.FlatBuffers;
using solarxr_protocol.datatypes;
using solarxr_protocol.rpc;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// Reads and writes the messages of servers from version 22 on. They send the bones of the solved skeleton instead of
    /// computed trackers, number the body parts anew and moved most fields, so the generated classes only fit older servers.
    /// Everything comes out in the older terms: the end of a bone is where the older servers put the computed tracker of the
    /// same name, so roles, serials and calibrations stay as they are.
    /// </summary>
    public static class BasisSolarXRBoneFeed
    {
        private const byte Sleeping = 7;
        private const int SkeletonProportionsRequest = 37, SkeletonProportionsResponse = 40;
        private const int HeartbeatRequest = 1, HeartbeatResponse = 2, ResetRequest = 3, ResetStatusResponse = 4;

        /// <summary>Any table of a message, read by field number.</summary>
        public struct Fields : IFlatbufferObject
        {
            private Table _table;

            public ByteBuffer ByteBuffer => _table.bb;

            public void __init(int position, ByteBuffer buffer) => _table = new Table(position, buffer);

            private int Offset(int field) => _table.__offset(4 + 2 * field);

            public bool Has(int field) => Offset(field) != 0;

            public byte Byte(int field)
            {
                int o = Offset(field);
                return o == 0 ? (byte)0 : _table.bb.Get(_table.bb_pos + o);
            }

            public ushort Ushort(int field)
            {
                int o = Offset(field);
                return o == 0 ? (ushort)0 : _table.bb.GetUshort(_table.bb_pos + o);
            }

            public uint Uint(int field)
            {
                int o = Offset(field);
                return o == 0 ? 0u : _table.bb.GetUint(_table.bb_pos + o);
            }

            public float Float(int field)
            {
                int o = Offset(field);
                return o == 0 ? 0f : _table.bb.GetFloat(_table.bb_pos + o);
            }

            public bool TryVector(int field, out SlimeVRVec3 value)
            {
                int o = Offset(field);
                value = default;
                if (o == 0)
                {
                    return false;
                }
                int at = _table.bb_pos + o;
                value = new SlimeVRVec3 { X = _table.bb.GetFloat(at), Y = _table.bb.GetFloat(at + 4), Z = _table.bb.GetFloat(at + 8) };
                return true;
            }

            public bool TryRotation(int field, out SlimeVRQuat value)
            {
                int o = Offset(field);
                value = default;
                if (o == 0)
                {
                    return false;
                }
                int at = _table.bb_pos + o;
                value = new SlimeVRQuat { X = _table.bb.GetFloat(at), Y = _table.bb.GetFloat(at + 4), Z = _table.bb.GetFloat(at + 8), W = _table.bb.GetFloat(at + 12) };
                return true;
            }

            public bool TryTable(int field, out Fields value)
            {
                int o = Offset(field);
                value = default;
                if (o == 0)
                {
                    return false;
                }
                value.__init(_table.__indirect(_table.bb_pos + o), _table.bb);
                return true;
            }

            public int Length(int field)
            {
                int o = Offset(field);
                return o == 0 ? 0 : _table.__vector_len(o);
            }

            public Fields Item(int field, int index)
            {
                Fields value = default;
                value.__init(_table.__indirect(_table.__vector(Offset(field)) + 4 * index), _table.bb);
                return value;
            }

            public ArraySegment<byte>? Text(int field) => _table.__vector_as_arraysegment(4 + 2 * field);
        }

        /// <summary>
        /// Which kind of server sent this update, or null when nothing in it tells. The second field holds computed trackers on
        /// one kind and bones on the other. In a tracker the second field points at a table further on in the message, in a bone
        /// it is a length in meters, which read as a pointer lies far outside of any message.
        /// </summary>
        public static bool? HasBones(Fields update)
        {
            int count = update.Length(1);
            for (int i = 0; i < count; i++)
            {
                Fields item = update.Item(1, i);
                if (item.Has(1))
                {
                    return item.Uint(1) >= (uint)item.ByteBuffer.Length;
                }
            }
            return null;
        }

        public static void ReadUpdate(Fields update, BasisSolarXRSnapshotPool pool, List<SlimeVRTrackerSnapshot> trackers)
        {
            int devices = update.Length(0);
            for (int i = 0; i < devices; i++)
            {
                Fields device = update.Item(0, i);
                string deviceName = pool.Text(device.Text(1));
                if (string.IsNullOrEmpty(deviceName) && device.TryTable(2, out Fields hardware))
                {
                    deviceName = pool.Text(hardware.Text(1)) ?? pool.Text(hardware.Text(2));
                }
                bool hasStatus = device.TryTable(3, out Fields status);
                int count = device.Length(4);
                for (int t = 0; t < count; t++)
                {
                    SlimeVRTrackerSnapshot snapshot = pool.Rent();
                    snapshot.DeviceName = deviceName;
                    snapshot.HasDeviceId = true;
                    snapshot.DeviceId = device.Ushort(0);
                    if (hasStatus)
                    {
                        snapshot.SetSignal(status.Has(2), (short)status.Ushort(2));
                        snapshot.BatteryVoltage = status.Float(6);
                        snapshot.SetBattery(status.Has(7), status.Byte(7));
                    }
                    ReadTracker(device.Item(4, t), pool, snapshot);
                    trackers.Add(snapshot);
                }
            }

            int bones = update.Length(1);
            for (int i = 0; i < bones; i++)
            {
                Fields bone = update.Item(1, i);
                BodyPart part = ComputedPart(bone.Byte(0));
                if (part == BodyPart.NONE)
                {
                    continue;
                }
                SlimeVRTrackerSnapshot snapshot = pool.Rent();
                snapshot.BodyPart = part;
                snapshot.Status = TrackerStatus.OK;
                snapshot.IsSynthetic = true;
                snapshot.IsComputed = true;
                snapshot.HasRotation = bone.TryRotation(2, out snapshot.Rotation);
                snapshot.HasPosition = bone.TryVector(5, out snapshot.Position);
                trackers.Add(snapshot);
            }
        }

        private static void ReadTracker(Fields tracker, BasisSolarXRSnapshotPool pool, SlimeVRTrackerSnapshot snapshot)
        {
            snapshot.TrackerId = tracker.Ushort(1);
            snapshot.Status = WornStatus(tracker.Byte(3));
            snapshot.IsAsleep = tracker.Byte(3) == Sleeping;
            snapshot.HasRotation = tracker.TryRotation(4, out snapshot.Rotation);
            snapshot.HasPosition = tracker.TryVector(5, out snapshot.Position);
            if (!tracker.TryTable(2, out Fields info))
            {
                return;
            }
            snapshot.IsImu = info.Byte(0) != 0;
            snapshot.BodyPart = WornPart(info.Byte(2));
            snapshot.HasMountingOrientation = info.TryRotation(4, out snapshot.MountingOrientation);
            snapshot.HasMountingResetOrientation = info.Byte(6) == 0 && info.TryRotation(5, out snapshot.MountingResetOrientation);
            snapshot.DisplayName = pool.Text(info.Text(7));
            snapshot.CustomName = pool.Text(info.Text(8));
            snapshot.IsHmd = !snapshot.IsImu && snapshot.HasPosition && snapshot.BodyPart == BodyPart.HEAD;
        }

        /// <summary>The two states only newer servers know, told as the closest older one: asleep, and unused until its firmware is updated.</summary>
        private static TrackerStatus WornStatus(byte status)
        {
            switch (status)
            {
                case Sleeping:
                    return TrackerStatus.TIMED_OUT;
                case 8:
                    return TrackerStatus.ERROR;
                default:
                    return (TrackerStatus)status;
            }
        }

        /// <summary>The older name of the body part a tracker is worn on. Fingers and toes have none that anything here uses.</summary>
        private static BodyPart WornPart(byte part)
        {
            switch (part)
            {
                case 1: return BodyPart.HEAD;
                case 2: return BodyPart.NECK;
                case 3: return BodyPart.UPPER_CHEST;
                case 4: return BodyPart.CHEST;
                case 5: return BodyPart.WAIST;
                case 6: return BodyPart.WAIST;
                case 7: return BodyPart.HIP;
                case 8: return BodyPart.LEFT_UPPER_LEG;
                case 9: return BodyPart.RIGHT_UPPER_LEG;
                case 10: return BodyPart.LEFT_LOWER_LEG;
                case 11: return BodyPart.RIGHT_LOWER_LEG;
                case 12: return BodyPart.LEFT_FOOT;
                case 13: return BodyPart.RIGHT_FOOT;
                case 14: return BodyPart.LEFT_UPPER_ARM;
                case 15: return BodyPart.RIGHT_UPPER_ARM;
                case 16: return BodyPart.LEFT_LOWER_ARM;
                case 17: return BodyPart.RIGHT_LOWER_ARM;
                case 18: return BodyPart.LEFT_HAND;
                case 19: return BodyPart.RIGHT_HAND;
                case 20: return BodyPart.LEFT_SHOULDER;
                case 21: return BodyPart.RIGHT_SHOULDER;
                default: return BodyPart.NONE;
            }
        }

        /// <summary>
        /// The computed tracker older servers put at the end of this bone. Theirs for the chest was called UPPER_CHEST and sat
        /// at the end of the lower chest. Bones without one are left out.
        /// </summary>
        private static BodyPart ComputedPart(byte bone)
        {
            switch (bone)
            {
                case 4: return BodyPart.UPPER_CHEST;
                case 7: return BodyPart.HIP;
                case 8: return BodyPart.LEFT_UPPER_LEG;
                case 9: return BodyPart.RIGHT_UPPER_LEG;
                case 12: return BodyPart.LEFT_FOOT;
                case 13: return BodyPart.RIGHT_FOOT;
                case 14: return BodyPart.LEFT_UPPER_ARM;
                case 15: return BodyPart.RIGHT_UPPER_ARM;
                default: return BodyPart.NONE;
            }
        }

        /// <summary>Takes in one answer or request of the server. Returns the heartbeat to send back, or null.</summary>
        public static byte[] ReadRpc(Fields header, Action<SlimeVRSkeletonConfig> skeletonConfig, Action<ResetType, ResetStatus> resetStatus)
        {
            byte type = header.Byte(2);
            if (type == HeartbeatRequest)
            {
                return BuildRpc(HeartbeatResponse, null, 0u, header.Uint(0));
            }
            if (!header.TryTable(3, out Fields message))
            {
                return null;
            }
            if (type == SkeletonProportionsResponse)
            {
                skeletonConfig?.Invoke(ReadProportions(message));
            }
            else if (type == ResetStatusResponse && message.Byte(1) <= 1)
            {
                resetStatus?.Invoke((ResetType)message.Byte(0), message.Byte(1) == 0 ? ResetStatus.STARTED : ResetStatus.FINISHED);
            }
            return null;
        }

        private static SlimeVRSkeletonConfig ReadProportions(Fields message)
        {
            var config = new SlimeVRSkeletonConfig { UserHeightMeters = message.Float(1) };
            int count = message.Length(0);
            for (int i = 0; i < count; i++)
            {
                Fields part = message.Item(0, i);
                SkeletonBone bone = OlderBone(part.Byte(0));
                if (bone != SkeletonBone.NONE)
                {
                    config.Parts.TryGetValue(bone, out float sum);
                    config.Parts[bone] = sum + part.Float(1);
                }
            }
            return config;
        }

        private static SkeletonBone OlderBone(byte bone)
        {
            switch (bone)
            {
                case 1: return SkeletonBone.NECK;
                case 2: return SkeletonBone.UPPER_CHEST;
                case 3: return SkeletonBone.CHEST;
                case 4: return SkeletonBone.WAIST;
                case 5: return SkeletonBone.WAIST;
                case 6: return SkeletonBone.HIP;
                case 7: return SkeletonBone.HIPS_WIDTH;
                case 8: return SkeletonBone.UPPER_LEG;
                case 9: return SkeletonBone.LOWER_LEG;
                case 10: return SkeletonBone.FOOT_LENGTH;
                case 11: return SkeletonBone.FOOT_SHIFT;
                case 12: return SkeletonBone.SHOULDERS_DISTANCE;
                case 13: return SkeletonBone.SHOULDERS_WIDTH;
                case 14: return SkeletonBone.UPPER_ARM;
                case 15: return SkeletonBone.LOWER_ARM;
                case 16: return SkeletonBone.HAND_Y;
                default: return SkeletonBone.NONE;
            }
        }

        public static byte[] BuildSkeletonRequest(uint id) => BuildRpc(SkeletonProportionsRequest, null, id, null);

        public static byte[] BuildResetRequest(ResetType type, uint id) => BuildRpc(ResetRequest, (byte)type, id, null);

        private static byte[] BuildRpc(int type, byte? firstField, uint id, uint? replyTo)
        {
            var b = new FlatBufferBuilder(64);
            b.StartTable(1);
            if (firstField.HasValue)
            {
                b.AddByte(0, firstField.Value, 0);
            }
            int message = b.EndTable();

            b.StartTable(4);
            if (replyTo.HasValue)
            {
                b.AddUint(1, replyTo);
            }
            else
            {
                b.AddUint(0, (uint?)id);
            }
            b.AddOffset(3, message, 0);
            b.AddByte(2, (byte)type, 0);
            int header = b.EndTable();

            b.StartVector(4, 1, 4);
            b.AddOffset(header);
            int headers = b.EndVector().Value;
            b.StartTable(3);
            b.AddOffset(1, headers, 0);
            b.Finish(b.EndTable());
            return b.SizedByteArray();
        }
    }
}
#endif
