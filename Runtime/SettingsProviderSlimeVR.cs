#if BASIS_FRAMEWORK_EXISTS
using System;
using System.Collections.Generic;
using Basis.BasisUI;
using Basis.BasisUI.Styling;
using Basis.Scripts.Device_Management;
using solarxr_protocol.datatypes;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// The SlimeVR section of the framework's Tracker Settings page, added through
    /// SettingsProvider.TrackerSettingsExtraBuilder: what is wrong right now, the resets, the trackers and the body size.
    /// What is set once and then left alone is in a closed section at its end.
    /// </summary>
    public static class SettingsProviderSlimeVR
    {
        private const string Keys = "settings.slimevr.";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Register()
        {
            // SlimeVR runs on the same machine, which only a computer can be.
            if (Application.isMobilePlatform)
            {
                return;
            }
            SettingsProvider.AddPageResetAction(SettingsProviderTrackerSettings.TabKey, ResetDefaults);
            // Deferred one frame: other packages assign TrackerSettingsExtraBuilder with `=`
            // during RuntimeInitializeOnLoadMethod, which would drop a section subscribed at the
            // same time. The main-thread queue drains after every load method has run, so a `+=`
            // from here always composes.
            BasisDeviceManagement.mainThreadActions.Enqueue(() =>
            {
                SettingsProvider.TrackerSettingsExtraBuilder -= BuildSection;
                SettingsProvider.TrackerSettingsExtraBuilder += BuildSection;
            });
        }

        private static void ResetDefaults()
        {
            BasisSlimeVRSettings.Enable.ResetToDefault();
            BasisSlimeVRSettings.ApplyBodyMeasurements.ResetToDefault();
            BasisSlimeVRSettings.AutoBindSlimeVRTrackers.ResetToDefault();
            BasisSlimeVRSettings.RecalibrateOnMountingChange.ResetToDefault();
            BasisSlimeVRSettings.PoseCountdownSeconds.ResetToDefault();
            BasisSlimeVRSettings.TrackerSource.ResetToDefault();
            BasisSlimeVRSettings.Transport.ResetToDefault();
        }

        private static void BuildSection(RectTransform page)
        {
            PanelSectionToggle section = PanelSectionToggle.CreateNewEntry(page);
            PanelElementDescriptor box = PanelSectionToggleHelpers.CreateCollapsibleContentGroup(section, page, Text("title"), false);
            box.SetBackgroundVisible(false);

            // The page remembers which sections were open by the order they are made in, so the one inside is made now
            // and not together with the rows above it.
            PanelElementDescriptor main = AddGroup(box.ContentParent);
            main.SetBackgroundVisible(false);
            if (main.TryGetComponent(out LayoutGroup space))
            {
                space.padding = new RectOffset();
            }
            SettingsProviderSlimeVRView view = section.gameObject.AddComponent<SettingsProviderSlimeVRView>();
            view.Section = section;
            view.Page = page;
            PanelSectionToggleHelpers.DeferRows(section, main, view.Build);

            PanelSectionToggle more = PanelSectionToggle.CreateNewEntry(box.ContentParent);
            PanelElementDescriptor moreCard = PanelSectionToggleHelpers.CreateCollapsibleContentGroup(more, box.ContentParent, Text("more"), false);
            PanelSectionToggleHelpers.DeferRows(more, moreCard, BuildMore);
            PanelSectionToggleHelpers.FinalizeCollapsibleGroup(more, moreCard, false, _ => view.Relayout(moreCard.ContentParent));

            PanelSectionToggleHelpers.FinalizeCollapsibleGroup(section, box, false, _ => view.Relayout(main.ContentParent));
            view.Refresh();
        }

        private static void BuildMore(RectTransform card)
        {
            PanelSlider countdown = PanelSlider.CreateEntryAndBind(card,
                PanelSlider.SliderSettings.Advanced(Text("poseCountdown"), 0f, 10f, true, 0, ValueDisplayMode.Raw),
                BasisSlimeVRSettings.PoseCountdownSeconds);
            countdown.Descriptor.SetTooltip(Text("poseCountdown.tooltip"));

            PanelToggle findPart = PanelToggle.CreateNewEntry(card);
            findPart.AssignBinding(BasisSlimeVRSettings.AutoBindSlimeVRTrackers);
            Name(findPart, "findPart", "autoBindSlimevrTrackers");

            PanelToggle again = PanelToggle.CreateNewEntry(card);
            again.AssignBinding(BasisSlimeVRSettings.RecalibrateOnMountingChange);
            Name(again, "calibrateAgain", "recalibrateOnReset");

            PanelDropdown transport = PanelDropdown.CreateNewEntry(card);
            transport.Descriptor.SetTitle(Text("connectionMethod"));
            transport.Descriptor.SetTooltip(Text("connectionMethod.description"));
            transport.AssignEntries(
                new List<string> { BasisSlimeVRSettings.TransportWebSocket, BasisSlimeVRSettings.TransportPipe },
                new List<string> { "WebSocket", "Pipe" });
            transport.AssignBinding(BasisSlimeVRSettings.Transport);
        }

        internal static string Text(string key) => BasisLocalization.Get(Keys + key);
        internal static string Text(string key, params object[] values) => BasisLocalization.Get(Keys + key, values);

        /// <summary>A row that had another name before. Search still finds it by that.</summary>
        internal static void Name(PanelComponent row, string key, string oldKey)
        {
            row.Descriptor.SetTitle(Text(key));
            row.Descriptor.SetTooltip(Text(key + ".tooltip"));
            row.Descriptor.AddOldTitles(Keys + oldKey);
        }

        internal static PanelElementDescriptor AddGroup(RectTransform parent)
        {
            PanelElementDescriptor group = PanelElementDescriptor.CreateNew(PanelElementDescriptor.ElementStyles.Group, parent);
            if (group.Header != null)
            {
                group.Header.gameObject.SetActive(false);
            }
            return group;
        }

        internal static string NameOf(BodyPart part)
        {
            switch (part)
            {
                case BodyPart.NECK: return Role("neck");
                case BodyPart.UPPER_CHEST: return Text("part.upperChest");
                case BodyPart.CHEST: return Role("chest");
                case BodyPart.WAIST: return Text("part.waist");
                case BodyPart.HIP:
                case BodyPart.LEFT_HIP:
                case BodyPart.RIGHT_HIP: return Role("hips");
                case BodyPart.LEFT_SHOULDER: return Role("leftShoulder");
                case BodyPart.RIGHT_SHOULDER: return Role("rightShoulder");
                case BodyPart.LEFT_UPPER_ARM: return Role("leftUpperArm");
                case BodyPart.RIGHT_UPPER_ARM: return Role("rightUpperArm");
                case BodyPart.LEFT_LOWER_ARM: return Role("leftLowerArm");
                case BodyPart.RIGHT_LOWER_ARM: return Role("rightLowerArm");
                case BodyPart.LEFT_UPPER_LEG: return Role("leftUpperLeg");
                case BodyPart.RIGHT_UPPER_LEG: return Role("rightUpperLeg");
                case BodyPart.LEFT_LOWER_LEG: return Role("leftLowerLeg");
                case BodyPart.RIGHT_LOWER_LEG: return Role("rightLowerLeg");
                case BodyPart.LEFT_FOOT: return Role("leftFoot");
                case BodyPart.RIGHT_FOOT: return Role("rightFoot");
                default: return Text("part.none");
            }
        }

        private static string Role(string key) => BasisLocalization.Get("ui.bodyRole." + key);
    }

    /// <summary>Sits on the section's heading, so it only runs while the page is on screen, and writes to a control only when what it shows changed.</summary>
    internal sealed class SettingsProviderSlimeVRView : MonoBehaviour
    {
        private const float Interval = 0.5f;
        private const float RowHeight = 44f, ButtonHeight = 76f, CaptionHeight = 38f, HintHeight = 58f, SmallText = 20f, RowText = 22f;
        private const float BatteryWidth = 34f, BatteryRoom = 130f, SignalRoom = 64f, StateRoom = 210f, SizeRoom = 150f, SwitchWidth = 130f, SwitchRoom = 330f;
        private static readonly Color CountingColor = new Color(0.77f, 0.55f, 0.2f);

        public PanelSectionToggle Section;
        public RectTransform Page;

        private readonly SettingsProviderSlimeVRStatus _status = new SettingsProviderSlimeVRStatus();
        private readonly List<BasisSlimeVRTrackerInfo> _infos = new List<BasisSlimeVRTrackerInfo>();
        private readonly List<TrackerLine> _lines = new List<TrackerLine>();
        private readonly ResetButton[] _buttons = new ResetButton[4];
        private PanelElementDescriptor _look, _trackerCard, _bodyCard, _sourceCard;
        private RectTransform _content, _buttonRow, _trackerList;
        private TextMeshProUGUI _title, _first, _second, _trackerCaption, _bodyCaption, _sourceHint, _serverHeight, _ownHeight, _difference;
        private Image _dot;
        private PanelDropdown _source;

        private SlimeVRPageSummary _shown;
        private bool _hasShown, _hasBody, _hasSource;
        private int _rowsRevision = -1, _serverCm, _ownCm, _direct, _throughRuntime;
        private float _next;

        private static readonly BasisSlimeVRPoseAction[] Actions =
        {
            BasisSlimeVRPoseAction.YawReset, BasisSlimeVRPoseAction.FullReset, BasisSlimeVRPoseAction.MountingReset, BasisSlimeVRPoseAction.RecalibrateFbt
        };
        private static readonly string[] ActionKeys = { "yawReset", "fullReset", "mountingReset", "calibrate" };

        private sealed class ResetButton
        {
            public PanelButton Button;
            public Image Fill;
            public string Title;
            public SlimeVRButtonLook Look;
            public int Seconds = -1;
        }

        private sealed class TrackerLine
        {
            public GameObject Row, Icon, Bars;
            public TextMeshProUGUI Part, UserName, Battery, NoSignal, State;
            public Image Charge;
            public readonly Image[] Bar = new Image[4];
            public BodyPart ShownPart;
            public string ShownName;
            public int ShownBattery, ShownBars;
            public SlimeVRTrackerState ShownState;
            public bool Filled;
        }

        private void OnEnable()
        {
            BasisSlimeVRBridge.OnConnectionChanged += HandleConnection;
            BasisSlimeVRBridge.OnPoseCountdownTick += HandleTick;
            BasisSlimeVRBridge.OnPoseCountdownEnded += HandleEnded;
            UiStyleSettings.Updated += Recolor;
            BasisSlimeVRBridge.RefreshBodyMeasurements();
            _status.Forget();
            _next = 0f;
        }

        private void OnDisable()
        {
            BasisSlimeVRBridge.OnConnectionChanged -= HandleConnection;
            BasisSlimeVRBridge.OnPoseCountdownTick -= HandleTick;
            BasisSlimeVRBridge.OnPoseCountdownEnded -= HandleEnded;
            UiStyleSettings.Updated -= Recolor;
        }

        private void HandleConnection(bool _) => Refresh();
        private void HandleTick(BasisSlimeVRPoseAction _, int __) => ShowButtons();
        private void HandleEnded(BasisSlimeVRPoseAction _, bool __) => Refresh();

        private void Update()
        {
            if (Time.unscaledTime >= _next)
            {
                Refresh();
            }
        }

        private void Recolor()
        {
            _hasShown = _hasBody = false;
            for (int Index = 0; Index < _lines.Count; Index++)
            {
                _lines[Index].Filled = false;
            }
            Refresh();
        }

        internal void Refresh()
        {
            if (Section == null)
            {
                return;
            }
            _next = Time.unscaledTime + Interval;
            BasisSlimeVRBridge.GetTrackerInfos(_infos);
            _status.Update(new SlimeVRPageInput
            {
                Enabled = BasisSlimeVRSettings.Enable.RawValue,
                Connected = BasisSlimeVRBridge.IsConnected,
                ServerNotFound = BasisSlimeVRBridge.ServerNotFound,
                ReadsDirectly = BasisSlimeVRTrackerSource.WantsPoseFeed(),
                HasHeadset = BasisSlimeVRBridge.HasHeadset,
                InVR = !BasisDeviceManagement.IsUserInDesktop(),
                CalibrationDue = BasisSlimeVRBridge.CalibrationDue && !BasisSlimeVRSettings.RecalibrateOnMountingChange.RawValue
            }, _infos, Time.unscaledTimeAsDouble);

            bool moved = false;
            if (!_hasShown || !_shown.Same(_status.Summary))
            {
                _shown = _status.Summary;
                _hasShown = true;
                ShowHeading();
                moved = ShowStatus();
            }
            if (_content == null)
            {
                return;
            }
            moved |= ShowParts();
            moved |= ShowTrackers();
            ShowButtons();
            ShowBody();
            moved |= ShowSource();
            if (moved)
            {
                Relayout(_trackerList);
                Relayout(_title.rectTransform.parent);
            }
        }

        internal void Relayout(Transform from)
        {
            RectTransform start = from as RectTransform;
            while (start != null && start != Page && !start.gameObject.activeInHierarchy)
            {
                start = start.parent as RectTransform;
            }
            if (start != null)
            {
                PanelElementDescriptor.RebuildLayoutChain(start, Page);
            }
        }

        // ---- Controls ------------------------------------------------------------------------------

        internal void Build(RectTransform content)
        {
            BuildStatus(content);
            BuildButtons(content);

            _trackerCaption = AddCaption(content, "trackers");
            _trackerCard = SettingsProviderSlimeVR.AddGroup(content);
            _trackerList = AddRow(_trackerCard.ContentParent, "List", 0f);
            VerticalLayoutGroup list = _trackerList.gameObject.AddComponent<VerticalLayoutGroup>();
            list.childControlWidth = list.childControlHeight = list.childForceExpandWidth = true;
            list.childForceExpandHeight = false;
            _trackerList.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            BuildBody(content);
            BuildSource(content);

            _content = content;
            _hasShown = _hasBody = _hasSource = false;
            _rowsRevision = -1;
            Refresh();
        }

        private void BuildStatus(RectTransform content)
        {
            _look = SettingsProviderSlimeVR.AddGroup(content);
            RectTransform row = AddRow(_look.ContentParent, "Status", 0f);
            HorizontalLayoutGroup line = AddLine(row, 16f);
            line.padding = new RectOffset(4, 0, 0, 0);
            row.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _dot = AddShape(row, "Dot", 8f);
            Fix(_dot, 16f, 16f);

            RectTransform words = AddRow(row, "Words", 0f);
            VerticalLayoutGroup stack = words.gameObject.AddComponent<VerticalLayoutGroup>();
            stack.childControlWidth = stack.childControlHeight = stack.childForceExpandWidth = true;
            stack.childForceExpandHeight = false;
            stack.spacing = 4f;
            LayoutElement wordsLayout = words.gameObject.AddComponent<LayoutElement>();
            wordsLayout.minWidth = wordsLayout.preferredWidth = 0f;
            wordsLayout.flexibleWidth = 1f;
            _title = AddLabel(words, "Title", _look.TitleLabel, _look.TitleLabel.fontSize);
            _first = AddLabel(words, "First", _look.DescriptionLabel, SmallText);
            _second = AddLabel(words, "Second", _look.DescriptionLabel, SmallText);

            PanelToggle connect = PanelToggle.CreateNewEntry(row);
            connect.AssignBinding(BasisSlimeVRSettings.Enable);
            connect.Descriptor.SetTitle(SettingsProviderSlimeVR.Text("connect"));
            connect.Descriptor.SetTooltip(SettingsProviderSlimeVR.Text("connectToSlimevr.description"));
            connect.Descriptor.AddOldTitles("settings.slimevr.connectToSlimevr");
            connect.OnValueChanged += _ => Refresh();
            LayoutElement room = connect.Descriptor.Layout;
            room.minWidth = room.preferredWidth = SwitchRoom;
            room.flexibleWidth = 0f;
            TextMeshProUGUI name = connect.Descriptor.TitleLabel;
            name.alignment = TextAlignmentOptions.MidlineRight;
            FitOneLine(name, SmallText * 0.7f, SmallText * 1.1f);
            // The room every row keeps for its control is wider than a switch.
            if (connect.ToggleComponent.transform.parent.TryGetComponent(out LayoutElement slot))
            {
                slot.minWidth = slot.preferredWidth = SwitchWidth;
            }
        }

        private void BuildButtons(RectTransform content)
        {
            _buttonRow = AddRow(content, "Resets", ButtonHeight);
            HorizontalLayoutGroup line = AddLine(_buttonRow, 12f);
            line.childForceExpandHeight = true;
            for (int Index = 0; Index < Actions.Length; Index++)
            {
                BasisSlimeVRPoseAction action = Actions[Index];
                bool main = Index == 0;
                PanelButton button = PanelButton.CreateNew(main ? PanelButton.ButtonStyles.StandardButton : PanelButton.ButtonStyles.Default, _buttonRow);
                string title = SettingsProviderSlimeVR.Text(ActionKeys[Index]);
                button.Descriptor.SetTitle(title);
                button.Descriptor.SetTooltip(SettingsProviderSlimeVR.Text(ActionKeys[Index] + ".tooltip"));
                if (action == BasisSlimeVRPoseAction.RecalibrateFbt)
                {
                    button.Descriptor.AddOldTitles("settings.slimevr.recalibrate");
                }
                LayoutElement layout = button.Descriptor.Layout;
                layout.minWidth = layout.preferredWidth = 0f;
                layout.flexibleWidth = main ? 1.85f : 1f;
                layout.minHeight = layout.preferredHeight = ButtonHeight;
                TextMeshProUGUI label = button.Descriptor.TitleLabel;
                label.margin = new Vector4(10f, 4f, 10f, 4f);
                label.enableAutoSizing = true;
                label.fontSizeMin = 13f;
                label.fontSizeMax = main ? 26f : 22f;
                label.textWrappingMode = TextWrappingModes.Normal;
                label.overflowMode = TextOverflowModes.Ellipsis;
                Image fill = AddFill(button);
                _buttons[Index] = new ResetButton { Button = button, Title = title, Fill = fill };
                button.OnClicked += () =>
                {
                    SettingsProviderSlimeVRStatus.Press(action);
                    ShowButtons();
                };
            }
        }

        private void BuildBody(RectTransform content)
        {
            _bodyCaption = AddCaption(content, "bodySize");
            _bodyCard = SettingsProviderSlimeVR.AddGroup(content);
            RectTransform names = AddRow(_bodyCard.ContentParent, "Names", 26f), values = AddRow(_bodyCard.ContentParent, "Values", 40f);
            AddLine(names, 12f);
            AddLine(values, 12f);
            TextMeshProUGUI like = _bodyCard.DescriptionLabel;
            AddCell(names, like, SmallText * 0.85f, 0f, TextAlignmentOptions.MidlineLeft);
            AddCell(names, like, SmallText * 0.85f, SizeRoom, TextAlignmentOptions.MidlineLeft).SetText(SettingsProviderSlimeVR.Text("title"));
            AddCell(names, like, SmallText * 0.85f, SizeRoom, TextAlignmentOptions.MidlineLeft).SetText("Basis");
            AddCell(names, like, SmallText * 0.85f, StateRoom, TextAlignmentOptions.MidlineRight);
            AddCell(values, _bodyCard.TitleLabel, RowText, 0f, TextAlignmentOptions.MidlineLeft).SetText(SettingsProviderSlimeVR.Text("eyeHeight"));
            _serverHeight = AddCell(values, _bodyCard.TitleLabel, RowText, SizeRoom, TextAlignmentOptions.MidlineLeft);
            _ownHeight = AddCell(values, _bodyCard.TitleLabel, RowText, SizeRoom, TextAlignmentOptions.MidlineLeft);
            _difference = AddCell(values, like, SmallText, StateRoom, TextAlignmentOptions.MidlineRight);

            PanelToggle use = PanelToggle.CreateNewEntry(_bodyCard.ContentParent);
            use.AssignBinding(BasisSlimeVRSettings.ApplyBodyMeasurements);
            SettingsProviderSlimeVR.Name(use, "useBodySize", "autoApplyBodyMeasurements");
            use.OnValueChanged += _ => Refresh();
        }

        private void BuildSource(RectTransform content)
        {
            _sourceCard = SettingsProviderSlimeVR.AddGroup(content);
            _source = PanelDropdown.CreateNewEntry(_sourceCard.ContentParent);
            SettingsProviderSlimeVR.Name(_source, "getTrackers", "trackerSourceExperimental");
            _source.AssignLocalizedEntries(
                new List<string> { BasisSlimeVRSettings.TrackerSourceOff, BasisSlimeVRSettings.TrackerSourceAuto, BasisSlimeVRSettings.TrackerSourceForce },
                new List<string> { "settings.slimevr.getTrackers.steamvr", "settings.slimevr.getTrackers.auto", "settings.slimevr.getTrackers.direct" });
            _source.AssignBinding(BasisSlimeVRSettings.TrackerSource);

            _sourceHint = AddCaption(content, "getTrackers.hint");
            _sourceHint.alignment = TextAlignmentOptions.TopLeft;
            _sourceHint.textWrappingMode = TextWrappingModes.Normal;
            _sourceHint.enableAutoSizing = true;
            _sourceHint.fontSizeMin = SmallText * 0.75f;
            _sourceHint.fontSizeMax = SmallText;
            _sourceHint.rectTransform.sizeDelta = new Vector2(0f, HintHeight);
        }

        // ---- What they show ------------------------------------------------------------------------

        private void ShowHeading()
        {
            bool caution = false;
            string text;
            switch (_shown.State)
            {
                case SlimeVRPageState.Off:
                    text = BasisLocalization.Get("ui.option.off");
                    break;
                case SlimeVRPageState.Looking:
                    text = SettingsProviderSlimeVR.Text("state.looking");
                    break;
                case SlimeVRPageState.NotRunning:
                    text = SettingsProviderSlimeVR.Text("state.notRunning");
                    break;
                case SlimeVRPageState.NoTrackers:
                    text = SettingsProviderSlimeVR.Text("state.noTrackers");
                    break;
                case SlimeVRPageState.NoHeadset:
                    text = SettingsProviderSlimeVR.Text("state.noHeadset");
                    caution = true;
                    break;
                default:
                    caution = _shown.First != SlimeVRNotice.None;
                    text = _shown.First == SlimeVRNotice.Silent
                        ? _shown.FirstCount == 1 ? SettingsProviderSlimeVR.Text("state.silent", SettingsProviderSlimeVR.NameOf(_shown.FirstPart)) : SettingsProviderSlimeVR.Text("state.silentMany", _shown.FirstCount)
                        : _shown.Trackers == 1 ? SettingsProviderSlimeVR.Text("state.one")
                        : _shown.LowestBattery < 0 ? SettingsProviderSlimeVR.Text("state.trackers", _shown.Trackers)
                        : SettingsProviderSlimeVR.Text("state.trackersBattery", _shown.Trackers, _shown.LowestBattery);
                    break;
            }
            Section.SetState(text, caution ? Palette().CautionColor : (Color?)null);
        }

        /// <summary>True when the card may have changed its height.</summary>
        private bool ShowStatus()
        {
            if (_title == null)
            {
                return false;
            }
            UiStylePalette palette = Palette();
            Color dot = palette.CautionColor;
            string title, first = null, second = null;
            bool caution = false;
            switch (_shown.State)
            {
                case SlimeVRPageState.Off:
                    title = BasisLocalization.Get("ui.option.off");
                    first = SettingsProviderSlimeVR.Text("off.line");
                    dot = palette.FontColor3;
                    break;
                case SlimeVRPageState.Looking:
                    title = SettingsProviderSlimeVR.Text("looking");
                    dot = palette.AccentColor;
                    break;
                case SlimeVRPageState.NotRunning:
                    title = SettingsProviderSlimeVR.Text("notRunning");
                    first = SettingsProviderSlimeVR.Text("notRunning.line");
                    break;
                case SlimeVRPageState.NoTrackers:
                    title = SettingsProviderSlimeVR.Text("noTrackers");
                    first = SettingsProviderSlimeVR.Text("noTrackers.line");
                    break;
                case SlimeVRPageState.NoHeadset:
                    title = SettingsProviderSlimeVR.Text("noHeadset");
                    first = SettingsProviderSlimeVR.Text("noHeadset.line");
                    break;
                default:
                    title = _shown.Trackers == 1 ? SettingsProviderSlimeVR.Text("connected.one") : SettingsProviderSlimeVR.Text("connected", _shown.Trackers);
                    first = Describe(_shown.First, _shown.FirstCount, _shown.FirstPart, _shown.FirstBattery);
                    second = Describe(_shown.Second, _shown.SecondCount, _shown.SecondPart, _shown.SecondBattery);
                    caution = first != null;
                    if (!caution)
                    {
                        dot = palette.SuccessColor;
                        first = _shown.LowestBattery < 0 ? null : SettingsProviderSlimeVR.Text("lowest", _shown.LowestBattery, SettingsProviderSlimeVR.NameOf(_shown.LowestPart));
                    }
                    if (!_shown.InVR && second == null)
                    {
                        second = SettingsProviderSlimeVR.Text("desktop.line");
                    }
                    break;
            }
            _dot.color = dot;
            Set(_title, title);
            Set(_first, first);
            Set(_second, second);
            Color quiet = _look.DescriptionLabel.color;
            _first.color = caution ? palette.CautionColor : quiet;
            _second.color = caution && _shown.Second != SlimeVRNotice.None ? palette.CautionColor : quiet;
            _first.gameObject.SetActive(first != null);
            _second.gameObject.SetActive(second != null);
            return true;
        }

        private static string Describe(SlimeVRNotice notice, int count, BodyPart part, int battery)
        {
            switch (notice)
            {
                case SlimeVRNotice.Silent:
                    return count == 1 ? SettingsProviderSlimeVR.Text("silent", SettingsProviderSlimeVR.NameOf(part)) : SettingsProviderSlimeVR.Text("silentMany", count);
                case SlimeVRNotice.Fault:
                    return SettingsProviderSlimeVR.Text("fault", SettingsProviderSlimeVR.NameOf(part));
                case SlimeVRNotice.CalibrationDue:
                    return SettingsProviderSlimeVR.Text("calibrationDue");
                case SlimeVRNotice.BatteryLow:
                    return count == 1 ? SettingsProviderSlimeVR.Text("batteryLow", SettingsProviderSlimeVR.NameOf(part), battery) : SettingsProviderSlimeVR.Text("batteryLowMany", count);
                case SlimeVRNotice.Unassigned:
                    return SettingsProviderSlimeVR.Text("unassigned");
                default:
                    return null;
            }
        }

        private bool ShowParts()
        {
            SlimeVRPageState state = _shown.State;
            bool trackers = SettingsProviderSlimeVRStatus.ShowsTrackers(state), body = SettingsProviderSlimeVRStatus.ShowsBody(state);
            return Show(_buttonRow, SettingsProviderSlimeVRStatus.ShowsButtons(state, BasisSlimeVRBridge.HasPoseCountdown))
                | Show(_trackerCaption, trackers) | Show(_trackerCard, trackers)
                | Show(_bodyCaption, body) | Show(_bodyCard, body)
                | Show(_sourceCard, trackers) | Show(_sourceHint, trackers);
        }

        private static bool Show(Component part, bool shown)
        {
            if (part.gameObject.activeSelf == shown)
            {
                return false;
            }
            part.gameObject.SetActive(shown);
            return true;
        }

        private bool ShowTrackers()
        {
            List<SlimeVRTrackerRow> rows = _status.Rows;
            bool moved = _rowsRevision != _status.RowsRevision;
            _rowsRevision = _status.RowsRevision;
            while (_lines.Count < rows.Count)
            {
                _lines.Add(MakeLine(_lines.Count > 0));
            }
            for (int Index = 0; moved && Index < _lines.Count; Index++)
            {
                _lines[Index].Row.SetActive(Index < rows.Count);
            }
            for (int Index = 0; Index < rows.Count; Index++)
            {
                ShowLine(_lines[Index], rows[Index]);
            }
            return moved;
        }

        private void ShowLine(TrackerLine line, SlimeVRTrackerRow row)
        {
            bool all = !line.Filled;
            line.Filled = true;
            if (all || line.ShownPart != row.Part)
            {
                line.ShownPart = row.Part;
                Set(line.Part, SettingsProviderSlimeVR.NameOf(row.Part));
            }
            if (all || line.ShownName != row.UserName)
            {
                line.ShownName = row.UserName;
                Set(line.UserName, row.UserName);
            }
            bool restate = all || line.ShownState != row.State;
            if (restate || line.ShownBattery != row.Battery)
            {
                UiStylePalette palette = Palette();
                line.ShownBattery = row.Battery;
                bool low = row.State == SlimeVRTrackerState.BatteryLow || (row.Battery >= 0 && row.Battery < SettingsProviderSlimeVRStatus.LowBattery);
                line.Icon.SetActive(row.Battery >= 0);
                line.Battery.SetText(row.Battery < 0 ? "-" : row.Battery + " %");
                line.Battery.color = low ? palette.CautionColor : _look.TitleLabel.color;
                line.Charge.color = low ? palette.CautionColor : palette.SuccessColor;
                line.Charge.rectTransform.sizeDelta = new Vector2(Mathf.Max(4f, (BatteryWidth - 4f) * Mathf.Clamp01(row.Battery / 100f)), 14f);
            }
            // The last signal of a tracker that went silent or to sleep is not one it has now.
            int bars = row.State == SlimeVRTrackerState.Silent || row.State == SlimeVRTrackerState.Asleep ? 0 : row.Bars;
            if (all || line.ShownBars != bars)
            {
                line.ShownBars = bars;
                line.Bars.SetActive(bars > 0);
                line.NoSignal.gameObject.SetActive(bars == 0);
                Color lit = bars == 1 ? Palette().CautionColor : _look.DescriptionLabel.color, dark = lit;
                dark.a *= 0.25f;
                for (int Index = 0; Index < line.Bar.Length; Index++)
                {
                    line.Bar[Index].color = Index < bars ? lit : dark;
                }
            }
            if (restate)
            {
                line.ShownState = row.State;
                UiStylePalette palette = Palette();
                Set(line.State, SettingsProviderSlimeVR.Text(StateKey(row.State)));
                line.State.color = row.State == SlimeVRTrackerState.Fine ? palette.SuccessColor
                    : row.State == SlimeVRTrackerState.Asleep ? _look.DescriptionLabel.color
                    : row.State == SlimeVRTrackerState.Silent || row.State == SlimeVRTrackerState.Fault ? palette.DangerColor : palette.CautionColor;
            }
        }

        private static string StateKey(SlimeVRTrackerState state)
        {
            switch (state)
            {
                case SlimeVRTrackerState.Asleep: return "tracker.asleep";
                case SlimeVRTrackerState.BatteryLow: return "tracker.batteryLow";
                case SlimeVRTrackerState.Unassigned: return "tracker.unassigned";
                case SlimeVRTrackerState.Fault: return "tracker.fault";
                case SlimeVRTrackerState.Silent: return "tracker.silent";
                default: return "tracker.fine";
            }
        }

        private void ShowButtons()
        {
            if (_content == null)
            {
                return;
            }
            bool counting = BasisSlimeVRBridge.HasPoseCountdown;
            for (int Index = 0; Index < _buttons.Length; Index++)
            {
                ResetButton button = _buttons[Index];
                SlimeVRButtonLook look = SettingsProviderSlimeVRStatus.LookOf(Actions[Index], counting, BasisSlimeVRBridge.PoseCountdownAction, _shown.InVR);
                int seconds = look == SlimeVRButtonLook.Running ? BasisSlimeVRBridge.PoseCountdownSecondsRemaining : 0;
                if (button.Look == look && button.Seconds == seconds)
                {
                    continue;
                }
                button.Look = look;
                button.Seconds = seconds;
                button.Fill.enabled = look == SlimeVRButtonLook.Running;
                button.Button.SetInteractable(look != SlimeVRButtonLook.NeedsVR, SettingsProviderSlimeVR.Text("calibrate.desktop"));
                // Only the label: the title is what search and a shared link know the button by.
                button.Button.Descriptor.TitleLabel.SetText(look != SlimeVRButtonLook.Running ? button.Title
                    : SettingsProviderSlimeVR.Text("counting", button.Title, seconds) + "\n<size=70%>" + SettingsProviderSlimeVR.Text(Index == 0 ? "counting.look" : "counting.cancel") + "</size>");
            }
        }

        private void ShowBody()
        {
            int server = BasisSlimeVRBridge.HasBodyMetrics && BasisSlimeVRBridge.LastBodyMetrics.HasEyeHeight ? Mathf.RoundToInt(BasisSlimeVRBridge.LastBodyMetrics.EyeHeightMeters * 100f) : 0;
            int own = BasisHeightDriver.HasGenuinePlayerEyeHeight ? Mathf.RoundToInt(BasisHeightDriver.PlayerEyeHeight * 100f) : 0;
            if (_hasBody && _serverCm == server && _ownCm == own)
            {
                return;
            }
            _hasBody = true;
            _serverCm = server;
            _ownCm = own;
            UiStylePalette palette = Palette();
            int apart = Mathf.Abs(server - own);
            bool known = server > 0 && own > 0, same = apart < 1;
            _serverHeight.SetText(Metres(server));
            _ownHeight.SetText(Metres(own));
            _ownHeight.color = known && !same ? palette.CautionColor : _bodyCard.TitleLabel.color;
            _difference.color = same ? palette.SuccessColor : palette.CautionColor;
            _difference.SetText(!known ? string.Empty : same ? SettingsProviderSlimeVR.Text("same") : SettingsProviderSlimeVR.Text("apart", apart));
        }

        private static string Metres(int centimetres) => centimetres > 0 ? (centimetres / 100f).ToString("F2") + " m" : "-";

        private bool ShowSource()
        {
            int direct = BasisSlimeVRBridge.DirectTrackerCount, runtime = BasisSlimeVRBridge.RuntimeTrackerCount;
            if (_hasSource && _direct == direct && _throughRuntime == runtime)
            {
                return false;
            }
            _hasSource = true;
            _direct = direct;
            _throughRuntime = runtime;
            _source.Descriptor.SetDescription(direct > 0 && runtime > 0 ? SettingsProviderSlimeVR.Text("now.both", direct, runtime)
                : direct > 0 ? SettingsProviderSlimeVR.Text("now.direct", direct)
                : runtime > 0 ? SettingsProviderSlimeVR.Text("now.steamvr", runtime)
                : SettingsProviderSlimeVR.Text("now.none"));
            return true;
        }

        // ---- Pieces --------------------------------------------------------------------------------

        private static UiStylePalette Palette() => UiStyleSettings.GetActivePalette();

        private TrackerLine MakeLine(bool divided)
        {
            TrackerLine line = new TrackerLine();
            RectTransform row = AddRow(_trackerList, "Tracker", RowHeight);
            AddLine(row, 12f);
            line.Row = row.gameObject;
            if (divided)
            {
                Image divider = AddShape(row, "Divider", 1f);
                divider.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                RectTransform rect = divider.rectTransform;
                rect.anchorMin = new Vector2(0f, 1f);
                rect.anchorMax = Vector2.one;
                rect.sizeDelta = new Vector2(0f, 1.5f);
                rect.anchoredPosition = Vector2.zero;
                Color color = _look.DescriptionLabel.color;
                color.a *= 0.18f;
                divider.color = color;
            }
            line.Part = AddCell(row, _look.TitleLabel, RowText, -1f, TextAlignmentOptions.MidlineLeft);
            line.UserName = AddCell(row, _look.DescriptionLabel, SmallText * 0.9f, 0f, TextAlignmentOptions.MidlineLeft);
            line.UserName.richText = false;

            RectTransform battery = AddRow(row, "Battery", RowHeight);
            Fix(battery, BatteryRoom, RowHeight);
            AddLine(battery, 10f);
            Image frame = AddShape(battery, "Icon", 4f);
            Fix(frame, BatteryWidth, 18f);
            Color frameColor = _look.DescriptionLabel.color;
            frameColor.a *= 0.3f;
            frame.color = frameColor;
            line.Icon = frame.gameObject;
            line.Charge = AddShape(frame.transform, "Charge", 3f);
            RectTransform charge = line.Charge.rectTransform;
            charge.anchorMin = charge.anchorMax = charge.pivot = new Vector2(0f, 0.5f);
            charge.anchoredPosition = new Vector2(2f, 0f);
            line.Battery = AddCell(battery, _look.TitleLabel, SmallText, 0f, TextAlignmentOptions.MidlineLeft);

            RectTransform signal = AddRow(row, "Signal", RowHeight);
            Fix(signal, SignalRoom, RowHeight);
            line.NoSignal = AddLabel(signal, "Unknown", _look.DescriptionLabel, SmallText);
            line.NoSignal.alignment = TextAlignmentOptions.MidlineLeft;
            Fill(line.NoSignal.rectTransform);
            line.NoSignal.SetText("-");
            RectTransform bars = AddRow(signal, "Bars", RowHeight);
            Fill(bars);
            line.Bars = bars.gameObject;
            for (int Index = 0; Index < line.Bar.Length; Index++)
            {
                Image bar = AddShape(bars, "Bar", 2f);
                RectTransform rect = bar.rectTransform;
                rect.anchorMin = rect.anchorMax = new Vector2(0f, 0.5f);
                rect.pivot = Vector2.zero;
                rect.sizeDelta = new Vector2(7f, 7f + Index * 6f);
                rect.anchoredPosition = new Vector2(Index * 10f, -13f);
                line.Bar[Index] = bar;
            }
            line.State = AddCell(row, _look.DescriptionLabel, SmallText, StateRoom, TextAlignmentOptions.MidlineRight);
            return line;
        }

        private TextMeshProUGUI AddCaption(RectTransform content, string key)
        {
            TextMeshProUGUI label = AddLabel(content, "Caption", _look.DescriptionLabel, SmallText);
            label.alignment = TextAlignmentOptions.BottomLeft;
            label.margin = new Vector4(8f, 6f, 8f, 2f);
            label.rectTransform.sizeDelta = new Vector2(0f, CaptionHeight);
            label.SetText(SettingsProviderSlimeVR.Text(key));
            return label;
        }

        /// <summary>A place in a line. No width takes what the others leave, a negative one is as wide as its text.</summary>
        private static TextMeshProUGUI AddCell(RectTransform line, TextMeshProUGUI like, float size, float width, TextAlignmentOptions alignment)
        {
            TextMeshProUGUI label = AddLabel(line, "Cell", like, size);
            label.alignment = alignment;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            if (width < 0f)
            {
                return label;
            }
            LayoutElement layout = label.gameObject.AddComponent<LayoutElement>();
            layout.minWidth = layout.preferredWidth = width;
            layout.flexibleWidth = width > 0f ? 0f : 1f;
            if (width > 0f)
            {
                FitOneLine(label, size * 0.6f, size);
            }
            return label;
        }

        private static void FitOneLine(TextMeshProUGUI label, float smallest, float largest)
        {
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.enableAutoSizing = true;
            label.fontSizeMin = smallest;
            label.fontSizeMax = largest;
        }

        private static TextMeshProUGUI AddLabel(Transform parent, string name, TextMeshProUGUI like, float size)
        {
            GameObject made = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            made.transform.SetParent(parent, false);
            TextMeshProUGUI label = made.AddComponent<TextMeshProUGUI>();
            label.raycastTarget = false;
            label.font = like.font;
            label.fontSharedMaterial = like.fontSharedMaterial;
            label.fontStyle = like.fontStyle;
            label.color = like.color;
            label.fontSize = size;
            return label;
        }

        private static void Set(TextMeshProUGUI label, string text)
        {
            if (label.text != text)
            {
                label.SetText(text);
            }
        }

        private static RectTransform AddRow(Transform parent, string name, float height)
        {
            GameObject made = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            RectTransform rect = (RectTransform)made.transform;
            rect.SetParent(parent, false);
            rect.sizeDelta = new Vector2(0f, height);
            if (height > 0f)
            {
                LayoutElement layout = made.AddComponent<LayoutElement>();
                layout.minHeight = layout.preferredHeight = height;
            }
            return rect;
        }

        private static HorizontalLayoutGroup AddLine(RectTransform row, float spacing)
        {
            HorizontalLayoutGroup line = row.gameObject.AddComponent<HorizontalLayoutGroup>();
            line.spacing = spacing;
            line.childAlignment = TextAnchor.MiddleLeft;
            line.childControlWidth = line.childControlHeight = true;
            line.childForceExpandWidth = line.childForceExpandHeight = false;
            return line;
        }

        private static void Fix(Component part, float width, float height)
        {
            if (!part.TryGetComponent(out LayoutElement layout))
            {
                layout = part.gameObject.AddComponent<LayoutElement>();
            }
            layout.minWidth = layout.preferredWidth = width;
            layout.minHeight = layout.preferredHeight = height;
            layout.flexibleWidth = 0f;
        }

        private static void Fill(RectTransform rect)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        private Image AddShape(Transform parent, string name, float radius)
        {
            GameObject made = new GameObject(name, typeof(RectTransform)) { layer = parent.gameObject.layer };
            made.transform.SetParent(parent, false);
            Image image = made.AddComponent<Image>();
            image.raycastTarget = false;
            if (_look.TryGetComponent(out Image shape))
            {
                image.material = shape.material;
                image.sprite = shape.sprite;
                image.type = Image.Type.Sliced;
                // The menu's round picture has corners of 50 units.
                image.pixelsPerUnitMultiplier = 50f / radius;
            }
            return image;
        }

        /// <summary>Lies over the button's own background and under its text.</summary>
        private static Image AddFill(PanelButton button)
        {
            GameObject made = new GameObject("Counting", typeof(RectTransform)) { layer = button.gameObject.layer };
            made.transform.SetParent(button.transform, false);
            made.transform.SetAsFirstSibling();
            made.AddComponent<LayoutElement>().ignoreLayout = true;
            Fill((RectTransform)made.transform);
            Image fill = made.AddComponent<Image>();
            fill.raycastTarget = false;
            fill.enabled = false;
            fill.color = CountingColor;
            Image shape = button.ButtonComponent != null ? button.ButtonComponent.image : null;
            if (shape != null)
            {
                fill.material = shape.material;
                fill.sprite = shape.sprite;
                fill.type = shape.type;
                fill.pixelsPerUnitMultiplier = shape.pixelsPerUnitMultiplier;
            }
            return fill;
        }
    }
}
#endif
