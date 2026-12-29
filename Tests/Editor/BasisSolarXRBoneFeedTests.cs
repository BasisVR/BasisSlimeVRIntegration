using System;
using System.Collections.Generic;
using System.Linq;
using Google.FlatBuffers;
using NUnit.Framework;
using solarxr_protocol.datatypes;
using solarxr_protocol.datatypes.math;
using solarxr_protocol.rpc;
using Fields = Basis.Integration.SlimeVR.BasisSolarXRBoneFeed.Fields;

namespace Basis.Integration.SlimeVR.Tests
{
    /// <summary>Servers from version 22 on send bones and number the body parts anew. What comes out must look like the older ones.</summary>
    public class BasisSolarXRBoneFeedTests
    {
        private static int Table(FlatBufferBuilder b, int fields, Action fill)
        {
            b.StartTable(fields);
            fill();
            return b.EndTable();
        }

        private static int List(FlatBufferBuilder b, params int[] tables)
        {
            b.StartVector(4, tables.Length, 4);
            for (int i = tables.Length - 1; i >= 0; i--)
            {
                b.AddOffset(tables[i]);
            }
            return b.EndVector().Value;
        }

        private static Fields Read(FlatBufferBuilder b, int root)
        {
            b.Finish(root);
            return Read(b.SizedByteArray());
        }

        private static Fields Read(byte[] message)
        {
            var buffer = new ByteBuffer(message);
            Fields fields = default;
            fields.__init(buffer.GetInt(0), buffer);
            return fields;
        }

        private static int Bone(FlatBufferBuilder b, byte part, float height)
        {
            return Table(b, 8, () =>
            {
                b.AddStruct(5, Vec3f.CreateVec3f(b, 0.1f, height, 0.3f).Value, 0);
                b.AddStruct(4, Vec3f.CreateVec3f(b, 9f, 9f, 9f).Value, 0);
                b.AddStruct(2, Quat.CreateQuat(b, 0f, 1f, 0f, 0f).Value, 0);
                b.AddFloat(1, 0.4f, 0f);
                b.AddByte(0, part, 0);
            });
        }

        private static int Tracker(FlatBufferBuilder b, ushort id, byte part, bool imu, byte status, string name)
        {
            StringOffset display = b.CreateString(name);
            int info = Table(b, 12, () =>
            {
                b.AddOffset(7, display.Value, 0);
                b.AddByte(2, part, 0);
                b.AddBool(0, imu, false);
            });
            return Table(b, 14, () =>
            {
                if (!imu)
                {
                    b.AddStruct(5, Vec3f.CreateVec3f(b, 1f, 1.6f, 2f).Value, 0);
                }
                b.AddStruct(4, Quat.CreateQuat(b, 0f, 0f, 0f, 1f).Value, 0);
                b.AddOffset(2, info, 0);
                b.AddUshort(1, id, 0);
                b.AddByte(3, status, 0);
            });
        }

        private static Fields Update(params (byte part, float height)[] bones)
        {
            var b = new FlatBufferBuilder(1024);
            int worn = List(b, Tracker(b, 301, 9, true, 2, "Tracker #301"), Tracker(b, 302, 13, true, 7, "Tracker #302"));
            int status = Table(b, 12, () =>
            {
                b.AddFloat(6, 3.9f, 0f);
                b.AddUshort(2, unchecked((ushort)(short)-57), 0);
                b.AddByte(7, 85, 0);
            });
            int device = Table(b, 6, () =>
            {
                b.AddOffset(4, worn, 0);
                b.AddOffset(3, status, 0);
                b.AddUshort(0, 300, 0);
            });
            int head = List(b, Tracker(b, 7, 1, false, 2, "headset"));
            int headset = Table(b, 6, () =>
            {
                b.AddOffset(4, head, 0);
                b.AddUshort(0, 6, 0);
            });
            int devices = List(b, device, headset);
            int list = List(b, bones.Select(x => Bone(b, x.part, x.height)).ToArray());
            return Read(b, Table(b, 5, () =>
            {
                b.AddOffset(1, list, 0);
                b.AddOffset(0, devices, 0);
            }));
        }

        private static List<SlimeVRTrackerSnapshot> Snapshots(Fields update)
        {
            var trackers = new List<SlimeVRTrackerSnapshot>();
            BasisSolarXRBoneFeed.ReadUpdate(update, new BasisSolarXRSnapshotPool(), trackers);
            return trackers;
        }

        [Test]
        public void TheEndsOfTheBonesAreTheComputedTrackersOfOlderServers()
        {
            (byte part, float height)[] bones = Enumerable.Range(1, 21).Select(part => ((byte)part, part * 0.1f)).ToArray();
            Dictionary<BodyPart, float> heights = Snapshots(Update(bones)).Where(x => x.IsSynthetic).ToDictionary(x => x.BodyPart, x => x.Position.Y);
            var expected = new Dictionary<BodyPart, int>
            {
                { BodyPart.UPPER_CHEST, 4 }, { BodyPart.HIP, 7 }, { BodyPart.LEFT_UPPER_LEG, 8 }, { BodyPart.RIGHT_UPPER_LEG, 9 },
                { BodyPart.LEFT_FOOT, 12 }, { BodyPart.RIGHT_FOOT, 13 }, { BodyPart.LEFT_UPPER_ARM, 14 }, { BodyPart.RIGHT_UPPER_ARM, 15 },
            };
            Assert.That(heights.Keys, Is.EquivalentTo(expected.Keys));
            foreach (KeyValuePair<BodyPart, int> bone in expected)
            {
                Assert.That(heights[bone.Key], Is.EqualTo(bone.Value * 0.1f).Within(1e-5f), bone.Key.ToString());
            }
        }

