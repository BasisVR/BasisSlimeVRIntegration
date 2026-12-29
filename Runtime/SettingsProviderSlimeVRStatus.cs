#if BASIS_FRAMEWORK_EXISTS
using System.Collections.Generic;
using solarxr_protocol.datatypes;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Basis.Integration.SlimeVR.Tests")]

namespace Basis.Integration.SlimeVR
{
    internal enum SlimeVRPageState { Off, Looking, NotRunning, NoHeadset, NoTrackers, Connected }

    internal enum SlimeVRTrackerState { Fine, Asleep, BatteryLow, Unassigned, Fault, Silent }

    /// <summary>What the status says about the trackers, the most urgent first.</summary>
    internal enum SlimeVRNotice { None, Silent, Fault, CalibrationDue, BatteryLow, Unassigned }

    internal enum SlimeVRButtonLook { Ready, Running, NeedsVR }

    internal struct SlimeVRPageInput
    {
        public bool Enabled, Connected, ServerNotFound, ReadsDirectly, HasHeadset, InVR, CalibrationDue;
    }

    internal sealed class SlimeVRTrackerRow
    {
        public BodyPart Part;
        public string UserName;
        public SlimeVRTrackerState State;
        /// <summary>Whole percent, or -1 while unknown.</summary>
        public int Battery;
        /// <summary>1 to 4, or 0 while unknown.</summary>
        public int Bars;

        internal int Occurrence;
        internal bool Seen;
        internal double QuietSince;
    }

    internal struct SlimeVRPageSummary
    {
        public SlimeVRPageState State;
        public bool InVR;
        public int Trackers;
        public SlimeVRNotice First, Second;
        /// <summary>How many trackers the notice is about, the body part of the first of them, and its battery.</summary>
        public int FirstCount, SecondCount, FirstBattery, SecondBattery;
        public BodyPart FirstPart, SecondPart;
        public int LowestBattery;
        public BodyPart LowestPart;

        public bool Same(in SlimeVRPageSummary other)
        {
            return State == other.State && InVR == other.InVR && Trackers == other.Trackers
                && First == other.First && FirstCount == other.FirstCount && FirstPart == other.FirstPart && FirstBattery == other.FirstBattery
                && Second == other.Second && SecondCount == other.SecondCount && SecondPart == other.SecondPart && SecondBattery == other.SecondBattery
                && LowestBattery == other.LowestBattery && LowestPart == other.LowestPart;
        }
    }

    /// <summary>What the SlimeVR section shows, worked out apart from the controls that show it.</summary>
    internal sealed class SettingsProviderSlimeVRStatus
    {
        /// <summary>The server calls a tracker timed out after two seconds, which a short dropout reaches too.</summary>
        internal const double SilentAfterSeconds = 3.0;
        /// <summary>For a tracker that still answers the server and sends no movement.</summary>
        internal const double NoDataSeconds = 10.0;
        internal const double SettleSeconds = 2.0;
        internal const int LowBattery = 20;
        private const int LowBatteryOver = 23;
        private const float BatteryStep = 0.75f;
        private const int SignalSlack = 2;

        public readonly List<SlimeVRTrackerRow> Rows = new List<SlimeVRTrackerRow>();
        public SlimeVRPageSummary Summary;
        /// <summary>Goes up when a row came, went or changed its place.</summary>
        public int RowsRevision { get; private set; }

        private double _emptySince = double.NaN, _noHeadsetSince = double.NaN;
        private bool _fresh = true;

        /// <summary>Nothing was looked at for a while, so what is seen next counts at once.</summary>
        public void Forget()
        {
            Rows.Clear();
            RowsRevision++;
            _emptySince = _noHeadsetSince = double.NaN;
            _fresh = true;
        }

