using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Google.FlatBuffers;
using solarxr_protocol;
using solarxr_protocol.datatypes;
using solarxr_protocol.data_feed;
using solarxr_protocol.data_feed.device_data;
using solarxr_protocol.data_feed.tracker;
using solarxr_protocol.rpc;

namespace Basis.Integration.SlimeVR
{
    /// <summary>
    /// Body proportions as reported by SlimeVR's skeleton config.
    /// UserHeightMeters is SlimeVR's internal "user height": the standing floor-to-eye height
    /// (the sum of its NECK..LOWER_LEG height offsets), NOT the full head-to-floor height.
    /// </summary>
    public sealed class SlimeVRSkeletonConfig
    {
        public float UserHeightMeters;
        public readonly Dictionary<SkeletonBone, float> Parts = new Dictionary<SkeletonBone, float>();

        public bool TryGet(SkeletonBone bone, out float meters) => Parts.TryGetValue(bone, out meters);
    }

    /// <summary>
    /// A SlimeVR quaternion (x, y, z, w) in SlimeVR's own coordinate frame. Kept deliberately
    /// frame-agnostic: it is only ever compared against other SlimeVR quaternions (an angular
    /// delta), never mixed into Unity space, so no handedness conversion is needed or implied.
    /// </summary>
    public struct SlimeVRQuat
    {
        public float X, Y, Z, W;
    }

    /// <summary>A SlimeVR position (metres) in SlimeVR's own right-handed frame. Convert with
    /// BasisSlimeVRFrameAlign.FlipHandedness before using it in Unity space.</summary>
    public struct SlimeVRVec3
    {
        public float X, Y, Z;
    }

    /// <summary>One solved skeleton bone from SlimeVR's bones datafeed (only the head joint position is kept).</summary>
    public struct SlimeVRBone
    {
        public BodyPart BodyPart;
        public bool HasHeadPosition;
        public SlimeVRVec3 HeadPosition;
    }

    /// <summary>One SlimeVR tracker flattened together with its owning device's hardware status.</summary>
    public sealed class SlimeVRTrackerSnapshot
    {
        public string DeviceName;
        public string DisplayName;
        public string CustomName;
        public BodyPart BodyPart;
        public TrackerStatus Status;
        public bool IsAsleep;
        public bool IsHmd;
        public bool IsComputed;

        public bool HasBattery;
        public float BatteryPercent;
        public float BatteryVoltage;
        public bool HasRssi;
        public int RssiDbm;

        public bool HasDeviceId;
        public ushort DeviceId;
        /// <summary>Tells the trackers of one device apart; an extension is a second one on the same device.</summary>
        public ushort TrackerId;
        /// <summary>True for entries from the synthetic (solved/computed) tracker list.</summary>
        public bool IsSynthetic;

        /// <summary>True when this tracker is IMU-based — the trackers whose mounting orientation matters.</summary>
        public bool IsImu;

        /// <summary>
        /// SlimeVR's solved tracker position (metres, SlimeVR frame). Only populated while skeleton
        /// data is requested (<see cref="BasisSolarXRClient.EnableSkeletonData"/>); used as a frame
        /// correspondence against the same tracker's Basis pose.
        /// </summary>
        public bool HasPosition;
        public SlimeVRVec3 Position;

        /// <summary>SlimeVR's fused tracker rotation (SlimeVR frame). Populated only while skeleton/pose
        /// data is requested. Convert with BasisSlimeVRFrameAlign.FlipHandedness for Unity use.</summary>
        public bool HasRotation;
        public SlimeVRQuat Rotation;

        /// <summary>SlimeVR's persisted mounting orientation (the tracker's rotation as worn on the body).</summary>
        public bool HasMountingOrientation;
        public SlimeVRQuat MountingOrientation;

        /// <summary>
        /// Live mounting-reset orientation. SlimeVR recomputes this each run and it overrides
        /// <see cref="MountingOrientation"/> while present, so it is the value to trust.
        /// </summary>
        public bool HasMountingResetOrientation;
        public SlimeVRQuat MountingResetOrientation;

        internal void SetBattery(bool known, byte percent)
        {
            // The server writes "unknown" and "charging" as -1, which arrives here as 255.
            HasBattery = known && percent <= 100;
            BatteryPercent = HasBattery ? percent : 0f;
        }

        internal void SetSignal(bool known, short dbm)
        {
            HasRssi = known && dbm < 0;
            RssiDbm = HasRssi ? dbm : 0;
        }

