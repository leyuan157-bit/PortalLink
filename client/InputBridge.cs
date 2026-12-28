using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace Portal
{
    internal enum InputExitReason
    {
        InternalRelease, ManualRelease, ManualMenu, SessionTransition, LockRequested,
        ConnectionLost, SettingsOpening, Shutdown, SharingDisabled, PeerSideChanged,
        HooksDisabled, HookInstallFailed, UiStall, PeerTimeout, WarpTimeout,
        AuthorizationRevoked, ParkingFailed, LocalPhysicalTakeover, ReceiverReturnEdge,
        MouseHookError, KeyboardHookError, ReverseBeforeWarp, ReverseAfterWarp,
        PendingButton, PendingWheel, PendingKeyboard, Emergency, LockTogether,
        AnchorInjectionFailed, ReceiverPositionInjectionFailed, OrdinaryKeyHeld,
        PeerRejected, PeerEndReturn, PeerEndCancel, ReceiverMoveInjectionFailed,
        ReceiverButtonInjectionFailed, ReceiverWheelInjectionFailed, ReceiverKeyInjectionFailed,
        InvalidPacket, TransportSendFailed, UiHandleDestroyed
    }

    // Receive must only be called with messages from an authenticated, paired transport.
    // No input/clipboard contents are persisted or logged. All features are opt-in.
    public sealed class InputBridge : IDisposable
    {
        private const byte WireInput = 0x20, WireText = 0x21, WirePng = 0x22;
        private const byte Begin = 1, Accept = 2, End = 3, Move = 4, Button = 5,
            Wheel = 6, Key = 7, Ping = 8, Pong = 9, Reject = 10, Presence = 11;
        // Preserve the original wire values. Opposing edges form adjacent pairs.
        private const int EdgeLeft = 0, EdgeRight = 1, EdgeTop = 2, EdgeBottom = 3;
        private static readonly string[] EdgeNames = { "left", "right", "top", "bottom" };
        private const int MaxClipboardBytes = 512 * 1024, TimeoutMs = 2000;
        private readonly Control _ui;
        private readonly Action<byte[]> _send;
        private readonly ICursorParking _parking;
        private readonly bool _testMode;
        private readonly Func<int> _readDpi;
        private readonly Func<bool> _authorizeInput;
        private readonly bool _clipboardAllowed;
        private bool _authorizationRevoked;
        private readonly PointerMotion _pointerMotion = new PointerMotion();
        private double _mouseSpeedMultiplier = 1.0, _sessionDpiRatio = 1.0;
        private bool _testHooksActive;
        private bool _testDelayAnchorWarp = false, _testFailAnchorWarp = false;
        private static int _nextAnchorWarp;
        private UIntPtr _anchorWarpTag;
        private bool _anchorReady, _anchorCommitted;
        private enum HandoffEvent { SourceStart, BeginSent, BeginReceived, BeginRejectedBusy, BeginRejectedMouseHeld,
            BeginRejectedKeyHeld, BeginRejectedInactive, AcceptSent, AcceptReceived, WarpIssued,
            WarpInjectionAccepted, WarpObserved, WarpCommitted, MarkerOther, MarkerLow32Match, MarkerExact, Exit }
        private enum MarkerObservation { None, Other, Low32Match, Exact }
        private readonly Queue<string> _handoffTrace = new Queue<string>();
        private long _handoffAttempt;
        private int _handoffStarted;
        private string _lastHandoffExit = "None";
        private MarkerObservation _markerObservation;
        private int _anchorWarpStarted;
        private Point _testPosition = new Point(100, 100), _parkingPoint;
        private Rectangle _testDesktopBounds = new Rectangle(0, 0, 1920, 1080);
        private bool _localOwner = true, _peerOwner, _peerOwnershipSupported, _presenceAdvertised;
        private bool _presenceDirty, _sendingPresence, _stopping, _parkingFailed, _localClaimActive;
        private int _lastPresenceSent, _lastOwnershipReceived, _localClaimAt;
        private readonly Timer _timer;
        // Ordinary desktops use the ordered physical samples as their pacing
        // clock. This UI timer is armed only for unsent motion at the end of a burst.
        private const int MovePeriodMs = 6;
        private static readonly long MovePeriod = (Stopwatch.Frequency * MovePeriodMs + 999) / 1000;
        private readonly Timer _motionTail;
        private long _lastMoveSent;
        private readonly Queue<long> _pingTimes;
        private long _latencyAt;
        private int _latencyMs = -1;
        private bool _latencyUnpaired;
        private bool _edgeCheckPosted;
        private int _edgeGeneration;
        private readonly ClipboardWindow _clipboardWindow;
        private readonly HookProc _keyboardProc, _mouseProc;
        private readonly HashSet<int> _physicalKeys = new HashSet<int>();
        private readonly Dictionary<int, int> _physicalKeyIds = new Dictionary<int, int>();
        private readonly Dictionary<int, KeyState> _injectedKeys = new Dictionary<int, KeyState>();
        private readonly HashSet<int> _injectedButtons = new HashSet<int>();
        private readonly HashSet<int> _cancelledButtons = new HashSet<int>();
        private IntPtr _keyboardHook, _mouseHook;
        private bool _clipboardEnabled, _keyboardMouseEnabled, _peerReady, _disposed;
        private bool _listenerInstalled, _pending, _pendingAnchor, _outgoing, _incoming, _applyingClipboard;
        private bool _swallowEscape, _swallowLockL, _lockTogetherEnabled;
        private int _peerEdge = EdgeRight;
        private Guid _session;
        private Point _anchor, _restorePoint;
        private int _lastContact, _lastPing, _cooldownStarted, _lastTimerTick;
        private bool _edgeArmed, _cooldown;
        private int _moveX, _moveY;
        private int _incomingReturnEdge;
        private bool _incomingButtonCooldown;
        private int _incomingButtonAt;
        private uint _lastClipboardSequence;
        private bool _clipboardPending;
        private int _clipboardRetries;
        private byte[] _lastClipboardDigest, _pendingIncomingClipboard;
        private uint _incomingBaselineSequence;
        private readonly UTF8Encoding _utf8 = new UTF8Encoding(false, true);

        public event Action<string> Status;
        // Handlers must only enqueue the lock request; never perform blocking work
        // or invoke LockWorkStation from a SYSTEM worker/hook callback.
        public event Action LockTogetherRequested;

        public InputBridge(Control ui, Action<byte[]> send) : this(ui, send, null, false, null, null) { }

        // A fixed Winlogon worker supplies its own fresh desktop/session guard.
        // This instance can never be rearmed after authorization is lost.
        internal InputBridge(Control ui, Action<byte[]> send, Func<bool> authorizeInput)
            : this(ui, send, null, false, null, RequireAuthorization(authorizeInput)) { }
        private static Func<bool> RequireAuthorization(Func<bool> guard) { if (guard == null) throw new ArgumentNullException("authorizeInput"); return guard; }
        internal bool AuthorizationRevoked { get { return _authorizationRevoked; } }
        internal bool CaptureHooksActive { get { return HooksActive; } }
        internal bool CrossingActive { get { return _pending || _outgoing || _incoming; } }
        internal string LatencyLabel
        {
            get
            {
                if (_latencyMs < 0 || !_peerReady || _disposed) return "";
                long age = Stopwatch.GetTimestamp() - _latencyAt;
                if (age < 0 || age >= Stopwatch.Frequency * (_outgoing ? TimeoutMs / 1000 : 30)) return "";
                return (_outgoing ? "往返 " : "上次往返 ") + _latencyMs + " ms";
            }
        }
        internal string LatencyStatus
        {
            get
            {
                string sample = LatencyLabel;
                return "键鼠心跳=" + (sample.Length > 0 ? sample + "（含网络、排队和两端处理）" :
                    _latencyUnpaired ? "回复超时，等待下次跨屏" : _outgoing ? "等待有效回复" : "暂无样本（从本机跨屏后测量）");
            }
        }
        internal string LastHandoffExit { get { return _lastHandoffExit; } }
        internal bool HasHandoffHistory { get { return _handoffTrace.Count != 0; } }
        internal string DiagnosticSummary
        {
            get
            {
                return "HooksActive=" + HooksActive + " Pending=" + _pending + " Outgoing=" + _outgoing +
                    " Incoming=" + _incoming + " WarpObserved=" + _anchorReady + " WarpCommitted=" + _anchorCommitted +
                    " ParkingFailed=" + _parkingFailed + " InjectedMarker=" + _markerObservation +
                    "\r\nLastHandoffExit=" + _lastHandoffExit + "\r\nHandoffTrace=" + String.Join("\r\n", _handoffTrace.ToArray());
            }
        }

        // Workspace tests supply a fake parking surface; this overload never installs
        // hooks, reads physical state, moves the real cursor or injects input.
        internal InputBridge(Control ui, Action<byte[]> send, ICursorParking parking) : this(ui, send, parking, true, delegate { return 96; }, null) { }
        internal InputBridge(Control ui, Action<byte[]> send, ICursorParking parking, Func<int> readDpi) : this(ui, send, parking, true, readDpi, null) { }
        internal InputBridge(Control ui, Action<byte[]> send, ICursorParking parking, Func<int> readDpi, Func<bool> authorizeInput)
            : this(ui, send, parking, true, readDpi, authorizeInput) { }

        private InputBridge(Control ui, Action<byte[]> send, ICursorParking parking, bool testMode, Func<int> readDpi, Func<bool> authorizeInput)
        {
            if (ui == null) throw new ArgumentNullException("ui");
            if (send == null) throw new ArgumentNullException("send");
            if (ui.InvokeRequired) throw new InvalidOperationException("Create InputBridge on the UI thread.");
            if (testMode && parking == null) throw new ArgumentNullException("parking");
            _ui = ui; _send = send; _testMode = testMode;
            _readDpi = readDpi ?? ReadWindowDpi;
            _clipboardAllowed = authorizeInput == null;
            _authorizeInput = authorizeInput ?? delegate { return true; };
            _parking = parking ?? new CursorParking(ui);
            IntPtr handle = _ui.Handle;
            _clipboardWindow = new ClipboardWindow(this);
            _keyboardProc = KeyboardHook; _mouseProc = MouseHook;
            _lastTimerTick = Environment.TickCount;
            _timer = new Timer(); _timer.Interval = 20; _timer.Tick += Tick; _timer.Start();
            if (authorizeInput == null)
            {
                _pingTimes = new Queue<long>(6);
                _motionTail = new Timer { Interval = MovePeriodMs };
                _motionTail.Tick += MotionTailTick;
            }
            _ui.HandleCreated += HandleCreated;
            _ui.HandleDestroyed += HandleDestroyed;
            _ui.Disposed += UiDisposed;
        }

        public bool ClipboardEnabled
        {
            get { return _clipboardEnabled; }
            set { if (value && !_clipboardAllowed) throw new InvalidOperationException("Guarded input does not support clipboard sharing."); RunUi(delegate { if (_clipboardEnabled == value) return; _clipboardEnabled = value; UpdateListeners(); }); }
        }
        public bool LockTogetherEnabled
        {
            get { return _lockTogetherEnabled; }
            set { RunUi(delegate { _lockTogetherEnabled = value; }); }
        }

        public double MouseSpeedMultiplier
        {
            get { return _mouseSpeedMultiplier; }
            set
            {
                double multiplier = Double.IsNaN(value) ? 1.0 : Math.Max(0.25, Math.Min(3.0, value));
                RunUi(delegate { if (_mouseSpeedMultiplier != multiplier) { _mouseSpeedMultiplier = multiplier; _pointerMotion.Reset(); } });
            }
        }
        public bool KeyboardMouseEnabled
        {
            get { return _keyboardMouseEnabled; }
            set { RunUi(delegate { if (_keyboardMouseEnabled == value) return; _keyboardMouseEnabled = value; if (!value) StopFor(InputExitReason.SharingDisabled, true, null); else ResetOwnership(); UpdateListeners(); }); }
        }
        public bool PeerReady
        {
            get { return _peerReady; }
            set { RunUi(delegate { if (_peerReady == value) return; _peerReady = value; if (!value) { StopFor(InputExitReason.ConnectionLost, false, "连接断开，键鼠已恢复本机"); _peerOwnershipSupported = false; _presenceAdvertised = false; } else ResetOwnership(); UpdateListeners(); }); }
        }
        public string PeerSide
        {
            get { return EdgeNames[_peerEdge]; }
            set
            {
                int edge = Array.IndexOf(EdgeNames, value);
                if (edge < 0) throw new ArgumentException("PeerSide must be left, right, top or bottom.");
                RunUi(delegate { if (_peerEdge != edge) { StopFor(InputExitReason.PeerSideChanged, true, null); _peerEdge = edge; ResetOwnership(); } });
            }
        }

        public void ReleaseControl() { ReleaseControl(InputExitReason.ManualRelease); }
        internal void ReleaseControl(InputExitReason reason)
        {
            if (!Enum.IsDefined(typeof(InputExitReason), reason)) throw new ArgumentOutOfRangeException("reason");
            RunUi(delegate { StopFor(reason, true, "键鼠已恢复本机"); SendPresence(); });
        }

        // Fixed enums and booleans only. No coordinates, key/button values,
        // clipboard data, identifiers or protocol payloads are retained here.
        private void BeginHandoffTrace(HandoffEvent kind)
        {
            _handoffAttempt++; _handoffStarted = Environment.TickCount; _markerObservation = MarkerObservation.None;
            TraceHandoff(kind);
        }
        private string HandoffSnapshot()
        {
            int elapsed = _handoffAttempt == 0 ? 0 : Math.Max(0, Elapsed(Environment.TickCount, _handoffStarted));
            string phase = _pending ? "Pending" : _outgoing ? "Outgoing" : _incoming ? "Incoming" : "Idle";
            return "attempt=" + _handoffAttempt.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                " ms=" + elapsed.ToString(System.Globalization.CultureInfo.InvariantCulture) + " phase=" + phase +
                " WarpObserved=" + _anchorReady + " WarpCommitted=" + _anchorCommitted + " InjectedMarker=" + _markerObservation;
        }
        private void TraceHandoff(HandoffEvent kind) { TraceHandoff(kind, null); }
        private void TraceHandoff(HandoffEvent kind, InputExitReason? reason)
        {
            string line = kind + (reason.HasValue ? ":" + reason.Value : "") + " " + HandoffSnapshot();
            _handoffTrace.Enqueue(line); while (_handoffTrace.Count > 16) _handoffTrace.Dequeue();
        }
        private void ObserveInjectedMarker(UIntPtr marker)
        {
            if ((!_pending && !_outgoing) || _anchorWarpTag == UIntPtr.Zero) return;
            ulong value = marker.ToUInt64(), expected = _anchorWarpTag.ToUInt64();
            MarkerObservation observed = value == expected ? MarkerObservation.Exact :
                unchecked((uint)value) == unchecked((uint)expected) ? MarkerObservation.Low32Match : MarkerObservation.Other;
            if (observed <= _markerObservation) return;
            _markerObservation = observed;
            TraceHandoff(observed == MarkerObservation.Exact ? HandoffEvent.MarkerExact :
                observed == MarkerObservation.Low32Match ? HandoffEvent.MarkerLow32Match : HandoffEvent.MarkerOther);
        }

        public void Receive(byte[] message)
        {
            if (message == null || message.Length == 0 || message.Length > MaxClipboardBytes + 1) return;
            byte[] owned = (byte[])message.Clone();
            RunUi(delegate
            {
                if (!_peerReady || _disposed) return;
                if (owned[0] == WireInput)
                {
                    if (_keyboardMouseEnabled && HooksActive && InputAuthorized()) HandleInput(owned);
                    else RejectInactiveBegin(owned);
                    return;
                }
                if (!_clipboardEnabled || (owned[0] != WireText && owned[0] != WirePng)) return;
                _pendingIncomingClipboard = owned;
                _incomingBaselineSequence = Native.GetClipboardSequenceNumber();
                _clipboardRetries = 0;
                ApplyIncomingClipboard();
            });
        }

        private void UpdateListeners()
        {
            bool clipboardWanted = !_disposed && _peerReady && _clipboardEnabled && _ui.IsHandleCreated;
            if (clipboardWanted && !_listenerInstalled)
            {
                _lastClipboardSequence = Native.GetClipboardSequenceNumber();
                _clipboardPending = false; _pendingIncomingClipboard = null; _lastClipboardDigest = null;
                _clipboardWindow.AssignHandle(_ui.Handle);
                if (Native.AddClipboardFormatListener(_ui.Handle)) _listenerInstalled = true;
                else { _clipboardWindow.ReleaseHandle(); Notify("无法启用剪贴板监听，请检查系统策略"); }
            }
            else if (!clipboardWanted && _listenerInstalled) RemoveClipboardListener();
            if (!clipboardWanted)
            {
                _clipboardPending = false; _pendingIncomingClipboard = null; _lastClipboardDigest = null;
            }
            bool hooksWanted = !_disposed && !_authorizationRevoked && _peerReady && _keyboardMouseEnabled && _ui.IsHandleCreated;
            if (hooksWanted && !InputAuthorized()) hooksWanted = false;
            if (_testMode)
            {
                _testHooksActive = hooksWanted;
                if (!hooksWanted) { StopFor(InputExitReason.HooksDisabled, false, null); RemoveHooks(); _peerOwnershipSupported = false; _presenceAdvertised = false; }
                return;
            }
            if (hooksWanted && _keyboardHook == IntPtr.Zero && _mouseHook == IntPtr.Zero)
            {
                IntPtr module = Native.GetModuleHandle(null);
                if (!InputAuthorized()) return;
                _keyboardHook = Native.SetWindowsHookEx(13, _keyboardProc, module, 0);
                if (!InputAuthorized()) return;
                _mouseHook = Native.SetWindowsHookEx(14, _mouseProc, module, 0);
                if (_keyboardHook == IntPtr.Zero || _mouseHook == IntPtr.Zero)
                {
                    StopFor(InputExitReason.HookInstallFailed, false, null); RemoveHooks(); Notify("无法启用键鼠共享；公司策略可能限制输入钩子");
                }
                _physicalKeys.Clear(); _physicalKeyIds.Clear(); _edgeArmed = false;
            }
            else if (!hooksWanted) { StopFor(InputExitReason.HooksDisabled, false, null); RemoveHooks(); _peerOwnershipSupported = false; _presenceAdvertised = false; }
        }

        private void RemoveClipboardListener()
        {
            if (_clipboardWindow.Handle != IntPtr.Zero)
            {
                if (_listenerInstalled) Native.RemoveClipboardFormatListener(_clipboardWindow.Handle);
                _clipboardWindow.ReleaseHandle();
            }
            _listenerInstalled = false;
        }
        private void RemoveHooks()
        {
            CancelFastPath();
            _testHooksActive = false;
            if (_keyboardHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_keyboardHook);
            if (_mouseHook != IntPtr.Zero) Native.UnhookWindowsHookEx(_mouseHook);
            _keyboardHook = IntPtr.Zero; _mouseHook = IntPtr.Zero; _physicalKeys.Clear(); _physicalKeyIds.Clear(); _edgeArmed = false;
            _cancelledButtons.Clear(); _swallowEscape = false; _swallowLockL = false;
        }

        private void ClipboardUpdated()
        {
            if (_applyingClipboard || !_listenerInstalled || !_clipboardEnabled || !_peerReady) return;
            uint current = Native.GetClipboardSequenceNumber();
            if (current == _lastClipboardSequence) return;
            // A new local copy supersedes an incoming write that was waiting for a busy clipboard.
            if (_pendingIncomingClipboard != null && current != _incomingBaselineSequence) _pendingIncomingClipboard = null;
            _clipboardPending = true; _clipboardRetries = 0;
        }

        private void SendClipboard()
        {
            if (!_clipboardPending || !_peerReady || !_clipboardEnabled) return;
            uint seq = Native.GetClipboardSequenceNumber();
            if (seq == _lastClipboardSequence) { _clipboardPending = false; return; }
            try
            {
                if (ClipboardIsPrivate())
                {
                    _lastClipboardSequence = seq; _clipboardPending = false;
                    Notify("此剪贴板被应用标记为私密，未同步");
                    return;
                }
                byte[] payload = null;
                if (Clipboard.ContainsText(TextDataFormat.UnicodeText))
                {
                    string text = Clipboard.GetText(TextDataFormat.UnicodeText);
                    int length = _utf8.GetByteCount(text);
                    if (length > MaxClipboardBytes) { Notify("剪贴板文字超过 512 KiB，请作为文件传送"); }
                    else if (text.IndexOf('\0') < 0)
                    {
                        payload = new byte[length + 1]; payload[0] = WireText;
                        _utf8.GetBytes(text, 0, text.Length, payload, 1);
                    }
                }
                else if (Clipboard.ContainsImage())
                {
                    using (Image image = Clipboard.GetImage())
                    {
                        if (image != null && image.Width <= 8192 && image.Height <= 8192 && (long)image.Width * image.Height <= 16000000)
                        {
                            using (MemoryStream stream = new MemoryStream())
                            {
                                stream.WriteByte(WirePng); image.Save(stream, ImageFormat.Png);
                                if (stream.Length <= MaxClipboardBytes + 1) payload = stream.ToArray();
                                else Notify("剪贴板图片超过 512 KiB，请拖入传送门发送");
                            }
                        }
                    }
                }
                // If another process changed it while reading, retry the newer value instead.
                if (seq != Native.GetClipboardSequenceNumber()) { _clipboardRetries = 0; return; }
                _lastClipboardSequence = seq; _clipboardPending = false;
                if (payload == null) return;
                byte[] digest = Hash(payload);
                if (Equal(digest, _lastClipboardDigest)) return;
                _lastClipboardDigest = digest;
                SafeSend(payload);
            }
            catch (ExternalException) { ClipboardRetry("剪贴板忙，未同步此次内容"); }
            catch (Exception) { _clipboardPending = false; Notify("此次剪贴板内容无法同步"); }
        }

        private void ApplyIncomingClipboard()
        {
            byte[] data = _pendingIncomingClipboard;
            if (data == null || !_clipboardEnabled || !_peerReady) return;
            if (Native.GetClipboardSequenceNumber() != _incomingBaselineSequence)
            { _pendingIncomingClipboard = null; return; }
            try
            {
                byte[] digest = Hash(data);
                if (Equal(digest, _lastClipboardDigest)) { _pendingIncomingClipboard = null; return; }
                _applyingClipboard = true;
                if (data[0] == WireText)
                {
                    string text = _utf8.GetString(data, 1, data.Length - 1);
                    if (text.IndexOf('\0') >= 0) throw new InvalidDataException();
                    // Empty text uses a DataObject: Clipboard.SetText rejects empty strings.
                    DataObject content = new DataObject(); content.SetText(text, TextDataFormat.UnicodeText);
                    MarkReceivedClipboardPrivate(content);
                    Clipboard.SetDataObject(content, true, 0, 0);
                }
                else
                {
                    ValidatePng(data);
                    using (MemoryStream stream = new MemoryStream(data, 1, data.Length - 1, false))
                    using (Image image = Image.FromStream(stream, true, true))
                    using (Bitmap bitmap = new Bitmap(image))
                    {
                        DataObject content = new DataObject(); content.SetImage(bitmap);
                        MarkReceivedClipboardPrivate(content);
                        Clipboard.SetDataObject(content, true, 0, 0);
                    }
                }
                _lastClipboardSequence = Native.GetClipboardSequenceNumber();
                _lastClipboardDigest = digest; _pendingIncomingClipboard = null; _clipboardPending = false;
            }
            catch (ExternalException)
            {
                if (++_clipboardRetries >= 12) { _pendingIncomingClipboard = null; Notify("剪贴板忙，未写入对方内容"); }
            }
            catch (Exception) { _pendingIncomingClipboard = null; Notify("收到的剪贴板格式无法读取"); }
            finally { _applyingClipboard = false; }
        }
        private void ClipboardRetry(string message)
        {
            if (++_clipboardRetries >= 12) { _clipboardPending = false; Notify(message); }
        }
        private bool ClipboardIsPrivate()
        {
            // Honor the privacy markers used by Windows and password managers. This
            // cannot identify passwords that their source application leaves unmarked.
            foreach (string name in new string[] { "ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore" })
            {
                uint format = Native.RegisterClipboardFormat(name);
                if (format != 0 && Native.IsClipboardFormatAvailable(format)) return true;
            }
            foreach (string name in new string[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            {
                uint format = Native.RegisterClipboardFormat(name);
                if (format == 0 || !Native.IsClipboardFormatAvailable(format)) continue;
                if (!Native.OpenClipboard(_ui.Handle)) throw new ExternalException("Clipboard busy");
                try
                {
                    IntPtr handle = Native.GetClipboardData(format);
                    if (handle == IntPtr.Zero || Native.GlobalSize(handle).ToUInt64() < 4) return true;
                    IntPtr pointer = Native.GlobalLock(handle);
                    if (pointer == IntPtr.Zero) return true;
                    try { if (Marshal.ReadInt32(pointer) == 0) return true; }
                    finally { Native.GlobalUnlock(handle); }
                }
                finally { Native.CloseClipboard(); }
            }
            return false;
        }
        private static void MarkReceivedClipboardPrivate(DataObject content)
        {
            // Prevent received contents from being picked up by Windows cloud clipboard
            // or other well-behaved clipboard-history monitors as a side effect.
            content.SetData("ExcludeClipboardContentFromMonitorProcessing", false, new MemoryStream(new byte[] { 0, 0, 0, 0 }));
            content.SetData("CanIncludeInClipboardHistory", false, new MemoryStream(new byte[] { 0, 0, 0, 0 }));
            content.SetData("CanUploadToCloudClipboard", false, new MemoryStream(new byte[] { 0, 0, 0, 0 }));
        }
        private static void ValidatePng(byte[] bytes)
        {
            byte[] magic = new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 };
            if (bytes.Length < 34) throw new InvalidDataException();
            for (int i = 0; i < 8; ++i) if (bytes[1 + i] != magic[i]) throw new InvalidDataException();
            if (bytes[13] != 'I' || bytes[14] != 'H' || bytes[15] != 'D' || bytes[16] != 'R') throw new InvalidDataException();
            uint width = ReadBig(bytes, 17), height = ReadBig(bytes, 21);
            if (width == 0 || height == 0 || width > 8192 || height > 8192 || (ulong)width * height > 16000000) throw new InvalidDataException();
        }
        private static uint ReadBig(byte[] b, int i) { return ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3]; }

        private void Tick(object sender, EventArgs args)
        {
            if (_disposed) return;
            if (_keyboardMouseEnabled && !InputAuthorized()) return;
            int now = Environment.TickCount;
            int gap = Elapsed(now, _lastTimerTick); _lastTimerTick = now;
            if (gap >= 1000 && _peerReady && _keyboardMouseEnabled)
            {
                // Windows can silently remove a low-level hook after a slow callback.
                // A stalled UI invalidates both capture and ownership assumptions.
                StopFor(InputExitReason.UiStall, true, "界面暂时停顿，已恢复本机键鼠");
                RemoveHooks(); ResetOwnership(); UpdateListeners(); return;
            }
            if (_pendingIncomingClipboard != null) ApplyIncomingClipboard();
            else if (_clipboardPending) SendClipboard();
            now = Environment.TickCount;
            OwnershipTick(now);
            if (_cooldown && Elapsed(now, _cooldownStarted) >= 500) _cooldown = false;
            if ((_pending || _outgoing || _incoming) && Elapsed(now, _lastContact) > TimeoutMs)
            { StopFor(InputExitReason.PeerTimeout, true, "对方暂时无响应，键鼠已恢复本机"); return; }
            if ((_pending || _outgoing) && !_anchorCommitted && Elapsed(now, _anchorWarpStarted) >= 500)
            { StopFor(InputExitReason.WarpTimeout, true, "鼠标定位未完成，已恢复本机控制"); return; }
            if (_outgoing)
            {
                if (_motionTail == null) FlushMove(); else FlushPacedMove();
                if (Elapsed(now, _lastPing) >= 400) { _lastPing = now; SendHeartbeat(); }
            }
            TryBeginArmedEdge(false);
        }
        // Existing Ping/Pong frames contain only the session id. Both directions
        // are ordered. Never match a late reply to a newer ping by dropping the
        // oldest timestamp: if pairing becomes ambiguous wait for the next session.
        private void ResetLatency(bool forget)
        {
            if (_pingTimes == null) return;
            _pingTimes.Clear(); _latencyUnpaired = false;
            if (forget) _latencyMs = -1;
        }
        private bool TimingValid(long now)
        {
            if (_pingTimes == null || _latencyUnpaired) return false;
            if (_pingTimes.Count > 0 && now - _pingTimes.Peek() >= Stopwatch.Frequency * TimeoutMs / 1000)
            {
                ResetLatency(true); _latencyUnpaired = true;
                return false;
            }
            return true;
        }
        private void SendHeartbeat()
        {
            if (_session == Guid.Empty) return;
            if (_pingTimes != null)
            {
                long now = Stopwatch.GetTimestamp();
                if (TimingValid(now))
                {
                    // Record before handing off, allowing even a synchronous reply.
                    if (_pingTimes.Count < 6) _pingTimes.Enqueue(now);
                    else { ResetLatency(true); _latencyUnpaired = true; }
                }
            }
            if (!SendForSession(Ping, _session, null)) ResetLatency(true);
        }
        private void ObservePong()
        {
            if (_pingTimes == null || _pingTimes.Count == 0) return;
            long now = Stopwatch.GetTimestamp();
            if (!TimingValid(now)) return;
            _latencyMs = (int)Math.Round((now - _pingTimes.Dequeue()) * 1000d / Stopwatch.Frequency);
            _latencyAt = now;
        }
        private void TryBeginArmedEdge(bool posted)
        {
            if (_disposed || !_edgeArmed || _pending || _outgoing || _incoming || _cooldown ||
                !_peerReady || !_keyboardMouseEnabled || !HooksActive) return;
            if (posted && Elapsed(Environment.TickCount, _lastTimerTick) >= 1000) return;
            Point point = CurrentPosition;
            if (MouseButtonsDown()) { _edgeArmed = false; return; }
            // An immediately posted message may beat the OS cursor commit.
            // Keep the ordinary watchdog fallback until another sample cancels it.
            if (!AtEdge(point)) { if (!posted) _edgeArmed = false; return; }
            StartOutgoing(point);
        }
        private void PostEdgeCheck()
        {
            if (_motionTail == null || _edgeCheckPosted || _disposed || _parkingFailed || !_ui.IsHandleCreated) return;
            int generation = _edgeGeneration;
            _edgeCheckPosted = true;
            try
            {
                _ui.BeginInvoke((Action)delegate {
                    if (generation != _edgeGeneration) return;
                    _edgeCheckPosted = false;
                    try { TryBeginArmedEdge(true); }
                    catch { StopFor(InputExitReason.MouseHookError, true, "键鼠共享已安全停止"); }
                });
            }
            catch (InvalidOperationException) { _edgeCheckPosted = false; }
        }
        private void CancelFastPath()
        {
            _edgeGeneration = unchecked(_edgeGeneration + 1); _edgeCheckPosted = false;
            _lastMoveSent = 0;
            if (_motionTail != null) _motionTail.Stop();
        }
        private static int Elapsed(int now, int before) { return unchecked(now - before); }

        private bool HooksActive { get { return _testMode ? _testHooksActive : _keyboardHook != IntPtr.Zero && _mouseHook != IntPtr.Zero; } }
        private int ReadWindowDpi()
        {
            try { using (Graphics graphics = Graphics.FromHwnd(_ui.Handle)) return (int)Math.Round(graphics.DpiX); }
            catch { return 96; }
        }
        private int CurrentDpi()
        {
            try { int dpi = _readDpi(); return dpi >= 48 && dpi <= 768 ? dpi : 96; }
            catch { return 96; }
        }
        private bool OwnershipAvailable { get { return !_disposed && !_authorizationRevoked && _peerReady && _keyboardMouseEnabled && HooksActive; } }
        private Point CurrentPosition { get { return _testMode ? _testPosition : Cursor.Position; } }
        private Rectangle DesktopBounds { get { return _testMode ? _testDesktopBounds : SystemInformation.VirtualScreen; } }
        private void PositionCursor(Point point)
        { if (!InputAuthorized()) return; if (_testMode) _testPosition = point; else Native.SetCursorPos(point.X, point.Y); }
        private bool InputAuthorized()
        {
            if (_authorizationRevoked) return false;
            bool allowed; try { allowed = _authorizeInput(); } catch { allowed = false; }
            if (allowed) return true;
            _authorizationRevoked = true;
            // Mark first: Stop's key-up/position cleanup calls the same gate and
            // must never inject on Default/UAC after the desktop lease is revoked.
            StopFor(InputExitReason.AuthorizationRevoked, true, "锁屏输入授权已结束，共享已停止");
            RemoveHooks(); _parking.Restore();
            return false;
        }
        private bool OwnershipLeaseAlive(int now)
        { return OwnershipAvailable && _presenceAdvertised && _peerOwnershipSupported && Elapsed(now, _lastOwnershipReceived) <= TimeoutMs; }
        private bool DefaultOwner { get { return _peerEdge == EdgeRight || _peerEdge == EdgeBottom; } }
        private void ResetOwnership()
        {
            _parking.Restore(); _parkingFailed = false;
            _localOwner = DefaultOwner; _peerOwner = false;
            _peerOwnershipSupported = false; _presenceAdvertised = false; _localClaimActive = false;
            _presenceDirty = true; _lastPresenceSent = unchecked(Environment.TickCount - 400);
        }
        private void OwnershipTick(int now)
        {
            if (!OwnershipAvailable) { _parking.Restore(); return; }
            if (_localClaimActive && Elapsed(now, _localClaimAt) >= 800) _localClaimActive = false;
            if (_peerOwnershipSupported && Elapsed(now, _lastOwnershipReceived) > TimeoutMs)
            {
                _peerOwnershipSupported = false; _localOwner = true; _presenceDirty = true;
                _localClaimActive = true; _localClaimAt = now; _parking.Restore();
            }
            if (_presenceDirty || Elapsed(now, _lastPresenceSent) >= 400) SendPresence();
            ApplyOwnershipCursor(now);
        }
        private void SendPresence()
        {
            if (!OwnershipAvailable || _sendingPresence || _stopping) return;
            _sendingPresence = true; _presenceDirty = false; _lastPresenceSent = Environment.TickCount;
            // Mark before sending so an immediate in-process peer response cannot recurse.
            _presenceAdvertised = true;
            bool owner = _incoming || (!_outgoing && _localOwner);
            try
            {
                if (!SendForSession(Presence, Guid.Empty, delegate(BinaryWriter writer) { writer.Write((byte)1); writer.Write(owner); }))
                { _presenceAdvertised = false; _presenceDirty = false; }
            }
            finally { _sendingPresence = false; }
        }
        private void ReceivePresence(bool peerOwner, int now)
        {
            _peerOwnershipSupported = true; _peerOwner = peerOwner; _lastOwnershipReceived = now;
            if (!_presenceAdvertised) SendPresence();
            if (!_pending && !_outgoing && !_incoming)
            {
                bool recentlyLocal = _localClaimActive && Elapsed(now, _localClaimAt) < 800;
                if (!recentlyLocal)
                {
                    bool owner = _localOwner;
                    if (peerOwner) owner = false;
                    else if (!owner && DefaultOwner) owner = true;
                    if (_localOwner != owner) { _localOwner = owner; _presenceDirty = true; }
                }
            }
            ApplyOwnershipCursor(now);
        }
        private void ApplyOwnershipCursor(int now)
        {
            if (!InputAuthorized()) { _parking.Restore(); return; }
            // The marked hook is delivered before its cursor update is committed.
            // Confirm that one transition later on the UI thread. Once committed,
            // do not compare asynchronous cursor queries with physical hook samples.
            if ((_pending || _outgoing) && _anchorReady && !_anchorCommitted && CurrentPosition == _anchor)
            { _anchorCommitted = true; TraceHandoff(HandoffEvent.WarpCommitted); }
            bool hide = OwnershipAvailable && !_parkingFailed && !_incoming &&
                (((_outgoing || _pendingAnchor) && _anchorCommitted) || (!_pending && !_outgoing && !_localOwner && OwnershipLeaseAlive(now)));
            if (!hide) { _parking.Restore(); return; }
            Point point = _outgoing || _pendingAnchor ? _anchor : CurrentPosition;
            // A low-level hook sees our warp before Windows commits Cursor.Position.
            // Parking must wait for a later UI tick, never run from that hook callback.
            if ((_outgoing || _pendingAnchor) && CurrentPosition != point) return;
            if (_parking.IsParked && point == _parkingPoint) return;
            if (!InputAuthorized()) return;
            if (_parking.Park(point)) _parkingPoint = point;
            else { _parkingFailed = true; StopFor(InputExitReason.ParkingFailed, true, "无法隐藏闲置指针，已恢复本机控制"); }
        }
        private void LocalPhysicalActivity(int now, string takeoverMessage)
        {
            if (_outgoing || _pending) return; // Source hardware continues controlling the peer.
            bool announce = !_localOwner || _parking.IsParked || _incoming;
            if (_incoming) StopFor(InputExitReason.LocalPhysicalTakeover, true, takeoverMessage, false);
            _localOwner = true; _localClaimActive = true; _localClaimAt = now;
            _parking.Restore();
            if (announce) { _presenceDirty = true; SendPresence(); }
        }
        private void ReturnToPeer(int offset)
        {
            bool canStandby = OwnershipLeaseAlive(Environment.TickCount);
            if (!SendForSession(End, _session, delegate(BinaryWriter writer) { writer.Write(offset); })) return;
            StopFor(InputExitReason.ReceiverReturnEdge, false, "键鼠已返回另一台", false);
            if (canStandby && OwnershipAvailable)
            {
                _localOwner = false; _localClaimActive = false; _presenceDirty = true;
                ApplyOwnershipCursor(Environment.TickCount); SendPresence();
            }
        }

        private IntPtr MouseHook(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code < 0) return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
                MouseData data = (MouseData)Marshal.PtrToStructure(lParam, typeof(MouseData));
                int message = wParam.ToInt32();
                bool ownWarp = message == 0x200 && IsAnchorWarpTag(data.extra);
                if (message == 0x200 && (data.flags & 3) != 0) ObserveInjectedMarker(data.extra);
                if (!InputAuthorized()) return ownWarp ? new IntPtr(1) : Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
                if (ownWarp)
                {
                    // The marked event is the ordered boundary between old edge
                    // coordinates and the new capture origin. A cancelled/old warp
                    // must not move the local pointer back to the centre.
                    if (!ObserveAnchorWarp(new Point(data.pt.x, data.pt.y), data.extra)) return new IntPtr(1);
                    return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
                }
                if (!_peerReady || !_keyboardMouseEnabled) return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
                if ((data.flags & 3) != 0) return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
                if (ConsumePendingButton(message, data.mouseData, Environment.TickCount)) return new IntPtr(1);
                LocalPhysicalActivity(Environment.TickCount, "本机鼠标已接管控制");
                NoteLocalButtonActivity(message, Environment.TickCount);
                if (_pending && message == 0x200)
                { CaptureMovement(new Point(data.pt.x, data.pt.y)); return new IntPtr(1); }
                if (ConsumePendingWheel(message)) return new IntPtr(1);
                if (_outgoing)
                {
                    if (message == 0x200)
                    {
                        CaptureMovement(new Point(data.pt.x, data.pt.y));
                    }
                    else if (IsButtonMessage(message))
                    {
                        FlushMove(); SendOp(Button, delegate(BinaryWriter writer) { writer.Write(message); writer.Write(data.mouseData); });
                    }
                    else if (message == 0x20A || message == 0x20E)
                    {
                        FlushMove(); SendOp(Wheel, delegate(BinaryWriter writer) { writer.Write(message); writer.Write((int)(short)(data.mouseData >> 16)); });
                    }
                    return new IntPtr(1);
                }
                if (!_pending && !_cooldown && message == 0x200)
                {
                    if (AtEdge(new Point(data.pt.x, data.pt.y)) && !MouseButtonsDown())
                    { _edgeArmed = true; PostEdgeCheck(); }
                    else _edgeArmed = false;
                }
            }
            catch { StopFor(InputExitReason.MouseHookError, true, "键鼠共享已安全停止"); }
            return Native.CallNextHookEx(_mouseHook, code, wParam, lParam);
        }

        private void CaptureMovement(Point point)
        {
            if (!InputAuthorized()) return;
            // Only the ordered hook/tag stream defines the sample's origin.
            // GetCursorPos is a separate snapshot and can differ while a physical
            // move is in flight. A mismatch here used to cancel valid handoffs.
            _moveX = (int)Math.Max(-100000L, Math.Min(100000L, (long)_moveX + point.X - _anchor.X));
            _moveY = (int)Math.Max(-100000L, Math.Min(100000L, (long)_moveY + point.Y - _anchor.Y));
            // A deliberate move back towards this screen cancels an unaccepted handoff.
            if ((_pending || (_outgoing && !_anchorCommitted)) && OutwardMotion(_peerEdge, _moveX, _moveY) <= -4)
                StopFor(_anchorReady ? InputExitReason.ReverseAfterWarp : InputExitReason.ReverseBeforeWarp, true, null);
            else if (_motionTail != null && _outgoing && _anchorCommitted) FlushPacedMove();
        }

        private void FlushPacedMove()
        {
            if (_disposed || !_outgoing || !_anchorCommitted || !_peerReady || !_keyboardMouseEnabled ||
                !HooksActive || (_moveX == 0 && _moveY == 0)) return;
            int now = Environment.TickCount;
            if (Elapsed(now, _lastTimerTick) >= 1000 || Elapsed(now, _lastContact) > TimeoutMs || !InputAuthorized()) return;
            // Enqueue only. Encryption, socket writes and backpressure run outside
            // the low-level hook, as for button and wheel frames. No busy waits.
            if (_lastMoveSent == 0 || Stopwatch.GetTimestamp() - _lastMoveSent >= MovePeriod) FlushMove();
            else if (!_motionTail.Enabled) _motionTail.Start();
        }
        private void MotionTailTick(object sender, EventArgs args)
        {
            if (_disposed) return;
            FlushPacedMove();
            if (!_outgoing || (_moveX == 0 && _moveY == 0)) _motionTail.Stop();
        }

        private static bool IsAnchorWarpTag(UIntPtr tag)
        {
            ulong value = tag.ToUInt64();
            return value <= UInt32.MaxValue && (value & 0xFFFF0000UL) == 0x50510000UL;
        }
        private bool ObserveAnchorWarp(Point actualPoint, UIntPtr tag)
        {
            if (!InputAuthorized()) return false;
            if (!_peerReady || !_keyboardMouseEnabled || (!_pending && !_outgoing) || tag != _anchorWarpTag || _anchorReady) return false;
            _anchor = actualPoint; _anchorReady = true;
            TraceHandoff(HandoffEvent.WarpObserved);
            // Preserve all genuine motion already captured before the warp marker.
            return true;
        }
        private bool QueueAnchorWarp(Point oldPosition, Point target)
        {
            if (!InputAuthorized()) return false;
            _anchor = oldPosition; _anchorReady = false; _anchorCommitted = false; _anchorWarpStarted = Environment.TickCount;
            uint counter = unchecked((uint)System.Threading.Interlocked.Increment(ref _nextAnchorWarp));
            // Use a complete positive 32-bit value on both process architectures.
            // Some observed hook paths retain only the low 32 bits of extraInfo;
            // exact matching still applies, without accepting a truncated token.
            _anchorWarpTag = new UIntPtr(0x50510000u | (counter & 0xFFFFu));
            TraceHandoff(HandoffEvent.WarpIssued);
            if (_testMode)
            {
                if (_testFailAnchorWarp) return false;
                if (!_testDelayAnchorWarp) { if (!ObserveAnchorWarp(target, _anchorWarpTag)) return false; _testPosition = target; }
                return true;
            }
            Rectangle bounds = DesktopBounds;
            int x = (int)Math.Round((double)(target.X - bounds.Left) * 65535 / Math.Max(1, bounds.Width - 1));
            int y = (int)Math.Round((double)(target.Y - bounds.Top) * 65535 / Math.Max(1, bounds.Height - 1));
            Input input = MouseInput(0xC001, 0, x, y); input.union.mouse.extra = _anchorWarpTag;
            return Inject(input);
        }

        private bool ConsumePendingButton(int message, uint data, int now)
        {
            int id; bool down;
            if (!DecodeButton(message, data, out id, out down)) return false;
            if (_cancelledButtons.Contains(id))
            {
                if (!down) _cancelledButtons.Remove(id);
                _cooldown = true; _cooldownStarted = now; return true;
            }
            if ((!_pending && !(_outgoing && !_anchorCommitted)) || !down) return false;
            // The hook event's position belongs to the temporary anchor. Swallow the
            // cancelling click as a complete pair; never replay it over another window.
            _cancelledButtons.Add(id); StopFor(InputExitReason.PendingButton, true, null);
            _cooldown = true; _cooldownStarted = now; return true;
        }
        private bool ConsumePendingWheel(int message)
        {
            if ((!_pending && !(_outgoing && !_anchorCommitted)) || (message != 0x20A && message != 0x20E)) return false;
            StopFor(InputExitReason.PendingWheel, true, null); return true;
        }
        private static bool DecodeButton(int message, uint data, out int id, out bool down)
        {
            id = 0; down = false;
            switch (message)
            {
                case 0x201: id = 1; down = true; return true;
                case 0x202: id = 1; return true;
                case 0x204: id = 2; down = true; return true;
                case 0x205: id = 2; return true;
                case 0x207: id = 3; down = true; return true;
                case 0x208: id = 3; return true;
                case 0x20B: case 0x20C:
                    uint button = data >> 16; if (button != 1 && button != 2) return false;
                    id = (int)button + 3; down = message == 0x20B; return true;
                default: return false;
            }
        }

        private void NoteLocalButtonActivity(int message, int now)
        {
            if (_outgoing || !IsButtonMessage(message)) return;
            _edgeArmed = false;
            // Keep clicks, double-clicks and Explorer OLE drops local. Restart the
            // 500 ms grace period on both press and release, including a long drag.
            if (_pending) StopFor(InputExitReason.PendingButton, true, null);
            _cooldown = true; _cooldownStarted = now;
        }

        private IntPtr KeyboardHook(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code < 0 || !_peerReady || !_keyboardMouseEnabled || !InputAuthorized()) return Native.CallNextHookEx(_keyboardHook, code, wParam, lParam);
                KeyboardData key = (KeyboardData)Marshal.PtrToStructure(lParam, typeof(KeyboardData));
                if ((key.flags & 0x12) != 0) return Native.CallNextHookEx(_keyboardHook, code, wParam, lParam);
                int message = wParam.ToInt32();
                bool down = message == 0x100 || message == 0x104;
                bool up = message == 0x101 || message == 0x105;
                if (!down && !up) return Native.CallNextHookEx(_keyboardHook, code, wParam, lParam);
                int vk = (int)key.vkCode;
                TrackPhysicalKey(vk, (int)key.scanCode, (key.flags & 1) != 0, down);
                if (vk == 0x1B && down && IsModifierDown(0x11, 0xA2, 0xA3) && IsModifierDown(0x12, 0xA4, 0xA5))
                { _swallowEscape = true; StopFor(InputExitReason.Emergency, true, "已紧急释放：键鼠恢复本机"); SendPresence(); return new IntPtr(1); }
                if (vk == 0x1B && _swallowEscape) { if (up) _swallowEscape = false; return new IntPtr(1); }
                if (HandleLockTogetherKey(vk, down, up, false, IsWindowsKeyDown())) return new IntPtr(1);
                LocalPhysicalActivity(Environment.TickCount, "本机键盘已接管控制");
                if ((_pending || (_outgoing && !_anchorCommitted)) && down) StopFor(InputExitReason.PendingKeyboard, true, null);
                if (_outgoing)
                {
                    bool extended = (key.flags & 1) != 0;
                    if (_motionTail != null) FlushMove();
                    SendOp(Key, delegate(BinaryWriter writer) { writer.Write(vk); writer.Write((int)key.scanCode); writer.Write(extended); writer.Write(down); });
                    return new IntPtr(1);
                }
            }
            catch { StopFor(InputExitReason.KeyboardHookError, true, "键鼠共享已安全停止"); }
            return Native.CallNextHookEx(_keyboardHook, code, wParam, lParam);
        }
        private void TrackPhysicalKey(int vk, int scan, bool extended, bool down)
        {
            int id = NumericKeyPolicy.KeyId(vk, scan, extended), original;
            if (down)
            {
                if (!_physicalKeyIds.TryGetValue(id, out original))
                { original = vk; _physicalKeyIds[id] = original; }
                _physicalKeys.Add(original);
            }
            else
            {
                if (!_physicalKeyIds.TryGetValue(id, out original)) original = vk;
                _physicalKeyIds.Remove(id);
                // Two physical keys can share a VK (keypad and independent arrows).
                if (!_physicalKeyIds.ContainsValue(original)) _physicalKeys.Remove(original);
            }
        }
        private bool IsModifierDown(int generic, int left, int right)
        { return _physicalKeys.Contains(generic) || _physicalKeys.Contains(left) || _physicalKeys.Contains(right) || (!_testMode && (Native.GetAsyncKeyState(generic) & 0x8000) != 0); }
        private bool IsWindowsKeyDown()
        { return _physicalKeys.Contains(0x5B) || _physicalKeys.Contains(0x5C) || (!_testMode && ((Native.GetAsyncKeyState(0x5B) | Native.GetAsyncKeyState(0x5C)) & 0x8000) != 0); }
        private bool HandleLockTogetherKey(int vk, bool down, bool up, bool injected, bool windowsDown)
        {
            if (injected || vk != 0x4C || !InputAuthorized()) return false;
            if (_swallowLockL) { if (up) _swallowLockL = false; return true; }
            if (!_lockTogetherEnabled || !down || !windowsDown) return false;
            _swallowLockL = true;
            StopFor(InputExitReason.LockTogether, true, "已结束跨屏控制，正在请求同时锁屏");
            if (!_authorizationRevoked)
            { Action handler = LockTogetherRequested; if (handler != null) { try { handler(); } catch { } } }
            return true;
        }

        private void StartOutgoing(Point point)
        {
            if (!InputAuthorized()) return;
            if (!HooksActive || _parkingFailed || AnyOrdinaryKeyDown() || !ShouldBeginEdge(_peerReady, _keyboardMouseEnabled, !_pending && !_outgoing && !_incoming, _cooldown, MouseButtonsDown()))
            { _edgeArmed = false; return; }
            ResetLatency(true);
            _edgeArmed = false; _pending = true; _session = Guid.NewGuid(); _lastContact = Environment.TickCount;
            BeginHandoffTrace(HandoffEvent.SourceStart);
            _pointerMotion.Reset(); _sessionDpiRatio = 1.0;
            Rectangle bounds = DesktopBounds;
            int edge = _peerEdge, along = AlongEdge(edge, point);
            _restorePoint = EdgePosition(edge, bounds, along, restoring: true);
            int offset = NormalizeOffset(edge, bounds, along);
            bool includeDpi = OwnershipLeaseAlive(Environment.TickCount); int dpi = CurrentDpi();
            Rectangle area = _testMode ? bounds : Screen.FromPoint(point).Bounds;
            Point target = new Point(area.Left + area.Width / 2, area.Top + area.Height / 2);
            _moveX = 0; _moveY = 0; _pendingAnchor = true;
            if (!QueueAnchorWarp(point, target)) { StopFor(InputExitReason.AnchorInjectionFailed, true, "无法准备鼠标跨屏，已恢复本机控制"); return; }
            TraceHandoff(HandoffEvent.WarpInjectionAccepted);
            ApplyOwnershipCursor(Environment.TickCount);
            if (!_pending) return;
            if (SendForSession(Begin, _session, delegate(BinaryWriter writer) { writer.Write(edge); writer.Write(offset); if (includeDpi) writer.Write(dpi); }))
                TraceHandoff(HandoffEvent.BeginSent);
        }
        private void FlushMove()
        {
            if (!_outgoing || !_anchorCommitted || (_moveX == 0 && _moveY == 0)) return;
            int x = _moveX, y = _moveY; _moveX = 0; _moveY = 0;
            if (_motionTail != null) _lastMoveSent = Stopwatch.GetTimestamp();
            SendOp(Move, delegate(BinaryWriter writer) { writer.Write(x); writer.Write(y); });
        }

        private void HandleInput(byte[] bytes)
        {
            if (bytes.Length < 18 || bytes.Length > 64) return;
            try
            {
                using (MemoryStream stream = new MemoryStream(bytes, false))
                using (BinaryReader reader = new BinaryReader(stream))
                {
                    reader.ReadByte(); byte op = reader.ReadByte(); Guid session = new Guid(reader.ReadBytes(16));
                    if (op == Presence)
                    {
                        if (session != Guid.Empty || stream.Length - stream.Position != 2) return;
                        byte version = reader.ReadByte(), owner = reader.ReadByte();
                        if (version != 1 || owner > 1) return;
                        ReceivePresence(owner == 1, Environment.TickCount); return;
                    }
                    if (session == Guid.Empty) return;
                    if (op == Begin)
                    {
                        int edge, offset, senderDpi; Guid beginSession;
                        if (!TryDecodeBegin(bytes, out beginSession, out edge, out offset, out senderDpi)) return;
                        bool busy = _pending || _outgoing || _incoming;
                        bool mouseHeld = !busy && MouseButtonsDown();
                        bool keyHeld = !busy && !mouseHeld && AnyPhysicalKeyDown();
                        if (busy || mouseHeld || keyHeld)
                        {
                            TraceHandoff(busy ? HandoffEvent.BeginRejectedBusy : mouseHeld ? HandoffEvent.BeginRejectedMouseHeld : HandoffEvent.BeginRejectedKeyHeld);
                            SendForSession(Reject, session, null); return;
                        }
                        _session = session; _incoming = true; _lastContact = Environment.TickCount; _edgeArmed = false;
                        BeginHandoffTrace(HandoffEvent.BeginReceived);
                        _localOwner = true; _presenceDirty = true; _parking.Restore();
                        _pointerMotion.Reset(); _sessionDpiRatio = senderDpi == 0 ? 1.0 : (double)CurrentDpi() / senderDpi;
                        _incomingReturnEdge = edge ^ 1;
                        _incomingButtonCooldown = false; _incomingButtonAt = 0;
                        Rectangle bounds = DesktopBounds;
                        Point entry = EdgePosition(_incomingReturnEdge, bounds, DenormalizeOffset(_incomingReturnEdge, bounds, offset), restoring: false);
                        if (!InjectPosition(entry.X, entry.Y)) { StopFor(InputExitReason.ReceiverPositionInjectionFailed, true, "当前窗口不允许接收键鼠操作"); return; }
                        if (SendForSession(Accept, session, null) && _incoming && _session == session)
                        { TraceHandoff(HandoffEvent.AcceptSent); Notify("正在接收另一台电脑的键鼠；Ctrl+Alt+Esc 可立即停止"); }
                        return;
                    }
                    if (session != _session || (!_pending && !_outgoing && !_incoming)) return;
                    _lastContact = Environment.TickCount;
                    if (op == Accept && _pending)
                    {
                        if (stream.Position != stream.Length) return;
                        TraceHandoff(HandoffEvent.AcceptReceived);
                        if (AnyOrdinaryKeyDown()) { StopFor(InputExitReason.OrdinaryKeyHeld, true, null); return; }
                        _pending = false; _pendingAnchor = false; _outgoing = true; _lastPing = Environment.TickCount;
                        _localOwner = false; _localClaimActive = false; _presenceDirty = true;
                        ApplyOwnershipCursor(Environment.TickCount);
                        if (!_outgoing || _session != session) return;
                        // Synchronize modifiers held before the edge crossing, without sending ordinary held keys.
                        foreach (int modifier in new int[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
                        {
                            if ((_testMode || (Native.GetAsyncKeyState(modifier) & 0x8000) == 0) && !_physicalKeys.Contains(modifier)) continue;
                            int captured = modifier;
                            _physicalKeys.Add(captured);
                            // A modifier pressed before crossing is down in the local OS.
                            // Its later physical key-up will be forwarded, so release it locally now.
                            Inject(KeyInput(new KeyState { Vk = captured, Scan = 0, Extended = captured == 0xA3 || captured == 0xA5 || captured == 0x5B || captured == 0x5C }, false));
                            SendOp(Key, delegate(BinaryWriter writer) { writer.Write(captured); writer.Write(0); writer.Write(captured == 0xA3 || captured == 0xA5 || captured == 0x5B || captured == 0x5C); writer.Write(true); });
                            if (!_outgoing || _session != session) return;
                        }
                        FlushMove();
                        if (_outgoing && _session == session) Notify("键鼠已切到另一台；Ctrl+Alt+Esc 可立即返回");
                        return;
                    }
                    if (op == Reject)
                    { if (stream.Position == stream.Length) StopFor(InputExitReason.PeerRejected, false, "对方正在使用键鼠，未切换"); return; }
                    if (op == End)
                    {
                        int offset = reader.ReadInt32(); if (stream.Position != stream.Length || offset < -1 || offset > 10000) return;
                        if (offset >= 0)
                        {
                            Rectangle bounds = DesktopBounds;
                            _restorePoint = EdgePosition(_peerEdge, bounds, DenormalizeOffset(_peerEdge, bounds, offset), restoring: true);
                        }
                        StopFor(offset >= 0 ? InputExitReason.PeerEndReturn : InputExitReason.PeerEndCancel, false, "键鼠已恢复本机", offset >= 0); return;
                    }
                    if (op == Ping && _incoming) { if (stream.Position == stream.Length) SendOp(Pong, null); return; }
                    if (op == Pong && _outgoing) { if (stream.Position == stream.Length) ObservePong(); return; }
                    if (!_incoming) return;
                    if (op == Move)
                    {
                        int dx = reader.ReadInt32(), dy = reader.ReadInt32(); if (stream.Position != stream.Length || Math.Abs((long)dx) > 100000 || Math.Abs((long)dy) > 100000) return;
                        Point scaled = _pointerMotion.Scale(dx, dy, _mouseSpeedMultiplier * _sessionDpiRatio);
                        dx = scaled.X; dy = scaled.Y;
                        Point current = CurrentPosition; Rectangle bounds = DesktopBounds;
                        int x = SaturatingAdd(current.X, dx), y = SaturatingAdd(current.Y, dy);
                        Point next = new Point(x, y);
                        if (CanReturnToPeer(Environment.TickCount) && OutwardMotion(_incomingReturnEdge, dx, dy) > 0 &&
                            TouchesEdge(_incomingReturnEdge, bounds, next))
                        {
                            ReturnToPeer(NormalizeOffset(_incomingReturnEdge, bounds, AlongEdge(_incomingReturnEdge, next))); return;
                        }
                        if (!InjectPosition(Clamp(x, bounds.Left, bounds.Right - 1), Clamp(y, bounds.Top, bounds.Bottom - 1))) StopFor(InputExitReason.ReceiverMoveInjectionFailed, true, "当前窗口不允许接收键鼠操作");
                    }
                    else if (op == Button)
                    {
                        int message = reader.ReadInt32(); uint data = reader.ReadUInt32(); if (stream.Position != stream.Length || !IsButtonMessage(message)) return;
                        if (!InjectButton(message, data)) StopFor(InputExitReason.ReceiverButtonInjectionFailed, true, "当前窗口不允许接收鼠标操作");
                        else if (_incoming && _session == session)
                        { _incomingButtonCooldown = true; _incomingButtonAt = Environment.TickCount; }
                    }
                    else if (op == Wheel)
                    {
                        int message = reader.ReadInt32(), delta = reader.ReadInt32(); if (stream.Position != stream.Length || (message != 0x20A && message != 0x20E) || delta < -32768 || delta > 32767) return;
                        Input input = MouseInput(message == 0x20A ? 0x800u : 0x1000u, unchecked((uint)delta), 0, 0);
                        if (!Inject(input)) StopFor(InputExitReason.ReceiverWheelInjectionFailed, true, "当前窗口不允许接收鼠标操作");
                    }
                    else if (op == Key)
                    {
                        int vk = reader.ReadInt32(), scan = reader.ReadInt32(); bool extended = reader.ReadBoolean(), down = reader.ReadBoolean();
                        if (stream.Position != stream.Length || vk < 1 || vk > 255 || scan < 0 || scan > 255) return;
                        int id = NumericKeyPolicy.KeyId(vk, scan, extended);
                        KeyState state;
                        if (!_injectedKeys.TryGetValue(id, out state))
                        {
                            bool shortcutHeld = false;
                            foreach (KeyState held in _injectedKeys.Values)
                                if (NumericKeyPolicy.IsShortcutModifier(held.Vk)) { shortcutHeld = true; break; }
                            state = new KeyState { Vk = vk, Scan = scan, Extended = extended,
                                Unicode = down ? NumericKeyPolicy.NumericCharacter(vk, scan, extended, shortcutHeld) : 0 };
                        }
                        // Latch the first down's native representation through repeats and up,
                        // even if NumLock/Shift changes the source VK for this physical key.
                        if (down) _injectedKeys[id] = state;
                        if (!Inject(KeyInput(state, down))) StopFor(InputExitReason.ReceiverKeyInjectionFailed, true, "当前窗口不允许接收键盘操作；管理员窗口不受支持");
                        else if (!down) _injectedKeys.Remove(id);
                    }
                }
            }
            catch (Exception) { StopFor(InputExitReason.InvalidPacket, true, "收到的键鼠消息无效，共享已停止"); }
        }

        private void Stop(bool notifyPeer, string message) { StopFor(InputExitReason.InternalRelease, notifyPeer, message); }
        private void Stop(bool notifyPeer, string message, bool claimOwner)
        { StopFor(InputExitReason.InternalRelease, notifyPeer, message, claimOwner); }
        private void StopFor(InputExitReason reason, bool notifyPeer, string message, bool claimOwner = true)
        {
            if (_stopping) return;
            _stopping = true;
            try
            {
            bool hadSession = _pending || _outgoing || _incoming;
            if (hadSession)
            {
                _lastHandoffExit = reason + " " + HandoffSnapshot();
                TraceHandoff(HandoffEvent.Exit, reason);
            }
            bool restore = _outgoing || _pendingAnchor, restoreModifiers = _outgoing;
            Guid oldSession = _session;
            ResetLatency(!_peerReady || reason == InputExitReason.ConnectionLost || reason == InputExitReason.Shutdown ||
                reason == InputExitReason.SessionTransition || reason == InputExitReason.PeerSideChanged ||
                reason == InputExitReason.UiStall || reason == InputExitReason.PeerTimeout);
            CancelFastPath();
            _pending = false; _pendingAnchor = false; _outgoing = false; _incoming = false; _session = Guid.Empty; _anchorReady = false; _anchorCommitted = false;
            _moveX = 0; _moveY = 0; _edgeArmed = false;
            _incomingButtonCooldown = false; _incomingButtonAt = 0;
            _pointerMotion.Reset(); _sessionDpiRatio = 1.0;
            _localOwner = true; _presenceDirty = true; _localClaimActive = claimOwner; _localClaimAt = Environment.TickCount;
            _parking.Restore();
            if (hadSession) { _cooldown = true; _cooldownStarted = Environment.TickCount; }
            // Always release all synthetic keys and mouse buttons, including transport failures.
            foreach (KeyState key in _injectedKeys.Values) Inject(KeyInput(key, false));
            _injectedKeys.Clear();
            foreach (int button in _injectedButtons)
            {
                uint flag = button == 1 ? 4u : button == 2 ? 16u : button == 3 ? 64u : 256u;
                Inject(MouseInput(flag, button >= 4 ? (uint)(button - 3) : 0, 0, 0));
            }
            _injectedButtons.Clear();
            if (restore)
            {
                PositionCursor(_restorePoint);
                // Restore only physically held modifiers, never repeat ordinary character keys.
                if (restoreModifiers) foreach (int modifier in new int[] { 0xA0, 0xA1, 0xA2, 0xA3, 0xA4, 0xA5, 0x5B, 0x5C })
                    if (_physicalKeys.Contains(modifier)) Inject(KeyInput(new KeyState { Vk = modifier, Scan = 0, Extended = modifier == 0xA3 || modifier == 0xA5 || modifier == 0x5B || modifier == 0x5C }, true));
            }
            if (notifyPeer && hadSession && _peerReady) SendForSession(End, oldSession, delegate(BinaryWriter writer) { writer.Write(-1); });
            if (hadSession && message != null) Notify(message);
            }
            finally { _stopping = false; }
        }

        private bool CanReturnToPeer(int now)
        {
            // Keep OLE dragging on this desktop until every button is released.
            // Match the local button grace so the queued button-up/drop can finish
            // before another outward move returns control. Bare movement has no delay.
            return _injectedButtons.Count == 0 &&
                (!_incomingButtonCooldown || Elapsed(now, _incomingButtonAt) >= 500);
        }

        private bool InjectButton(int message, uint data)
        {
            int id; bool down; uint flag, extra = 0;
            switch (message)
            {
                case 0x201: id = 1; down = true; flag = 2; break;
                case 0x202: id = 1; down = false; flag = 4; break;
                case 0x204: id = 2; down = true; flag = 8; break;
                case 0x205: id = 2; down = false; flag = 16; break;
                case 0x207: id = 3; down = true; flag = 32; break;
                case 0x208: id = 3; down = false; flag = 64; break;
                case 0x20B: case 0x20C:
                    extra = data >> 16; if (extra != 1 && extra != 2) return false;
                    id = (int)extra + 3; down = message == 0x20B; flag = down ? 128u : 256u; break;
                default: return false;
            }
            if (down) _injectedButtons.Add(id);
            bool result = Inject(MouseInput(flag, extra, 0, 0));
            if (!down && result) _injectedButtons.Remove(id);
            return result;
        }
        private bool InjectPosition(int x, int y)
        {
            if (!InputAuthorized()) return false;
            if (_testMode) { _testPosition = new Point(x, y); return true; }
            Rectangle bounds = DesktopBounds;
            int nx = (int)Math.Round((double)(x - bounds.Left) * 65535 / Math.Max(1, bounds.Width - 1));
            int ny = (int)Math.Round((double)(y - bounds.Top) * 65535 / Math.Max(1, bounds.Height - 1));
            return Inject(MouseInput(0xC001, 0, nx, ny));
        }
        private bool Inject(Input value) { return InputAuthorized() && (_testMode || Native.SendInput(1, new Input[] { value }, Marshal.SizeOf(typeof(Input))) == 1); }
        private static Input MouseInput(uint flags, uint data, int dx, int dy)
        {
            Input value = new Input(); value.type = 0;
            value.union.mouse = new MouseInputData { dx = dx, dy = dy, mouseData = data, flags = flags, extra = new UIntPtr(0x5052544C) };
            return value;
        }
        private static Input KeyInput(KeyState key, bool down)
        {
            Input value = new Input(); value.type = 1;
            value.union.keyboard = new KeyboardInputData { vk = (ushort)(key.Unicode != 0 || key.Scan > 0 ? 0 : key.Vk),
                scan = (ushort)(key.Unicode != 0 ? key.Unicode : key.Scan),
                flags = (key.Unicode != 0 ? 4u : (key.Scan > 0 ? 8u : 0u) | (key.Extended ? 1u : 0u)) | (down ? 0u : 2u), extra = new UIntPtr(0x5052544C) };
            return value;
        }
        private static bool IsButtonMessage(int message)
        { return message == 0x201 || message == 0x202 || message == 0x204 || message == 0x205 || message == 0x207 || message == 0x208 || message == 0x20B || message == 0x20C; }
        private bool AtEdge(Point point)
        { return TouchesEdge(_peerEdge, DesktopBounds, point); }
        private static bool TouchesEdge(int edge, Rectangle bounds, Point point)
        {
            switch (edge)
            {
                case EdgeLeft: return point.X <= bounds.Left;
                case EdgeRight: return point.X >= bounds.Right - 1;
                case EdgeTop: return point.Y <= bounds.Top;
                case EdgeBottom: return point.Y >= bounds.Bottom - 1;
                default: return false;
            }
        }
        // Only entry, reversal and return depend on orientation. Movement itself
        // stays in desktop coordinates, including DPI and fractional scaling.
        private static int OutwardMotion(int edge, int dx, int dy)
        {
            switch (edge)
            {
                case EdgeLeft: return -dx;
                case EdgeRight: return dx;
                case EdgeTop: return -dy;
                case EdgeBottom: return dy;
                default: return 0;
            }
        }
        private static bool UsesHorizontalOffset(int edge) { return edge == EdgeTop || edge == EdgeBottom; }
        private static int AlongEdge(int edge, Point point) { return UsesHorizontalOffset(edge) ? point.X : point.Y; }
        private static Point EdgePosition(int edge, Rectangle bounds, int along, bool restoring)
        {
            // Return farther inside to avoid immediately crossing again. Preserve
            // the historical 24 px restore margin and 2 px entry on both axes.
            int near = restoring ? 24 : 2, far = restoring ? 24 : 3;
            int x = edge == EdgeLeft ? bounds.Left + near : edge == EdgeRight ? bounds.Right - far : along;
            int y = edge == EdgeTop ? bounds.Top + near : edge == EdgeBottom ? bounds.Bottom - far : along;
            return new Point(Clamp(x, bounds.Left, bounds.Right - 1), Clamp(y, bounds.Top, bounds.Bottom - 1));
        }
        private static bool ShouldBeginEdge(bool ready, bool enabled, bool idle, bool coolingDown, bool mouseHeld)
        { return ready && enabled && idle && !coolingDown && !mouseHeld; }
        private static bool AnyButtonPressed(int left, int right, int middle, int extra1, int extra2)
        { return ((left | right | middle | extra1 | extra2) & 0x8000) != 0; }
        private bool MouseButtonsDown()
        { return !_testMode && AnyButtonPressed(Native.GetAsyncKeyState(1), Native.GetAsyncKeyState(2), Native.GetAsyncKeyState(4), Native.GetAsyncKeyState(5), Native.GetAsyncKeyState(6)); }
        private bool AnyPhysicalKeyDown()
        {
            if (_testMode) return false;
            for (int vk = 8; vk < 256; ++vk) if ((Native.GetAsyncKeyState(vk) & 0x8000) != 0) return true;
            return false;
        }
        private static bool IsModifier(int vk)
        { return vk == 16 || vk == 17 || vk == 18 || vk == 0x5B || vk == 0x5C || (vk >= 0xA0 && vk <= 0xA5); }
        private bool AnyOrdinaryKeyDown()
        {
            foreach (int vk in _physicalKeys) if (!IsModifier(vk)) return true;
            if (!_testMode) for (int vk = 8; vk < 256; ++vk)
                if (!IsModifier(vk) && (Native.GetAsyncKeyState(vk) & 0x8000) != 0) return true;
            return false;
        }
        private bool TryDecodeBegin(byte[] bytes, out Guid session, out int edge, out int offset, out int senderDpi)
        {
            session = Guid.Empty; edge = offset = senderDpi = 0;
            if (bytes == null || (bytes.Length != 26 && bytes.Length != 30) || bytes[0] != WireInput || bytes[1] != Begin) return false;
            byte[] id = new byte[16]; Buffer.BlockCopy(bytes, 2, id, 0, 16); session = new Guid(id);
            edge = BitConverter.ToInt32(bytes, 18); offset = BitConverter.ToInt32(bytes, 22);
            if (bytes.Length == 30) senderDpi = BitConverter.ToInt32(bytes, 26);
            // Never interpret the previous layout's X offset as a Y offset
            // (or vice versa) if a Begin was in flight while switching axes.
            return session != Guid.Empty && edge >= EdgeLeft && edge <= EdgeBottom &&
                UsesHorizontalOffset(edge) == UsesHorizontalOffset(_peerEdge) && offset >= 0 && offset <= 10000 &&
                (bytes.Length == 26 || (senderDpi >= 48 && senderDpi <= 768));
        }
        private void RejectInactiveBegin(byte[] bytes)
        {
            Guid session; int edge, offset, dpi;
            if (TryDecodeBegin(bytes, out session, out edge, out offset, out dpi))
            { TraceHandoff(HandoffEvent.BeginRejectedInactive); SendForSession(Reject, session, null); }
        }
        // Begin and End share a single 0..10000 coordinate along the seam.
        // Subtract the virtual desktop origin first (it may be negative).
        private static int NormalizeOffset(int edge, Rectangle bounds, int along)
        {
            bool horizontal = UsesHorizontalOffset(edge);
            int origin = horizontal ? bounds.Left : bounds.Top;
            int span = Math.Max(1, (horizontal ? bounds.Width : bounds.Height) - 1);
            return (int)(Math.Max(0L, Math.Min(span, (long)along - origin)) * 10000 / span);
        }
        private static int DenormalizeOffset(int edge, Rectangle bounds, int offset)
        {
            bool horizontal = UsesHorizontalOffset(edge);
            int origin = horizontal ? bounds.Left : bounds.Top;
            int span = Math.Max(0, (horizontal ? bounds.Width : bounds.Height) - 1);
            return origin + (int)((long)offset * span / 10000);
        }
        private static int Clamp(int value, int min, int max) { return Math.Max(min, Math.Min(max, value)); }
        private static int SaturatingAdd(int a, int b) { return (int)Math.Max(Int32.MinValue, Math.Min(Int32.MaxValue, (long)a + b)); }
        private void SendOp(byte op, Action<BinaryWriter> write) { if (_session != Guid.Empty) SendForSession(op, _session, write); }
        private bool SendForSession(byte op, Guid session, Action<BinaryWriter> write)
        {
            using (MemoryStream stream = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                writer.Write(WireInput); writer.Write(op); writer.Write(session.ToByteArray());
                if (write != null) write(writer);
                return SafeSend(stream.ToArray());
            }
        }
        private bool SafeSend(byte[] payload)
        {
            if (!_peerReady || _disposed) return false;
            try { _send(payload); return true; }
            catch { StopFor(InputExitReason.TransportSendFailed, false, "传输失败，键鼠已恢复本机"); return false; }
        }
        private static byte[] Hash(byte[] bytes) { using (SHA256 hash = SHA256.Create()) return hash.ComputeHash(bytes); }
        private static bool Equal(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int mismatch = 0; for (int i = 0; i < a.Length; ++i) mismatch |= a[i] ^ b[i]; return mismatch == 0;
        }
        private void Notify(string text) { Action<string> handler = Status; if (handler != null) { try { handler(text); } catch { } } }
        private void RunUi(Action action)
        {
            if (_disposed || _ui.IsDisposed) return;
            if (_ui.InvokeRequired) { try { _ui.BeginInvoke(action); } catch (InvalidOperationException) { } }
            else action();
        }
        private void HandleCreated(object sender, EventArgs args) { if (!_disposed) UpdateListeners(); }
        private void HandleDestroyed(object sender, EventArgs args) { StopFor(InputExitReason.UiHandleDestroyed, true, null); RemoveClipboardListener(); RemoveHooks(); }
        private void UiDisposed(object sender, EventArgs args) { Dispose(); }
        public void Dispose()
        {
            if (_disposed) return;
            if (_ui.IsHandleCreated && _ui.InvokeRequired)
            { try { _ui.Invoke(new Action(Dispose)); } catch (InvalidOperationException) { } return; }
            StopFor(InputExitReason.Shutdown, true, null); RemoveClipboardListener(); RemoveHooks();
            _parking.Dispose();
            _timer.Stop(); _timer.Tick -= Tick; _timer.Dispose();
            if (_motionTail != null) { _motionTail.Tick -= MotionTailTick; _motionTail.Dispose(); }
            _pendingIncomingClipboard = null; _lastClipboardDigest = null; _disposed = true;
            _ui.HandleCreated -= HandleCreated; _ui.HandleDestroyed -= HandleDestroyed; _ui.Disposed -= UiDisposed;
        }

        private sealed class ClipboardWindow : NativeWindow
        {
            private readonly InputBridge _owner;
            public ClipboardWindow(InputBridge owner) { _owner = owner; }
            protected override void WndProc(ref Message message)
            { if (message.Msg == 0x031D) _owner.ClipboardUpdated(); base.WndProc(ref message); }
        }
        private sealed class KeyState { public int Vk, Scan, Unicode; public bool Extended; }
        private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
        [StructLayout(LayoutKind.Sequential)] private struct PointData { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct MouseData { public PointData pt; public uint mouseData, flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] private struct KeyboardData { public uint vkCode, scanCode, flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] private struct Input { public uint type; public InputUnion union; }
        [StructLayout(LayoutKind.Explicit)] private struct InputUnion
        { [FieldOffset(0)] public MouseInputData mouse; [FieldOffset(0)] public KeyboardInputData keyboard; }
        [StructLayout(LayoutKind.Sequential)] private struct MouseInputData { public int dx, dy; public uint mouseData, flags, time; public UIntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] private struct KeyboardInputData { public ushort vk, scan; public uint flags, time; public UIntPtr extra; }
        private static class Native
        {
            [DllImport("user32.dll", SetLastError = true)] internal static extern bool AddClipboardFormatListener(IntPtr hwnd);
            [DllImport("user32.dll", SetLastError = true)] internal static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
            [DllImport("user32.dll")] internal static extern uint GetClipboardSequenceNumber();
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern uint RegisterClipboardFormat(string name);
            [DllImport("user32.dll")] internal static extern bool IsClipboardFormatAvailable(uint format);
            [DllImport("user32.dll", SetLastError = true)] internal static extern bool OpenClipboard(IntPtr owner);
            [DllImport("user32.dll")] internal static extern bool CloseClipboard();
            [DllImport("user32.dll")] internal static extern IntPtr GetClipboardData(uint format);
            [DllImport("kernel32.dll")] internal static extern IntPtr GlobalLock(IntPtr handle);
            [DllImport("kernel32.dll")] internal static extern bool GlobalUnlock(IntPtr handle);
            [DllImport("kernel32.dll")] internal static extern UIntPtr GlobalSize(IntPtr handle);
            [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
            [DllImport("user32.dll", SetLastError = true)] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
            [DllImport("user32.dll")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string name);
            [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
            [DllImport("user32.dll")] internal static extern bool SetCursorPos(int x, int y);
            [DllImport("user32.dll", SetLastError = true)] internal static extern uint SendInput(uint count, Input[] inputs, int size);
        }
    }
}