        [Test]
        public void WornTrackersKeepTheirStateAndNames()
        {
            List<SlimeVRTrackerSnapshot> worn = Snapshots(Update((7, 1f))).Where(x => !x.IsSynthetic).ToList();
            Assert.That(worn.Select(x => x.BodyPart), Is.EqualTo(new[] { BodyPart.RIGHT_UPPER_LEG, BodyPart.RIGHT_FOOT, BodyPart.HEAD }));
            Assert.That(worn[0].DeviceId, Is.EqualTo(300));
            Assert.That(worn[0].TrackerId, Is.EqualTo(301));
            Assert.That(worn[0].DisplayName, Is.EqualTo("Tracker #301"));
            Assert.That(worn[0].BatteryPercent, Is.EqualTo(85f));
            Assert.That(worn[0].RssiDbm, Is.EqualTo(-57));
            Assert.That(worn[0].Status, Is.EqualTo(TrackerStatus.OK));
            Assert.That(worn[0].IsAsleep, Is.False);
            Assert.That(worn[1].Status, Is.EqualTo(TrackerStatus.TIMED_OUT));
            Assert.That(worn[1].IsAsleep, Is.True);
            Assert.That(worn[2].IsHmd, Is.True);
            Assert.That(worn[2].Position.Y, Is.EqualTo(1.6f));
        }

        [Test]
        public void WornTrackersOfBothKindsOfServerGiveTheSameRoles()
        {
            var roles = new Dictionary<BodyPart, string>();
            BasisSlimeVRTrackerSelection.Collect(Snapshots(Update((7, 1f), (8, 0.5f), (9, 0.5f), (13, 0.1f))), roles);
            Assert.That(roles, Does.ContainKey(BodyPart.RIGHT_UPPER_LEG));
            Assert.That(roles, Does.ContainKey(BodyPart.RIGHT_FOOT));
            Assert.That(roles, Does.Not.ContainKey(BodyPart.LEFT_UPPER_LEG));
        }

        [Test]
        public void TheContentTellsWhichServerItIs()
        {
            Assert.That(BasisSolarXRBoneFeed.HasBones(Update((7, 1f))), Is.True);
            Assert.That(BasisSolarXRBoneFeed.HasBones(Update()), Is.Null);

            var b = new FlatBufferBuilder(256);
            int trackers = List(b, Tracker(b, 1, 5, true, 2, "Computed hip"));
            int tracker = Table(b, 10, () => b.AddOffset(1, trackers, 0));
            int older = List(b, tracker);
            Assert.That(BasisSolarXRBoneFeed.HasBones(Read(b, Table(b, 6, () => b.AddOffset(1, older, 0)))), Is.False);
        }

        [Test]
        public void RequestsAndHeartbeatsAreInTheNewFormat()
        {
            Fields reset = Read(BasisSolarXRBoneFeed.BuildResetRequest(ResetType.Mounting, 5)).Item(1, 0);
            Assert.That(reset.Uint(0), Is.EqualTo(5u));
            Assert.That(reset.Byte(2), Is.EqualTo(3));
            Assert.That(reset.TryTable(3, out Fields message), Is.True);
            Assert.That(message.Byte(0), Is.EqualTo((byte)ResetType.Mounting));

            var b = new FlatBufferBuilder(64);
            int header = Table(b, 4, () =>
            {
                b.AddUint(0, (uint?)77);
                b.AddByte(2, 1, 0);
            });
            byte[] reply = BasisSolarXRBoneFeed.ReadRpc(Read(b, header), null, null);
            Assert.That(Read(reply).Item(1, 0).Uint(1), Is.EqualTo(77u));
            Assert.That(Read(reply).Item(1, 0).Byte(2), Is.EqualTo(2));
        }

        [Test]
        public void SnapshotsComeBackCleanAndNamesAreMadeOnce()
        {
            var pool = new BasisSolarXRSnapshotPool();
            List<SlimeVRTrackerSnapshot> first = pool.RentList();
            BasisSolarXRBoneFeed.ReadUpdate(Update((7, 1f)), pool, first);
            string name = first[0].DisplayName;
            SlimeVRTrackerSnapshot[] used = first.ToArray();
            pool.Return(first);

            SlimeVRTrackerSnapshot again = pool.Rent();
            Assert.That(used, Does.Contain(again));
            Assert.That(again.DisplayName, Is.Null);
            Assert.That(again.HasPosition || again.HasRotation || again.IsAsleep || again.IsSynthetic, Is.False);

            List<SlimeVRTrackerSnapshot> second = pool.RentList();
            Assert.That(second, Is.SameAs(first));
            BasisSolarXRBoneFeed.ReadUpdate(Update((7, 1f)), pool, second);
            Assert.That(second[0].DisplayName, Is.SameAs(name));
        }
    }
}