        public void Update(in SlimeVRPageInput input, List<BasisSlimeVRTrackerInfo> trackers, double now)
        {
            bool connected = input.Enabled && input.Connected;
            TakeRows(connected ? trackers : null, now);
            bool noTrackers = Lasts(connected && Rows.Count == 0, ref _emptySince, now);
            bool noHeadset = Lasts(connected && input.InVR && input.ReadsDirectly && !input.HasHeadset, ref _noHeadsetSince, now);
            _fresh = false;

            SlimeVRPageSummary summary = new SlimeVRPageSummary { InVR = input.InVR, Trackers = Rows.Count, LowestBattery = -1 };
            if (!input.Enabled)
            {
                summary.State = SlimeVRPageState.Off;
            }
            else if (!input.Connected)
            {
                summary.State = input.ServerNotFound ? SlimeVRPageState.NotRunning : SlimeVRPageState.Looking;
            }
            else if (Rows.Count == 0)
            {
                summary.State = noTrackers ? SlimeVRPageState.NoTrackers : SlimeVRPageState.Looking;
            }
            else
            {
                summary.State = noHeadset ? SlimeVRPageState.NoHeadset : SlimeVRPageState.Connected;
            }
            if (summary.State == SlimeVRPageState.Connected)
            {
                Choose(ref summary, input.CalibrationDue && input.InVR);
            }
            Summary = summary;
        }

        private bool Lasts(bool condition, ref double since, double now)
        {
            if (!condition)
            {
                since = double.NaN;
                return false;
            }
            if (double.IsNaN(since))
            {
                since = _fresh ? double.NegativeInfinity : now;
            }
            return now - since >= SettleSeconds;
        }

        // ---- Trackers ------------------------------------------------------------------------------

        private void TakeRows(List<BasisSlimeVRTrackerInfo> trackers, double now)
        {
            for (int Index = 0; Index < Rows.Count; Index++)
            {
                Rows[Index].Seen = false;
            }
            for (int Index = 0; trackers != null && Index < trackers.Count; Index++)
            {
                BasisSlimeVRTrackerInfo info = trackers[Index];
                if (!IsListed(info.BodyPart))
                {
                    continue;
                }
                SlimeVRTrackerRow row = RowFor(info.BodyPart, out bool made);
                row.Seen = true;
                Read(row, info, now, made);
            }
            for (int Index = Rows.Count - 1; Index >= 0; Index--)
            {
                if (!Rows[Index].Seen)
                {
                    Rows.RemoveAt(Index);
                    RowsRevision++;
                }
            }
        }

        /// <summary>Two trackers may hold the same part, or none. They are told apart by their order in the feed.</summary>
        private SlimeVRTrackerRow RowFor(BodyPart part, out bool made)
        {
            int occurrence = 0;
            for (int Index = 0; Index < Rows.Count; Index++)
            {
                SlimeVRTrackerRow row = Rows[Index];
                if (row.Part != part)
                {
                    continue;
                }
                if (!row.Seen)
                {
                    made = false;
                    return row;
                }
                occurrence++;
            }
            SlimeVRTrackerRow added = new SlimeVRTrackerRow { Part = part, Occurrence = occurrence, Battery = -1, QuietSince = double.NaN };
            int at = Rows.Count;
            while (at > 0 && Comes(added, Rows[at - 1]))
            {
                at--;
            }
            Rows.Insert(at, added);
            RowsRevision++;
            made = true;
            return added;
        }

        private static bool Comes(SlimeVRTrackerRow row, SlimeVRTrackerRow before)
        {
            int a = PlaceOf(row.Part), b = PlaceOf(before.Part);
            return a != b ? a < b : row.Occurrence < before.Occurrence;
        }

