using System.Collections.Generic;
using NUnit.Framework;
using solarxr_protocol.datatypes;

namespace Basis.Integration.SlimeVR.Tests
{
    public class SettingsProviderSlimeVRStatusTests
    {
        private readonly List<BasisSlimeVRTrackerInfo> _trackers = new List<BasisSlimeVRTrackerInfo>();
        private SettingsProviderSlimeVRStatus _status;
        private SlimeVRPageInput _input;

        [SetUp]
        public void SetUp()
        {
            _trackers.Clear();
            _status = new SettingsProviderSlimeVRStatus();
            _input = new SlimeVRPageInput { Enabled = true, Connected = true, InVR = true, HasHeadset = true };
        }

        private void Add(BodyPart part, float battery = 80f, TrackerStatus status = TrackerStatus.OK, double sinceData = 0.0, int signal = -50)
        {
            _trackers.Add(new BasisSlimeVRTrackerInfo { BodyPart = part, UserName = string.Empty, BatteryPercent = battery, Status = status, SecondsSinceData = sinceData, SignalDbm = signal });
        }

        private void Change(int index, TrackerStatus status, float battery = 80f, int signal = -50)
        {
            BasisSlimeVRTrackerInfo info = _trackers[index];
            info.Status = status;
            info.BatteryPercent = battery;
            info.SignalDbm = signal;
            _trackers[index] = info;
        }

        private SlimeVRPageSummary At(double now)
        {
            _status.Update(_input, _trackers, now);
            return _status.Summary;
        }

        [Test]
        public void StatesBeforeThereAreTrackers()
        {
            _input.Enabled = false;
            Assert.AreEqual(SlimeVRPageState.Off, At(0).State);
            _input.Enabled = true;
            _input.Connected = false;
            Assert.AreEqual(SlimeVRPageState.Looking, At(1).State);
            _input.ServerNotFound = true;
            Assert.AreEqual(SlimeVRPageState.NotRunning, At(2).State);
            _input.ServerNotFound = false;
            _input.Connected = true;
            Assert.AreEqual(SlimeVRPageState.Looking, At(3).State, "The first trackers are still on their way.");
            Assert.AreEqual(SlimeVRPageState.NoTrackers, At(5.1).State);
            Add(BodyPart.CHEST);
            Assert.AreEqual(SlimeVRPageState.Connected, At(5.2).State);
        }

        [Test]
        public void NoTrackersCountsAtOnceWhenThePageOpens()
        {
            Assert.AreEqual(SlimeVRPageState.NoTrackers, At(100).State);
        }

        [Test]
        public void HeadsetOnlyMattersWhenReadingDirectlyInVR()
        {
            Add(BodyPart.CHEST);
            _input.HasHeadset = false;
            Assert.AreEqual(SlimeVRPageState.Connected, At(0).State);
            _input.ReadsDirectly = true;
            Assert.AreEqual(SlimeVRPageState.Connected, At(1).State);
            Assert.AreEqual(SlimeVRPageState.NoHeadset, At(3.1).State);
            _input.InVR = false;
            Assert.AreEqual(SlimeVRPageState.Connected, At(4).State);
        }

        [Test]
        public void SilentTrackerIsNamedBeforeALowBattery()
        {
            Add(BodyPart.RIGHT_LOWER_LEG, 14f);
            Add(BodyPart.LEFT_FOOT, 47f, TrackerStatus.DISCONNECTED);
            Add(BodyPart.NONE);
            SlimeVRPageSummary summary = At(0);
            Assert.AreEqual(SlimeVRNotice.Silent, summary.First);
            Assert.AreEqual(BodyPart.LEFT_FOOT, summary.FirstPart);
            Assert.AreEqual(SlimeVRNotice.BatteryLow, summary.Second);
            Assert.AreEqual(BodyPart.RIGHT_LOWER_LEG, summary.SecondPart);
            Assert.AreEqual(14, summary.SecondBattery);
        }