        internal void Clear()
        {
            DeviceName = null;
            DisplayName = null;
            CustomName = null;
            BodyPart = BodyPart.NONE;
            Status = TrackerStatus.NONE;
            IsAsleep = false;
            IsHmd = false;
            IsComputed = false;
            HasBattery = false;
            BatteryPercent = 0f;
            BatteryVoltage = 0f;
            HasRssi = false;
            RssiDbm = 0;
            HasDeviceId = false;
            DeviceId = 0;
            TrackerId = 0;
            IsSynthetic = false;
            IsImu = false;
            HasPosition = false;
            Position = default;
            HasRotation = false;
            Rotation = default;
            HasMountingOrientation = false;
            MountingOrientation = default;
            HasMountingResetOrientation = false;
            MountingResetOrientation = default;
        }

        /// <summary>
        /// The mounting orientation currently in effect (reset overrides persisted). Returns false
        /// when neither is known (non-IMU trackers, HMD).
        /// </summary>
        public bool TryGetEffectiveMounting(out SlimeVRQuat mounting)
        {
            if (HasMountingResetOrientation)
            {
                mounting = MountingResetOrientation;
                return true;
            }
            if (HasMountingOrientation)
            {
                mounting = MountingOrientation;
                return true;
            }
            mounting = default;
            return false;
        }
    }

    /// <summary>
    /// Which SolarXR transport <see cref="BasisSolarXRClient"/> uses. WebSocket works on every
    /// released server today; Pipe (Windows named pipe / unix socket elsewhere) is the transport
    /// SlimeVR keeps once websockets are deprecated, but needs a server whose pipe bridge
    /// actually responds (broken up to and including v20.1.0).
    /// </summary>
    public enum SolarXRTransportKind
    {
        WebSocket,
        Pipe
    }

    /// <summary>
    /// Talks to a local SlimeVR server over the SolarXR protocol, using the transport selected
    /// by <see cref="Transport"/>: the websocket on ws://127.0.0.1:21110 (all servers; one
    /// MessageBundle per binary message), or the RPC named pipe \\.\pipe\SlimeVRRpc on Windows /
    /// unix socket elsewhere (server v20.1+, framed as a 4-byte little-endian length prefix that
    /// includes itself + MessageBundle).
    /// Runs a background worker thread that connects, retries while the server is absent, and
    /// keeps a skeleton-config poll + datafeed alive. All callbacks fire ON THE WORKER THREAD.
    /// </summary>
    public sealed class BasisSolarXRClient : IDisposable
    {
        public const string DefaultEndpointName = "SlimeVRRpc";
        public const string DefaultWebSocketUrl = "ws://127.0.0.1:21110";

        public string EndpointName = DefaultEndpointName;
        public string WebSocketUrl = DefaultWebSocketUrl;
        public SolarXRTransportKind Transport = SolarXRTransportKind.WebSocket;
        public int ConnectTimeoutMs = 2000;
        public int ReconnectDelayMs = 5000;
        /// <summary>
        /// A healthy server answers the connect-time skeleton config request within milliseconds;
        /// if NOTHING arrives in this window the transport is considered mute and the connection
        /// is torn down and retried. On the pipe this catches the server-side bridge bug where
        /// \\.\pipe\SlimeVRRpc accepts connections and reads requests but every response is a
        /// zero-byte write (up to v20.1.0, WindowsNamedPipeRpcConnection.send sends
        /// bytes.remaining() == 0 after src.put(bytes) consumed it), and a log points the user
        /// at the WebSocket setting.
        /// </summary>
        public int FirstMessageTimeoutMs = 6000;
        /// <summary>Re-request the skeleton config at this cadence so SlimeVR-side recalibration (autobone, height calibration, manual edits) flows through.</summary>
        public int SkeletonConfigPollMs = 15000;
        public ushort DataFeedIntervalMs = 500;
        public bool EnableDataFeed = true;

        /// <summary>
        /// When true the datafeed also carries every tracker's solved position + rotation (and runs at
        /// <see cref="PoseFeedIntervalMs"/> instead of <see cref="DataFeedIntervalMs"/>), so Basis can
        /// source the trackers directly from the SlimeVR server. Off by default — pure status/metadata.
        /// </summary>
        public bool EnablePoseFeed;
        /// <summary>
        /// The server sends on its next tick after this, so 4 comes to a packet about every 6 ms. Slower than the frames it
        /// shows as steps in a moving tracker.
        /// </summary>
        public ushort PoseFeedIntervalMs = 4;