        private static void Read(SlimeVRTrackerRow row, in BasisSlimeVRTrackerInfo info, double now, bool made)
        {
            row.UserName = info.UserName;
            row.Battery = info.BatteryPercent < 0f ? -1
                : row.Battery >= 0 && System.Math.Abs(info.BatteryPercent - row.Battery) < BatteryStep ? row.Battery
                : (int)System.Math.Round(info.BatteryPercent);
            row.Bars = BarsFor(info.SignalDbm, row.Bars);

            bool wasLow = row.State == SlimeVRTrackerState.BatteryLow;
            // A sleeping tracker is reported as timed out as well.
            bool quiet = !info.Asleep && (info.Status == TrackerStatus.TIMED_OUT || info.Status == TrackerStatus.DISCONNECTED);
            if (!quiet)
            {
                row.QuietSince = double.NaN;
            }
            else if (double.IsNaN(row.QuietSince))
            {
                row.QuietSince = made ? double.NegativeInfinity : now;
            }

            if (info.Asleep)
            {
                row.State = SlimeVRTrackerState.Asleep;
            }
            else if ((quiet && now - row.QuietSince >= SilentAfterSeconds) || info.SecondsSinceData >= NoDataSeconds)
            {
                row.State = SlimeVRTrackerState.Silent;
            }
            else if (info.Status == TrackerStatus.ERROR)
            {
                row.State = SlimeVRTrackerState.Fault;
            }
            else if (row.Part == BodyPart.NONE)
            {
                row.State = SlimeVRTrackerState.Unassigned;
            }
            else
            {
                row.State = row.Battery >= 0 && row.Battery < (wasLow ? LowBatteryOver : LowBattery) ? SlimeVRTrackerState.BatteryLow : SlimeVRTrackerState.Fine;
            }
        }

        /// <summary>Keeps the number of bars while the signal swings around a limit.</summary>
        internal static int BarsFor(int dbm, int shown)
        {
            if (dbm >= 0)
            {
                return 0;
            }
            if (shown == 0)
            {
                return Bars(dbm);
            }
            int sure = Bars(dbm - SignalSlack), possible = Bars(dbm + SignalSlack);
            return sure > shown ? sure : possible < shown ? possible : shown;
        }

        private static int Bars(int dbm) => dbm >= -60 ? 4 : dbm >= -75 ? 3 : dbm >= -85 ? 2 : 1;

        /// <summary>Basis takes the head and the hands from the headset and the controllers, which SlimeVR lists as trackers as well.</summary>
        private static bool IsListed(BodyPart part)
        {
            return part != BodyPart.HEAD && part != BodyPart.LEFT_HAND && part != BodyPart.RIGHT_HAND && part < BodyPart.LEFT_THUMB_METACARPAL;
        }

        private static int PlaceOf(BodyPart part)
        {
            switch (part)
            {
                case BodyPart.NECK: return 0;
                case BodyPart.UPPER_CHEST: return 1;
                case BodyPart.CHEST: return 2;
                case BodyPart.WAIST: return 3;
                case BodyPart.HIP: return 4;
                case BodyPart.LEFT_HIP: return 5;
                case BodyPart.RIGHT_HIP: return 6;
                case BodyPart.LEFT_SHOULDER: return 7;
                case BodyPart.RIGHT_SHOULDER: return 8;
                case BodyPart.LEFT_UPPER_ARM: return 9;
                case BodyPart.RIGHT_UPPER_ARM: return 10;
                case BodyPart.LEFT_LOWER_ARM: return 11;
                case BodyPart.RIGHT_LOWER_ARM: return 12;
                case BodyPart.LEFT_UPPER_LEG: return 13;
                case BodyPart.RIGHT_UPPER_LEG: return 14;
                case BodyPart.LEFT_LOWER_LEG: return 15;
                case BodyPart.RIGHT_LOWER_LEG: return 16;
                case BodyPart.LEFT_FOOT: return 17;
                case BodyPart.RIGHT_FOOT: return 18;
                default: return 19;
            }
        }

        // ---- The status line -----------------------------------------------------------------------