        [Test]
        public void FaultAndCalibrationComeBetweenSilenceAndBattery()
        {
            _input.CalibrationDue = true;
            Add(BodyPart.CHEST, 10f);
            Assert.AreEqual(SlimeVRNotice.CalibrationDue, At(0).First);
            Assert.AreEqual(SlimeVRNotice.BatteryLow, At(0).Second);
            Add(BodyPart.HIP, 80f, TrackerStatus.ERROR);
            Assert.AreEqual(SlimeVRNotice.Fault, At(1).First);
            Assert.AreEqual(SlimeVRNotice.CalibrationDue, At(1).Second);
            Add(BodyPart.LEFT_FOOT, 80f, TrackerStatus.TIMED_OUT);
            Assert.AreEqual(SlimeVRNotice.Silent, At(2).First);
            Assert.AreEqual(SlimeVRNotice.Fault, At(2).Second);
        }

        [Test]
        public void SeveralSilentTrackersAreCounted()
        {
            Add(BodyPart.LEFT_FOOT, 80f, TrackerStatus.DISCONNECTED);
            Add(BodyPart.RIGHT_FOOT, 80f, TrackerStatus.TIMED_OUT);
            Assert.AreEqual(2, At(0).FirstCount);
        }

        [Test]
        public void ShortDropoutIsNotSilence()
        {
            Add(BodyPart.LEFT_FOOT);
            At(0);
            Change(0, TrackerStatus.TIMED_OUT);
            Assert.AreEqual(SlimeVRNotice.None, At(1).First);
            Assert.AreEqual(SlimeVRNotice.None, At(3.9).First);
            Change(0, TrackerStatus.OK);
            At(4);
            Change(0, TrackerStatus.TIMED_OUT);
            Assert.AreEqual(SlimeVRNotice.None, At(4.5).First);
            Assert.AreEqual(SlimeVRNotice.None, At(7.4).First);
            Assert.AreEqual(SlimeVRNotice.Silent, At(7.6).First);
        }

        [Test]
        public void TrackerWithoutMovementTurnsSilentAlthoughTheServerCallsItFine()
        {
            Add(BodyPart.LEFT_FOOT, 80f, TrackerStatus.OK, 9.0);
            Add(BodyPart.RIGHT_FOOT, 80f, TrackerStatus.OK, -1.0);
            Assert.AreEqual(SlimeVRNotice.None, At(0).First);
            BasisSlimeVRTrackerInfo info = _trackers[0];
            info.SecondsSinceData = 10.5;
            _trackers[0] = info;
            Assert.AreEqual(BodyPart.LEFT_FOOT, At(1).FirstPart);
            Assert.AreEqual(SlimeVRNotice.Silent, At(1).First);
        }

        [Test]
        public void SleepingTrackerIsNotSilentAndTurnsSilentOnlyAfterwards()
        {
            Add(BodyPart.LEFT_FOOT, 80f, TrackerStatus.TIMED_OUT, 60.0);
            BasisSlimeVRTrackerInfo info = _trackers[0];
            info.Asleep = true;
            _trackers[0] = info;
            Assert.AreEqual(SlimeVRNotice.None, At(0).First);
            Assert.AreEqual(SlimeVRTrackerState.Asleep, _status.Rows[0].State);
            info.Asleep = false;
            info.SecondsSinceData = 0.0;
            _trackers[0] = info;
            Assert.AreEqual(SlimeVRNotice.None, At(1).First);
            Assert.AreEqual(SlimeVRNotice.Silent, At(4.1).First);
        }

        [Test]
        public void SilentTrackerIsNotTheLowestBattery()
        {
            Add(BodyPart.LEFT_FOOT, 30f, TrackerStatus.DISCONNECTED);
            Add(BodyPart.RIGHT_FOOT, 58f);
            Add(BodyPart.CHEST, -1f);
            SlimeVRPageSummary summary = At(0);
            Assert.AreEqual(58, summary.LowestBattery);
            Assert.AreEqual(BodyPart.RIGHT_FOOT, summary.LowestPart);
        }

        [Test]
        public void UnknownBatteryIsNotLow()
        {
            Add(BodyPart.CHEST, -1f, signal: 0);
            SlimeVRPageSummary summary = At(0);
            Assert.AreEqual(SlimeVRNotice.None, summary.First);
            Assert.AreEqual(-1, summary.LowestBattery);
            Assert.AreEqual(-1, _status.Rows[0].Battery);
            Assert.AreEqual(0, _status.Rows[0].Bars);
        }