        public Action<string> Log = _ => { };
        public Action<string> LogError = _ => { };

        // Worker-thread callbacks.
        public Action<bool> ConnectionChanged;
        public Action<SlimeVRSkeletonConfig> SkeletonConfigReceived;
        /// <summary>The list belongs to the receiver until it gives it back to <see cref="Pool"/>.</summary>
        public Action<List<SlimeVRTrackerSnapshot>> TrackersReceived;
        public readonly BasisSolarXRSnapshotPool Pool = new BasisSolarXRSnapshotPool();

        /// <summary>A reset, asked for from here or anywhere else, started or is done.</summary>
        public Action<ResetType, ResetStatus> ResetStatusReceived;

        public bool IsConnected { get; private set; }
        /// <summary>The last try to reach the server got no answer.</summary>
        public bool LastConnectFailed { get; private set; }
        public bool IsRunning => _running;
        /// <summary>"pipe", "socket" or "websocket" while connected.</summary>
        public string TransportName { get; private set; }

        private volatile bool _running;
        private Thread _thread;
        private ISolarXRTransport _transport;
        private static readonly byte[] EmptyBundle = BuildEmptyBundle();
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private CancellationTokenSource _cts;
        private uint _txId;
        private readonly System.Diagnostics.Stopwatch _pollClock = System.Diagnostics.Stopwatch.StartNew();
        private long _lastSkeletonPollMs;
        private bool _warnedMutePipe;
        /// <summary>The server sends bones (version 22 on). Null until its first update told.</summary>
        private bool? _sendsBones;

        public void Start()
        {
            if (_running)
            {
                return;
            }
            _running = true;
            _cts = new CancellationTokenSource();
            _thread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "BasisSlimeVR"
            };
            _thread.Start();
        }

        public void Stop()
        {
            if (!_running)
            {
                return;
            }
            _running = false;
            _cts?.Cancel();
            CloseTransport();
        }

        public void Dispose() => Stop();

        public void RequestSkeletonConfig()
        {
            if (_sendsBones == true)
            {
                _ = SendAsync(BasisSolarXRBoneFeed.BuildSkeletonRequest(++_txId));
                return;
            }
            _ = SendAsync(BuildRpc(b =>
            {
                SkeletonConfigRequest.StartSkeletonConfigRequest(b);
                return (RpcMessage.SkeletonConfigRequest, SkeletonConfigRequest.EndSkeletonConfigRequest(b).Value);
            }));
        }

        /// <summary>Ask SlimeVR to run one of its resets (Yaw / Full / Mounting), same as the tray or GUI buttons.</summary>
        public void RequestReset(ResetType type)
        {
            if (_sendsBones == true)
            {
                _ = SendAsync(BasisSolarXRBoneFeed.BuildResetRequest(type, ++_txId));
                return;
            }
            _ = SendAsync(BuildRpc(b =>
            {
                ResetRequest.StartResetRequest(b);
                ResetRequest.AddResetType(b, type);
                return (RpcMessage.ResetRequest, ResetRequest.EndResetRequest(b).Value);
            }));
        }

        private void WorkerLoop()
        {
            var token = _cts.Token;
            while (_running)
            {
                try
                {
                    _transport = Connect(token);
                    IsConnected = true;
                    LastConnectFailed = false;
                    Log($"Connected to SlimeVR over {TransportName}");
                    _sendsBones = null;
                    ConnectionChanged?.Invoke(true);

                    _lastSkeletonPollMs = _pollClock.ElapsedMilliseconds;
                    if (EnableDataFeed)
                    {
                        // The first update tells how this server wants to be asked for the rest.
                        _ = SendAsync(BuildStartDataFeed());
                    }
                    else
                    {
                        RequestSkeletonConfig();
                    }

                    ReadLoop(token);
                }
                catch (Exception e)
                {
                    LastConnectFailed = !IsConnected;
                    if (_running && IsConnected)
                    {
                        Log($"SlimeVR connection lost: {e.Message}");
                    }
                }
                finally
                {
                    CloseTransport();
                    if (IsConnected)
                    {
                        IsConnected = false;
                        try
                        {
                            ConnectionChanged?.Invoke(false);
                        }
                        catch (Exception e)
                        {
                            LogError($"SlimeVR ConnectionChanged handler failed: {e}");
                        }
                    }
                }

                if (_running)
                {
                    token.WaitHandle.WaitOne(ReconnectDelayMs);
                }
            }
        }