        private void Choose(ref SlimeVRPageSummary summary, bool calibrationDue)
        {
            for (SlimeVRNotice Notice = SlimeVRNotice.Silent; Notice <= SlimeVRNotice.Unassigned && summary.Second == SlimeVRNotice.None; Notice++)
            {
                int count = 0, battery = -1;
                BodyPart part = BodyPart.NONE;
                if (Notice == SlimeVRNotice.CalibrationDue)
                {
                    count = calibrationDue ? 1 : 0;
                }
                for (int Index = 0; Notice != SlimeVRNotice.CalibrationDue && Index < Rows.Count; Index++)
                {
                    if (NoticeOf(Rows[Index].State) != Notice)
                    {
                        continue;
                    }
                    if (count++ == 0)
                    {
                        part = Rows[Index].Part;
                        battery = Notice == SlimeVRNotice.BatteryLow ? Rows[Index].Battery : -1;
                    }
                }
                if (count == 0)
                {
                    continue;
                }
                if (summary.First == SlimeVRNotice.None)
                {
                    summary.First = Notice;
                    summary.FirstCount = count;
                    summary.FirstPart = part;
                    summary.FirstBattery = battery;
                }
                else
                {
                    summary.Second = Notice;
                    summary.SecondCount = count;
                    summary.SecondPart = part;
                    summary.SecondBattery = battery;
                }
            }
            for (int Index = 0; Index < Rows.Count; Index++)
            {
                SlimeVRTrackerRow row = Rows[Index];
                // What a silent tracker reported last says nothing about now.
                if (row.State != SlimeVRTrackerState.Silent && row.Battery >= 0 && (summary.LowestBattery < 0 || row.Battery < summary.LowestBattery))
                {
                    summary.LowestBattery = row.Battery;
                    summary.LowestPart = row.Part;
                }
            }
        }

        private static SlimeVRNotice NoticeOf(SlimeVRTrackerState state)
        {
            switch (state)
            {
                case SlimeVRTrackerState.Silent: return SlimeVRNotice.Silent;
                case SlimeVRTrackerState.Fault: return SlimeVRNotice.Fault;
                case SlimeVRTrackerState.BatteryLow: return SlimeVRNotice.BatteryLow;
                case SlimeVRTrackerState.Unassigned: return SlimeVRNotice.Unassigned;
                default: return SlimeVRNotice.None;
            }
        }

        // ---- Buttons -------------------------------------------------------------------------------

        internal static SlimeVRButtonLook LookOf(BasisSlimeVRPoseAction action, bool counting, BasisSlimeVRPoseAction running, bool inVR)
        {
            if (counting && running == action)
            {
                return SlimeVRButtonLook.Running;
            }
            return action == BasisSlimeVRPoseAction.RecalibrateFbt && !inVR ? SlimeVRButtonLook.NeedsVR : SlimeVRButtonLook.Ready;
        }

        internal static void Press(BasisSlimeVRPoseAction action)
        {
            if (LookOf(action, BasisSlimeVRBridge.HasPoseCountdown, BasisSlimeVRBridge.PoseCountdownAction, true) == SlimeVRButtonLook.Running)
            {
                BasisSlimeVRBridge.CancelPoseCountdown();
                return;
            }
            BasisSlimeVRBridge.StartPoseCountdown(action, action == BasisSlimeVRPoseAction.RecalibrateFbt ? "manual (settings)" : null);
        }

        /// <summary>The buttons, trackers and body size only say something while there is a server, and a running countdown has to stay in reach.</summary>
        internal static bool ShowsButtons(SlimeVRPageState state, bool counting) => counting || state == SlimeVRPageState.Connected || state == SlimeVRPageState.NoHeadset;
        internal static bool ShowsTrackers(SlimeVRPageState state) => state == SlimeVRPageState.Connected || state == SlimeVRPageState.NoHeadset;
        internal static bool ShowsBody(SlimeVRPageState state) => state >= SlimeVRPageState.NoHeadset;
    }
}
#endif