        [Test]
        public void BatteryAndSignalDoNotFlickerAroundALimit()
        {
            Add(BodyPart.CHEST, 19f, signal: -61);
            At(0);
            Assert.AreEqual(3, _status.Rows[0].Bars);
            Change(0, TrackerStatus.OK, 21f, -59);
            Assert.AreEqual(SlimeVRNotice.BatteryLow, At(1).First);
            Assert.AreEqual(3, _status.Rows[0].Bars);
            Change(0, TrackerStatus.OK, 24f, -55);
            Assert.AreEqual(SlimeVRNotice.None, At(2).First);
            Assert.AreEqual(4, _status.Rows[0].Bars);
        }

        [Test]
        public void TrackersAreListedFromTopToBottom()
        {
            Add(BodyPart.NONE);
            Add(BodyPart.RIGHT_FOOT);
            Add(BodyPart.HEAD);
            Add(BodyPart.LEFT_FOOT);
            Add(BodyPart.LEFT_HAND);
            Add(BodyPart.CHEST);
            Add(BodyPart.NONE);
            At(0);
            BodyPart[] expected = { BodyPart.CHEST, BodyPart.LEFT_FOOT, BodyPart.RIGHT_FOOT, BodyPart.NONE, BodyPart.NONE };
            Assert.AreEqual(expected.Length, _status.Rows.Count);
            for (int Index = 0; Index < expected.Length; Index++)
            {
                Assert.AreEqual(expected[Index], _status.Rows[Index].Part);
            }
        }

        [Test]
        public void NothingChangesWhenNothingChanged()
        {
            Add(BodyPart.CHEST);
            Add(BodyPart.NONE);
            Add(BodyPart.NONE);
            SlimeVRPageSummary first = At(0);
            int revision = _status.RowsRevision;
            Assert.IsTrue(first.Same(At(1)));
            Assert.AreEqual(revision, _status.RowsRevision);
            long before = System.GC.GetAllocatedBytesForCurrentThread();
            for (int Index = 0; Index < 1000; Index++)
            {
                _status.Update(_input, _trackers, 2 + Index);
            }
            Assert.Less(System.GC.GetAllocatedBytesForCurrentThread() - before, 1000, "Less than one byte an update: none of them allocates.");
        }

        [Test]
        public void RunningButtonCancelsAndCalibrateNeedsVR()
        {
            Assert.AreEqual(SlimeVRButtonLook.Running, SettingsProviderSlimeVRStatus.LookOf(BasisSlimeVRPoseAction.FullReset, true, BasisSlimeVRPoseAction.FullReset, true));
            Assert.AreEqual(SlimeVRButtonLook.Ready, SettingsProviderSlimeVRStatus.LookOf(BasisSlimeVRPoseAction.YawReset, true, BasisSlimeVRPoseAction.FullReset, true));
            Assert.AreEqual(SlimeVRButtonLook.Ready, SettingsProviderSlimeVRStatus.LookOf(BasisSlimeVRPoseAction.FullReset, false, BasisSlimeVRPoseAction.FullReset, true));
            Assert.AreEqual(SlimeVRButtonLook.NeedsVR, SettingsProviderSlimeVRStatus.LookOf(BasisSlimeVRPoseAction.RecalibrateFbt, false, default, false));
            Assert.AreEqual(SlimeVRButtonLook.Running, SettingsProviderSlimeVRStatus.LookOf(BasisSlimeVRPoseAction.RecalibrateFbt, true, BasisSlimeVRPoseAction.RecalibrateFbt, false));
        }

        [Test]
        public void ButtonsStayWhileACountdownRuns()
        {
            Assert.IsFalse(SettingsProviderSlimeVRStatus.ShowsButtons(SlimeVRPageState.Looking, false));
            Assert.IsTrue(SettingsProviderSlimeVRStatus.ShowsButtons(SlimeVRPageState.Looking, true));
            Assert.IsTrue(SettingsProviderSlimeVRStatus.ShowsButtons(SlimeVRPageState.Connected, false));
            Assert.IsTrue(SettingsProviderSlimeVRStatus.ShowsBody(SlimeVRPageState.NoTrackers));
            Assert.IsFalse(SettingsProviderSlimeVRStatus.ShowsBody(SlimeVRPageState.NotRunning));
        }
    }
}