        private ISolarXRTransport Connect(CancellationToken token)
        {
            return Transport == SolarXRTransportKind.Pipe ? ConnectNative() : ConnectWebSocket(token);
        }

        private ISolarXRTransport ConnectNative()
        {
            if (Path.DirectorySeparatorChar == '\\')
            {
                var pipe = new NamedPipeClientStream(".", EndpointName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    pipe.Connect(ConnectTimeoutMs);
                }
                catch
                {
                    pipe.Dispose();
                    throw;
                }
                TransportName = "pipe";
                return new LengthPrefixedStreamTransport(pipe);
            }

            string dir = Environment.GetEnvironmentVariable("SLIMEVR_SOCKET_DIR")
                ?? Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR")
                ?? Path.GetTempPath();
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                socket.Connect(new UnixDomainSocketEndPoint(Path.Combine(dir, EndpointName)));
            }
            catch
            {
                socket.Dispose();
                throw;
            }
            TransportName = "socket";
            return new LengthPrefixedStreamTransport(new NetworkStream(socket, ownsSocket: true));
        }

        private ISolarXRTransport ConnectWebSocket(CancellationToken token)
        {
            var webSocket = new ClientWebSocket();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(ConnectTimeoutMs);
                webSocket.ConnectAsync(new Uri(WebSocketUrl), timeout.Token).GetAwaiter().GetResult();
            }
            catch
            {
                webSocket.Dispose();
                throw;
            }
            TransportName = "websocket";
            return new WebSocketTransport(webSocket);
        }

        private void ReadLoop(CancellationToken token)
        {
            bool receivedAnything = false;
            var message = new Message();
            while (_running && !token.IsCancellationRequested)
            {
                ISolarXRTransport transport = _transport ?? throw new IOException("Not connected");
                try
                {
                    transport.ReadMessage(message, receivedAnything ? 0 : FirstMessageTimeoutMs);
                }
                catch (TimeoutException)
                {
                    if (!receivedAnything && TransportName != "websocket" && !_warnedMutePipe)
                    {
                        _warnedMutePipe = true;
                        Log($"SlimeVR accepted the {TransportName} connection but never responded — the server's pipe bridge is broken (all builds up to v20.1.0); update the server or set the SlimeVR connection method to WebSocket");
                    }
                    throw;
                }
                receivedAnything = true;
                if (transport.AnswersEveryMessage)
                {
                    Answer(transport);
                }
                try
                {
                    ParseBundle(new ByteBuffer(message, 0));
                }
                catch (Exception e)
                {
                    // A malformed bundle should not kill the connection.
                    LogError($"SlimeVR message parse failed: {e}");
                }

                if (_pollClock.ElapsedMilliseconds - _lastSkeletonPollMs >= SkeletonConfigPollMs)
                {
                    _lastSkeletonPollMs = _pollClock.ElapsedMilliseconds;
                    RequestSkeletonConfig();
                }
            }
        }

        private void ParseBundle(ByteBuffer message)
        {
            BasisSolarXRBoneFeed.Fields root = default;
            root.__init(message.GetInt(0), message);
            LearnServer(root);
            if (_sendsBones == true)
            {
                ParseBoneBundle(root);
                return;
            }
            var bundle = MessageBundle.GetRootAsMessageBundle(message);

            for (int i = 0; i < bundle.RpcMsgsLength; i++)
            {
                var header = bundle.RpcMsgs(i);
                if (!header.HasValue)
                {
                    continue;
                }
                HandleRpc(header.Value);
            }

            // Until an update showed which server this is, none can be read safely.
            for (int i = 0; _sendsBones != null && i < bundle.DataFeedMsgsLength; i++)
            {
                var header = bundle.DataFeedMsgs(i);
                if (!header.HasValue || header.Value.MessageType != DataFeedMessage.DataFeedUpdate)
                {
                    continue;
                }
                HandleDataFeedUpdate(header.Value.MessageAsDataFeedUpdate());
            }
        }

        /// <summary>Both kinds of server understand the same feed request, and the first update shows which one this is.</summary>
        private void LearnServer(BasisSolarXRBoneFeed.Fields root)
        {
            for (int i = 0; _sendsBones == null && i < root.Length(0); i++)
            {
                if (!TryGetUpdate(root.Item(0, i), out BasisSolarXRBoneFeed.Fields update))
                {
                    continue;
                }
                _sendsBones = BasisSolarXRBoneFeed.HasBones(update);
                if (_sendsBones != null)
                {
                    RequestSkeletonConfig();
                }
            }
        }

        private static bool TryGetUpdate(BasisSolarXRBoneFeed.Fields header, out BasisSolarXRBoneFeed.Fields update)
        {
            update = default;
            return header.Byte(0) == (byte)DataFeedMessage.DataFeedUpdate && header.TryTable(1, out update);
        }

        private void ParseBoneBundle(BasisSolarXRBoneFeed.Fields root)
        {
            int answers = root.Length(1);
            for (int i = 0; i < answers; i++)
            {
                byte[] reply = BasisSolarXRBoneFeed.ReadRpc(root.Item(1, i), SkeletonConfigReceived, ResetStatusReceived);
                if (reply != null)
                {
                    _ = SendAsync(reply);
                }
            }
            int updates = root.Length(0);
            for (int i = 0; i < updates; i++)
            {
                if (TryGetUpdate(root.Item(0, i), out BasisSolarXRBoneFeed.Fields update))
                {
                    List<SlimeVRTrackerSnapshot> trackers = Pool.RentList();
                    BasisSolarXRBoneFeed.ReadUpdate(update, Pool, trackers);
                    TrackersReceived?.Invoke(trackers);
                }
            }
        }

        private void HandleRpc(RpcMessageHeader header)
        {
            switch (header.MessageType)
            {
                case RpcMessage.SkeletonConfigResponse:
                {
                    var response = header.MessageAsSkeletonConfigResponse();
                    var config = new SlimeVRSkeletonConfig
                    {
                        UserHeightMeters = response.UserHeight
                    };
                    for (int j = 0; j < response.SkeletonPartsLength; j++)
                    {
                        var part = response.SkeletonParts(j);
                        if (part.HasValue)
                        {
                            config.Parts[part.Value.Bone] = part.Value.Value;
                        }
                    }
                    SkeletonConfigReceived?.Invoke(config);
                    break;
                }
                case RpcMessage.ResetResponse:
                {
                    var response = header.MessageAsResetResponse();
                    ResetStatusReceived?.Invoke(response.ResetType, response.Status);
                    break;
                }
                case RpcMessage.HeartbeatRequest:
                {
                    _ = SendAsync(BuildRpc(b =>
                    {
                        HeartbeatResponse.StartHeartbeatResponse(b);
                        return (RpcMessage.HeartbeatResponse, HeartbeatResponse.EndHeartbeatResponse(b).Value);
                    }, header.TxId?.Id));
                    break;
                }
            }
        }

        private void HandleDataFeedUpdate(DataFeedUpdate update)
        {
            List<SlimeVRTrackerSnapshot> trackers = Pool.RentList();

            for (int i = 0; i < update.DevicesLength; i++)
            {
                var device = update.Devices(i);
                if (!device.HasValue)
                {
                    continue;
                }
                var hardwareInfo = device.Value.HardwareInfo;
                var hardwareStatus = device.Value.HardwareStatus;
                string deviceName = Pool.Text(device.Value.GetCustomNameBytes());
                if (string.IsNullOrEmpty(deviceName) && hardwareInfo.HasValue)
                {
                    deviceName = Pool.Text(hardwareInfo.Value.GetDisplayNameBytes()) ?? Pool.Text(hardwareInfo.Value.GetModelBytes());
                }

                for (int t = 0; t < device.Value.TrackersLength; t++)
                {
                    var tracker = device.Value.Trackers(t);
                    if (!tracker.HasValue)
                    {
                        continue;
                    }
                    var snapshot = BuildSnapshot(tracker.Value, isSynthetic: false);
                    snapshot.DeviceName = deviceName;
                    if (device.Value.Id.HasValue)
                    {
                        snapshot.HasDeviceId = true;
                        snapshot.DeviceId = device.Value.Id.Value.Id;
                    }
                    if (hardwareStatus.HasValue)
                    {
                        var status = hardwareStatus.Value;
                        snapshot.SetBattery(status.BatteryPctEstimate.HasValue, status.BatteryPctEstimate ?? 0);
                        if (status.BatteryVoltage.HasValue)
                        {
                            snapshot.BatteryVoltage = status.BatteryVoltage.Value;
                        }
                        snapshot.SetSignal(status.Rssi.HasValue, status.Rssi ?? 0);
                    }
                    trackers.Add(snapshot);
                }
            }

            for (int i = 0; i < update.SyntheticTrackersLength; i++)
            {
                var tracker = update.SyntheticTrackers(i);
                if (tracker.HasValue)
                {
                    trackers.Add(BuildSnapshot(tracker.Value, isSynthetic: true));
                }
            }

            TrackersReceived?.Invoke(trackers);
        }

        private SlimeVRTrackerSnapshot BuildSnapshot(TrackerData tracker, bool isSynthetic)
        {
            SlimeVRTrackerSnapshot snapshot = Pool.Rent();
            snapshot.Status = tracker.Status;
            snapshot.IsSynthetic = isSynthetic;
            snapshot.TrackerId = tracker.TrackerId?.TrackerNum ?? 0;
            var info = tracker.Info;
            if (info.HasValue)
            {
                snapshot.BodyPart = info.Value.BodyPart;
                snapshot.DisplayName = Pool.Text(info.Value.GetDisplayNameBytes());
                snapshot.CustomName = Pool.Text(info.Value.GetCustomNameBytes());
                snapshot.IsHmd = info.Value.IsHmd;
                snapshot.IsComputed = info.Value.IsComputed;
                snapshot.IsImu = info.Value.IsImu;

                // Mounting orientation rides along in TrackerInfo (the `info` mask we already request),
                // so this needs no extra datafeed fields — it was simply being dropped before.
                var mounting = info.Value.MountingOrientation;
                if (mounting.HasValue)
                {
                    snapshot.HasMountingOrientation = true;
                    snapshot.MountingOrientation = new SlimeVRQuat
                    {
                        X = mounting.Value.X,
                        Y = mounting.Value.Y,
                        Z = mounting.Value.Z,
                        W = mounting.Value.W
                    };
                }
                var mountingReset = info.Value.MountingResetOrientation;
                if (mountingReset.HasValue)
                {
                    snapshot.HasMountingResetOrientation = true;
                    snapshot.MountingResetOrientation = new SlimeVRQuat
                    {
                        X = mountingReset.Value.X,
                        Y = mountingReset.Value.Y,
                        Z = mountingReset.Value.Z,
                        W = mountingReset.Value.W
                    };
                }
            }

            var position = tracker.Position;
            if (position.HasValue)
            {
                snapshot.HasPosition = true;
                snapshot.Position = new SlimeVRVec3 { X = position.Value.X, Y = position.Value.Y, Z = position.Value.Z };
            }
            var rotation = tracker.Rotation;
            if (rotation.HasValue)
            {
                snapshot.HasRotation = true;
                snapshot.Rotation = new SlimeVRQuat { X = rotation.Value.X, Y = rotation.Value.Y, Z = rotation.Value.Z, W = rotation.Value.W };
            }
            return snapshot;
        }

        private byte[] BuildRpc(Func<FlatBufferBuilder, (RpcMessage type, int offset)> build, uint? echoTxId = null)
        {
            var b = new FlatBufferBuilder(256);
            var (type, message) = build(b);

            RpcMessageHeader.StartRpcMessageHeader(b);
            RpcMessageHeader.AddTxId(b, TransactionId.CreateTransactionId(b, echoTxId ?? ++_txId));
            RpcMessageHeader.AddMessageType(b, type);
            RpcMessageHeader.AddMessage(b, message);
            var header = RpcMessageHeader.EndRpcMessageHeader(b);

            var rpcMsgs = MessageBundle.CreateRpcMsgsVector(b, new[] { header });
            MessageBundle.StartMessageBundle(b);
            MessageBundle.AddRpcMsgs(b, rpcMsgs);
            b.Finish(MessageBundle.EndMessageBundle(b).Value);
            return b.SizedByteArray();
        }

        private byte[] BuildStartDataFeed()
        {
            var b = new FlatBufferBuilder(256);

            // Poses ride the same feed as status/info; requesting them just adds the position+rotation
            // fields and speeds the cadence up. Off, this is exactly the original status-only feed.
            bool pose = EnablePoseFeed;
            ushort intervalMs = pose ? PoseFeedIntervalMs : DataFeedIntervalMs;

            var deviceTrackerMask = TrackerDataMask.CreateTrackerDataMask(b, info: true, status: true, rotation: true, position: pose);
            var deviceMask = DeviceDataMask.CreateDeviceDataMask(b, deviceTrackerMask, device_data: true);
            // Servers that send bones read this as their list of bone fields: part, length, rotation, orientation and, in the
            // place of the acceleration no computed tracker has, the end of the bone.
            var syntheticMask = TrackerDataMask.CreateTrackerDataMask(b, info: true, status: true, rotation: pose, position: pose, raw_acceleration: pose);
            var config = DataFeedConfig.CreateDataFeedConfig(b,
                minimum_time_since_last: intervalMs,
                data_maskOffset: deviceMask,
                synthetic_trackers_maskOffset: syntheticMask,
                bone_mask: false,
                stay_aligned_pose_mask: false,
                server_guards_mask: false);

            var feeds = StartDataFeed.CreateDataFeedsVector(b, new[] { config });
            var start = StartDataFeed.CreateStartDataFeed(b, feeds);

            DataFeedMessageHeader.StartDataFeedMessageHeader(b);
            DataFeedMessageHeader.AddMessageType(b, DataFeedMessage.StartDataFeed);
            DataFeedMessageHeader.AddMessage(b, start.Value);
            var header = DataFeedMessageHeader.EndDataFeedMessageHeader(b);

            var messages = MessageBundle.CreateDataFeedMsgsVector(b, new[] { header });
            MessageBundle.StartMessageBundle(b);
            MessageBundle.AddDataFeedMsgs(b, messages);
            b.Finish(MessageBundle.EndMessageBundle(b).Value);
            return b.SizedByteArray();
        }

        private async Task SendAsync(byte[] payload)
        {
            try
            {
                ISolarXRTransport transport = _transport;
                if (transport == null)
                {
                    return;
                }
                await _writeGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await Task.Run(() => transport.WriteMessage(payload)).ConfigureAwait(false);
                }
                finally
                {
                    _writeGate.Release();
                }
            }
            catch (Exception e)
            {
                if (_running)
                {
                    Log($"SlimeVR send failed: {e.Message}");
                }
            }
        }

        /// <summary>
        /// The server writes its feed to the websocket as small pieces without turning Nagle's algorithm off, so each one waits
        /// until the one before is acknowledged, and a system that has nothing to send holds that acknowledgement back for some
        /// 40 ms: the poses then arrive in bunches, 25 times a second. Anything sent back carries the acknowledgement with it,
        /// and a bundle with nothing in it asks nothing of the server.
        /// </summary>
        private void Answer(ISolarXRTransport transport)
        {
            _writeGate.Wait();
            try
            {
                transport.WriteMessage(EmptyBundle);
            }
            finally
            {
                _writeGate.Release();
            }
        }

        private static byte[] BuildEmptyBundle()
        {
            var b = new FlatBufferBuilder(16);
            MessageBundle.StartMessageBundle(b);
            b.Finish(MessageBundle.EndMessageBundle(b).Value);
            return b.SizedByteArray();
        }

        private void CloseTransport()
        {
            ISolarXRTransport transport = Interlocked.Exchange(ref _transport, null);
            if (transport != null)
            {
                try
                {
                    transport.Dispose();
                }
                catch
                {
                }
            }
        }

        // ---- Transports ----

        /// <summary>
        /// The message last received. Its bytes are overwritten by the next one, and reading past its end still fails, so a
        /// message cut short is never completed from an older one.
        /// </summary>
        private sealed class Message : ByteBufferAllocator
        {
            private const int LongestBytes = 16 * 1024 * 1024;

            public Message()
            {
                Buffer = new byte[16 * 1024];
            }

            public void Clear() => Length = 0;

            public void Add(int count) => Length += count;

            /// <summary>The free bytes behind the message, at least <paramref name="count"/>.</summary>
            public ArraySegment<byte> Room(int count)
            {
                if (count < 0 || Length + count > LongestBytes)
                {
                    throw new IOException($"SolarXR message too large ({Length} + {count} bytes)");
                }
                if (Buffer.Length < Length + count)
                {
                    byte[] longer = new byte[Math.Max(Length + count, 2 * Buffer.Length)];
                    System.Buffer.BlockCopy(Buffer, 0, longer, 0, Length);
                    Buffer = longer;
                }
                return new ArraySegment<byte>(Buffer, Length, Buffer.Length - Length);
            }

            public override void GrowFront(int newSize) => throw new NotSupportedException();
        }

        private interface ISolarXRTransport : IDisposable
        {
            /// <summary>
            /// Blocking read of one whole MessageBundle payload. Throws when the connection dies;
            /// throws TimeoutException (and kills the connection) when timeoutMs is positive and
            /// nothing arrived in time. timeoutMs &lt;= 0 waits forever.
            /// </summary>
            void ReadMessage(Message message, int timeoutMs);

            /// <summary>Write one whole MessageBundle payload. Caller serializes writes.</summary>
            void WriteMessage(byte[] payload);

            /// <summary>True when the server holds its next message back until something is heard from this side.</summary>
            bool AnswersEveryMessage { get; }
        }

        /// <summary>Pipe/socket framing: 4-byte little-endian length prefix, length includes the prefix itself.</summary>
        private sealed class LengthPrefixedStreamTransport : ISolarXRTransport
        {
            private readonly Stream _stream;
            private readonly byte[] _lengthBuffer = new byte[4];

            public bool AnswersEveryMessage => false;

            public LengthPrefixedStreamTransport(Stream stream)
            {
                _stream = stream;
            }

            public void ReadMessage(Message message, int timeoutMs)
            {
                ReadExact(new ArraySegment<byte>(_lengthBuffer), timeoutMs);
                int total = (_lengthBuffer[0] | (_lengthBuffer[1] << 8) | (_lengthBuffer[2] << 16) | (_lengthBuffer[3] << 24)) - 4;
                message.Clear();
                ArraySegment<byte> room = message.Room(total);
                ReadExact(new ArraySegment<byte>(room.Array, room.Offset, total), 0);
                message.Add(total);
            }

            public void WriteMessage(byte[] payload)
            {
                int length = payload.Length + 4;
                var prefix = new byte[4]
                {
                    (byte)length,
                    (byte)(length >> 8),
                    (byte)(length >> 16),
                    (byte)(length >> 24)
                };
                _stream.Write(prefix, 0, 4);
                _stream.Write(payload, 0, payload.Length);
                _stream.Flush();
            }

            private void ReadExact(ArraySegment<byte> into, int timeoutMs)
            {
                int offset = 0;
                while (offset < into.Count)
                {
                    int read;
                    if (timeoutMs > 0)
                    {
                        var pending = _stream.ReadAsync(into.Array, into.Offset + offset, into.Count - offset);
                        if (!pending.Wait(timeoutMs))
                        {
                            // Abandon the connection: the pending read still owns the buffer.
                            _stream.Dispose();
                            throw new TimeoutException("No data received in time");
                        }
                        read = pending.GetAwaiter().GetResult();
                    }
                    else
                    {
                        read = _stream.Read(into.Array, into.Offset + offset, into.Count - offset);
                    }
                    if (read <= 0)
                    {
                        throw new IOException("Connection closed");
                    }
                    offset += read;
                }
            }

            public void Dispose() => _stream.Dispose();
        }

        /// <summary>Websocket framing: one MessageBundle per binary message, no length prefix.</summary>
        private sealed class WebSocketTransport : ISolarXRTransport
        {
            private readonly ClientWebSocket _webSocket;
            private const int RoomBytes = 4 * 1024;

            /// <summary>Windows acknowledges a local connection at once.</summary>
            public bool AnswersEveryMessage => RuntimeInformation.IsOSPlatform(OSPlatform.Linux);

            public WebSocketTransport(ClientWebSocket webSocket)
            {
                _webSocket = webSocket;
            }

            public void ReadMessage(Message message, int timeoutMs)
            {
                using var timeout = timeoutMs > 0 ? new CancellationTokenSource(timeoutMs) : null;
                message.Clear();
                while (true)
                {
                    WebSocketReceiveResult result;
                    try
                    {
                        result = _webSocket
                            .ReceiveAsync(message.Room(RoomBytes), timeout?.Token ?? CancellationToken.None)
                            .GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException)
                    {
                        _webSocket.Abort();
                        throw new TimeoutException("No data received in time");
                    }
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        throw new IOException("Websocket closed");
                    }
                    message.Add(result.Count);
                    if (!result.EndOfMessage)
                    {
                        continue;
                    }
                    // Text messages are unused by the protocol; skip any that appear.
                    if (result.MessageType == WebSocketMessageType.Binary)
                    {
                        return;
                    }
                    message.Clear();
                }
            }

            public void WriteMessage(byte[] payload)
            {
                _webSocket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Binary,
                    endOfMessage: true, CancellationToken.None).GetAwaiter().GetResult();
            }

            public void Dispose()
            {
                // Abort unblocks a pending ReceiveAsync; a graceful close handshake would hang on it.
                _webSocket.Abort();
                _webSocket.Dispose();
            }
        }
    }
}
