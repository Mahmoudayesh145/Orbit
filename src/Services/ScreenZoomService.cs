using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Interop;
using System.Windows.Threading;
using OrbitLauncher.Interop;

namespace OrbitLauncher.Services
{
    /// <summary>
    /// Enables Windows 10/11 system-wide Touchpad Pinch-to-Zoom using both Precision Touchpad HID
    /// multi-touch tracking (UsagePage 0x0D / Usage 0x05) and synthesized Ctrl+Wheel interception,
    /// rendering smooth 60-120fps cursor-locked magnification via Windows Magnification API.
    /// Automatically restores 1.0x normal screen size when turned off or when Orbit exits.
    /// </summary>
    public sealed class ScreenZoomService
    {
        private const float MinZoom = 1.0f;
        private const float MaxZoom = 4.0f;
        private const int WmInput = 0x00FF;

        private static readonly ScreenZoomService _instance = new ScreenZoomService();
        public static ScreenZoomService Instance { get { return _instance; } }

        private readonly Dispatcher _dispatcher;
        private DispatcherTimer _animTimer;
        private IntPtr _mouseHookHandle = IntPtr.Zero;
        private NativeMethods.LowLevelMouseProc _mouseHookDelegate;

        private HwndSource _rawInputSource;
        private readonly Dictionary<IntPtr, TouchpadDescriptor> _touchpads = new Dictionary<IntPtr, TouchpadDescriptor>();
        private bool _rawInputRegistered;

        private bool _isEnabled;
        private bool _magInitialized;
        private bool _isResetAnimating;
        private float _targetZoom = 1.0f;
        private float _currentZoom = 1.0f;
        private double _currentOffsetX = 0.0;
        private double _currentOffsetY = 0.0;
        private int _lastCursorX;
        private int _lastCursorY;
        private bool _hasAnchorCursor;

        private bool _hasPrevTwoFinger;
        private uint _prevId1;
        private uint _prevId2;
        private double _prevX1;
        private double _prevY1;
        private double _prevX2;
        private double _prevY2;
        private int _lastHidPinchTick;
        private int _hidIdleMissCount;

        public event Action StateChanged;

        private sealed class TouchContactCaps
        {
            public ushort LinkCollection;
            public int MinX;
            public int MaxX;
            public int MinY;
            public int MaxY;
            public bool HasTipSwitch;
        }

        private sealed class TouchpadDescriptor
        {
            public byte[] PreparsedData;
            public ushort ContactCountLink;
            public bool HasContactCount;
            public readonly List<TouchContactCaps> Contacts = new List<TouchContactCaps>();
        }

        private ScreenZoomService()
        {
            _dispatcher = System.Windows.Application.Current != null
                ? System.Windows.Application.Current.Dispatcher
                : Dispatcher.CurrentDispatcher;
        }

        public bool IsEnabled { get { return _isEnabled; } }
        public float TargetZoom { get { return _targetZoom; } }
        public float CurrentZoom { get { return _currentZoom; } }
        public bool HasPrecisionTouchpadHid { get { return _touchpads.Count > 0; } }

        public bool SetEnabled(bool enable, out string errorMessage)
        {
            errorMessage = string.Empty;

            if (enable)
            {
                if (_isEnabled) return true;

                if (!_magInitialized)
                {
                    if (!SafeMagInitialize())
                    {
                        errorMessage = "Windows Magnification API could not be initialized.";
                        return false;
                    }
                    _magInitialized = true;
                    SafeMagEnableSmoothing(true);
                }

                _isResetAnimating = false;
                _isEnabled = true;
                ResetTouchpadTracking();
                EnsureRawInputRegistered();
                EnsureMouseHookInstalled();
                EnsureAnimTimerStarted();
                NotifyStateChanged();
                return true;
            }
            else
            {
                if (!_isEnabled && !_isResetAnimating && Math.Abs(_currentZoom - 1.0f) < 0.005f)
                {
                    UninstallMouseHook();
                    UnregisterRawInput();
                    TeardownMagnifierImmediate();
                    return true;
                }

                _isEnabled = false;
                ResetTouchpadTracking();
                UninstallMouseHook();
                UnregisterRawInput();
                _targetZoom = 1.0f;

                if (_magInitialized && _currentZoom > 1.015f)
                {
                    _isResetAnimating = true;
                    EnsureAnimTimerStarted();
                }
                else
                {
                    _isResetAnimating = false;
                    TeardownMagnifierImmediate();
                }

                NotifyStateChanged();
                return true;
            }
        }

        public void SetZoomLevel(float desiredZoom)
        {
            float clamped = ClampZoom(desiredZoom);
            if (!_isEnabled && clamped > 1.0f)
            {
                string err;
                if (!SetEnabled(true, out err)) return;
            }

            NativeMethods.POINT pt;
            if (NativeMethods.GetCursorPos(out pt))
            {
                _lastCursorX = pt.X;
                _lastCursorY = pt.Y;
                _hasAnchorCursor = true;
            }

            _targetZoom = clamped;
            EnsureAnimTimerStarted();
            NotifyStateChanged();
        }

        public void StepZoom(bool zoomIn)
        {
            float step = zoomIn ? 1.25f : 0.8f;
            float next = ClampZoom((_targetZoom <= 1.01f && zoomIn) ? 1.35f : (_targetZoom * step));
            if (next < 1.05f && !zoomIn) next = 1.0f;
            SetZoomLevel(next);
        }

        public void ResetZoom()
        {
            _targetZoom = 1.0f;
            if (_magInitialized)
            {
                _isResetAnimating = true;
                EnsureAnimTimerStarted();
            }
            else
            {
                _currentZoom = 1.0f;
            }
            NotifyStateChanged();
        }

        public void AdjustZoomByPinchRatio(double distanceRatio, int cursorX, int cursorY)
        {
            if (!_isEnabled || double.IsNaN(distanceRatio) || distanceRatio <= 0.0) return;

            _lastCursorX = cursorX;
            _lastCursorY = cursorY;
            _hasAnchorCursor = true;
            _lastHidPinchTick = Environment.TickCount;

            float next = ClampZoom((float)(_targetZoom * Math.Pow(distanceRatio, 1.35)));
            if (next < 1.04f && distanceRatio < 1.0)
            {
                next = 1.0f;
            }
            if (Math.Abs(next - _targetZoom) > 0.002f)
            {
                _targetZoom = next;
                _isResetAnimating = false;
                EnsureAnimTimerStarted();
                NotifyStateChanged();
            }
        }

        public void AdjustZoomByWheelDelta(int wheelDelta, int cursorX, int cursorY)
        {
            if (!_isEnabled || wheelDelta == 0) return;

            _lastCursorX = cursorX;
            _lastCursorY = cursorY;
            _hasAnchorCursor = true;

            double scaleFactor = Math.Pow(1.26, wheelDelta / 120.0);
            float next = ClampZoom((float)(_targetZoom * scaleFactor));
            if (next < 1.04f && wheelDelta < 0)
            {
                next = 1.0f;
            }
            _targetZoom = next;
            _isResetAnimating = false;

            if (_dispatcher != null && !_dispatcher.HasShutdownStarted)
            {
                _dispatcher.BeginInvoke(new Action(delegate
                {
                    EnsureAnimTimerStarted();
                    NotifyStateChanged();
                }), DispatcherPriority.Send);
            }
        }

        public void ShutdownImmediate()
        {
            _isEnabled = false;
            _isResetAnimating = false;
            ResetTouchpadTracking();
            UninstallMouseHook();
            UnregisterRawInput();
            if (_animTimer != null)
            {
                _animTimer.Stop();
            }
            TeardownMagnifierImmediate();
        }

        private void ResetTouchpadTracking()
        {
            _hasPrevTwoFinger = false;
            _hidIdleMissCount = 0;
        }

        private void EnsureRawInputRegistered()
        {
            if (_rawInputRegistered && _rawInputSource != null) return;

            try
            {
                DiscoverTouchpadDescriptors();

                if (_rawInputSource == null)
                {
                    HwndSourceParameters parms = new HwndSourceParameters("OrbitZoomTouchpadSink")
                    {
                        WindowStyle = 0,
                        ExtendedWindowStyle = NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE,
                        Width = 0,
                        Height = 0
                    };
                    _rawInputSource = new HwndSource(parms);
                    _rawInputSource.AddHook(RawInputWndProc);
                }

                RAWINPUTDEVICE[] devs = new RAWINPUTDEVICE[1];
                devs[0] = new RAWINPUTDEVICE
                {
                    usUsagePage = 0x0D,
                    usUsage = 0x05,
                    dwFlags = 0x00000100, // RIDEV_INPUTSINK
                    hwndTarget = _rawInputSource.Handle
                };
                _rawInputRegistered = RegisterRawInputDevices(devs, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
            }
            catch
            {
                _rawInputRegistered = false;
            }
        }

        private void UnregisterRawInput()
        {
            try
            {
                if (_rawInputRegistered)
                {
                    RAWINPUTDEVICE[] devs = new RAWINPUTDEVICE[1];
                    devs[0] = new RAWINPUTDEVICE
                    {
                        usUsagePage = 0x0D,
                        usUsage = 0x05,
                        dwFlags = 0x00000001, // RIDEV_REMOVE
                        hwndTarget = IntPtr.Zero
                    };
                    RegisterRawInputDevices(devs, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE)));
                    _rawInputRegistered = false;
                }

                if (_rawInputSource != null)
                {
                    _rawInputSource.RemoveHook(RawInputWndProc);
                    _rawInputSource.Dispose();
                    _rawInputSource = null;
                }
            }
            catch
            {
            }
        }

        private IntPtr RawInputWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmInput && _isEnabled)
            {
                ProcessRawTouchpadInput(lParam);
            }
            return IntPtr.Zero;
        }

        private void DiscoverTouchpadDescriptors()
        {
            _touchpads.Clear();
            uint count = 0;
            uint listSz = (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICELIST));
            GetRawInputDeviceList(IntPtr.Zero, ref count, listSz);
            if (count == 0) return;

            IntPtr listBuf = Marshal.AllocHGlobal((int)(count * listSz));
            try
            {
                if (GetRawInputDeviceList(listBuf, ref count, listSz) == unchecked((uint)-1)) return;

                for (int i = 0; i < count; i++)
                {
                    RAWINPUTDEVICELIST item = (RAWINPUTDEVICELIST)Marshal.PtrToStructure(
                        IntPtr.Add(listBuf, i * (int)listSz), typeof(RAWINPUTDEVICELIST));
                    if (item.dwType != 2) continue;

                    RID_DEVICE_INFO info = new RID_DEVICE_INFO { cbSize = 32 };
                    uint infoSz = 32;
                    if (GetRawInputDeviceInfoStruct(item.hDevice, 0x2000000b, ref info, ref infoSz) == unchecked((uint)-1)) continue;
                    if (info.usUsagePage != 0x0D || info.usUsage != 0x05) continue;

                    uint ppSz = 0;
                    GetRawInputDeviceInfoBytes(item.hDevice, 0x20000005, null, ref ppSz);
                    if (ppSz == 0) continue;

                    byte[] pp = new byte[ppSz];
                    if (GetRawInputDeviceInfoBytes(item.hDevice, 0x20000005, pp, ref ppSz) == unchecked((uint)-1)) continue;

                    HIDP_CAPS caps;
                    if (HidP_GetCaps(pp, out caps) < 0) continue;

                    ushort valCount = caps.NumberInputValueCaps;
                    HIDP_VALUE_CAPS[] vcs = new HIDP_VALUE_CAPS[Math.Max(1, (int)valCount)];
                    if (valCount > 0 && HidP_GetValueCaps(0, vcs, ref valCount, pp) < 0) continue;

                    ushort btnCount = caps.NumberInputButtonCaps;
                    HIDP_BUTTON_CAPS[] bcs = new HIDP_BUTTON_CAPS[Math.Max(1, (int)btnCount)];
                    if (btnCount > 0)
                    {
                        HidP_GetButtonCaps(0, bcs, ref btnCount, pp);
                    }

                    TouchpadDescriptor desc = new TouchpadDescriptor { PreparsedData = pp };
                    Dictionary<ushort, TouchContactCaps> byLink = new Dictionary<ushort, TouchContactCaps>();

                    for (int k = 0; k < valCount; k++)
                    {
                        HIDP_VALUE_CAPS vc = vcs[k];
                        if (vc.UsagePage == 0x0D && vc.UsageMin == 0x54)
                        {
                            desc.HasContactCount = true;
                            desc.ContactCountLink = vc.LinkCollection;
                        }
                        else if (vc.LinkCollection > 0)
                        {
                            TouchContactCaps cc;
                            if (!byLink.TryGetValue(vc.LinkCollection, out cc))
                            {
                                cc = new TouchContactCaps { LinkCollection = vc.LinkCollection };
                                byLink[vc.LinkCollection] = cc;
                            }
                            if (vc.UsagePage == 0x01 && vc.UsageMin == 0x30)
                            {
                                cc.MinX = vc.LogicalMin;
                                cc.MaxX = vc.LogicalMax > vc.LogicalMin ? vc.LogicalMax : (vc.LogicalMin + 1000);
                            }
                            else if (vc.UsagePage == 0x01 && vc.UsageMin == 0x31)
                            {
                                cc.MinY = vc.LogicalMin;
                                cc.MaxY = vc.LogicalMax > vc.LogicalMin ? vc.LogicalMax : (vc.LogicalMin + 1000);
                            }
                        }
                    }

                    for (int b = 0; b < btnCount; b++)
                    {
                        HIDP_BUTTON_CAPS bc = bcs[b];
                        TouchContactCaps cc;
                        if (bc.LinkCollection > 0 && bc.UsagePage == 0x0D && bc.UsageMin == 0x42 &&
                            byLink.TryGetValue(bc.LinkCollection, out cc))
                        {
                            cc.HasTipSwitch = true;
                        }
                    }

                    List<ushort> links = new List<ushort>(byLink.Keys);
                    links.Sort();
                    for (int l = 0; l < links.Count; l++)
                    {
                        TouchContactCaps cc = byLink[links[l]];
                        if (cc.MaxX > cc.MinX && cc.MaxY > cc.MinY)
                        {
                            desc.Contacts.Add(cc);
                        }
                    }

                    if (desc.Contacts.Count >= 2)
                    {
                        _touchpads[item.hDevice] = desc;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                Marshal.FreeHGlobal(listBuf);
            }
        }

        private void ProcessRawTouchpadInput(IntPtr hRawInput)
        {
            uint size = 0;
            uint hdrSz = (uint)Marshal.SizeOf(typeof(RAWINPUTHEADER));
            GetRawInputData(hRawInput, 0x10000003, IntPtr.Zero, ref size, hdrSz);
            if (size <= hdrSz || size > 4096) return;

            byte[] rawBuf = new byte[size];
            if (GetRawInputDataBytes(hRawInput, 0x10000003, rawBuf, ref size, hdrSz) != size) return;

            IntPtr hDev;
            uint dwType;
            GCHandle pin = GCHandle.Alloc(rawBuf, GCHandleType.Pinned);
            try
            {
                RAWINPUTHEADER hdr = (RAWINPUTHEADER)Marshal.PtrToStructure(pin.AddrOfPinnedObject(), typeof(RAWINPUTHEADER));
                dwType = hdr.dwType;
                hDev = hdr.hDevice;
            }
            finally
            {
                pin.Free();
            }

            if (dwType != 2) return;

            TouchpadDescriptor desc;
            if (!_touchpads.TryGetValue(hDev, out desc))
            {
                DiscoverTouchpadDescriptors();
                if (!_touchpads.TryGetValue(hDev, out desc)) return;
            }

            // RAWHID starts immediately after RAWINPUTHEADER: [dwSizeHid (4)][dwCount (4)][bRawData...]
            int rawHidOffset = (int)hdrSz;
            if (rawHidOffset + 8 >= rawBuf.Length) return;
            int reportSize = BitConverter.ToInt32(rawBuf, rawHidOffset);
            int reportCount = BitConverter.ToInt32(rawBuf, rawHidOffset + 4);
            int dataOffset = rawHidOffset + 8;
            if (reportSize <= 0 || reportCount <= 0 || dataOffset + reportSize > rawBuf.Length) return;

            byte[] report = new byte[reportSize];
            Buffer.BlockCopy(rawBuf, dataOffset, report, 0, reportSize);

            uint contactCount = (uint)desc.Contacts.Count;
            if (desc.HasContactCount)
            {
                uint ccVal;
                if (HidP_GetUsageValue(0, 0x0D, desc.ContactCountLink, 0x54, out ccVal, desc.PreparsedData, report, (uint)report.Length) >= 0)
                {
                    contactCount = ccVal;
                }
            }

            if (contactCount != 2)
            {
                if (contactCount != 0 || ++_hidIdleMissCount > 2)
                {
                    _hasPrevTwoFinger = false;
                }
                return;
            }
            _hidIdleMissCount = 0;

            uint[] activeIds = new uint[2];
            double[] activeX = new double[2];
            double[] activeY = new double[2];
            int found = 0;

            for (int i = 0; i < desc.Contacts.Count && found < 2; i++)
            {
                TouchContactCaps cc = desc.Contacts[i];

                if (cc.HasTipSwitch)
                {
                    ushort[] usages = new ushort[4];
                    uint uLen = (uint)usages.Length;
                    int tipSt = HidP_GetUsages(0, 0x0D, cc.LinkCollection, usages, ref uLen, desc.PreparsedData, report, (uint)report.Length);
                    bool tipDown = false;
                    if (tipSt >= 0)
                    {
                        for (int u = 0; u < (int)uLen; u++)
                        {
                            if (usages[u] == 0x42) { tipDown = true; break; }
                        }
                    }
                    if (!tipDown) continue;
                }

                uint idVal = (uint)i;
                HidP_GetUsageValue(0, 0x0D, cc.LinkCollection, 0x51, out idVal, desc.PreparsedData, report, (uint)report.Length);

                uint vx, vy;
                if (HidP_GetUsageValue(0, 0x01, cc.LinkCollection, 0x30, out vx, desc.PreparsedData, report, (uint)report.Length) < 0) continue;
                if (HidP_GetUsageValue(0, 0x01, cc.LinkCollection, 0x31, out vy, desc.PreparsedData, report, (uint)report.Length) < 0) continue;

                // Normalize physical contact coordinates to 0..1000 so X/Y aspect distortion won't bias pinch math.
                double nx = ((double)(int)vx - cc.MinX) * 1000.0 / Math.Max(1, cc.MaxX - cc.MinX);
                double ny = ((double)(int)vy - cc.MinY) * 1000.0 / Math.Max(1, cc.MaxY - cc.MinY);

                activeIds[found] = idVal;
                activeX[found] = nx;
                activeY[found] = ny;
                found++;
            }

            if (found != 2)
            {
                _hasPrevTwoFinger = false;
                return;
            }

            // Keep order deterministic by Contact ID
            if (activeIds[0] > activeIds[1])
            {
                uint tid = activeIds[0]; activeIds[0] = activeIds[1]; activeIds[1] = tid;
                double tx = activeX[0]; activeX[0] = activeX[1]; activeX[1] = tx;
                double ty = activeY[0]; activeY[0] = activeY[1]; activeY[1] = ty;
            }

            if (!_hasPrevTwoFinger || _prevId1 != activeIds[0] || _prevId2 != activeIds[1])
            {
                _prevId1 = activeIds[0];
                _prevId2 = activeIds[1];
                _prevX1 = activeX[0]; _prevY1 = activeY[0];
                _prevX2 = activeX[1]; _prevY2 = activeY[1];
                _hasPrevTwoFinger = true;
                return;
            }

            double prevDist = Math.Sqrt(Math.Pow(_prevX2 - _prevX1, 2) + Math.Pow(_prevY2 - _prevY1, 2));
            double currDist = Math.Sqrt(Math.Pow(activeX[1] - activeX[0], 2) + Math.Pow(activeY[1] - activeY[0], 2));

            double dCx = ((activeX[0] + activeX[1]) * 0.5) - ((_prevX1 + _prevX2) * 0.5);
            double dCy = ((activeY[0] + activeY[1]) * 0.5) - ((_prevY1 + _prevY2) * 0.5);
            double centroidMove = Math.Sqrt(dCx * dCx + dCy * dCy);
            double distDelta = Math.Abs(currDist - prevDist);

            _prevX1 = activeX[0]; _prevY1 = activeY[0];
            _prevX2 = activeX[1]; _prevY2 = activeY[1];

            // Require clear distance change relative to scroll centroid motion to cleanly separate pinch vs 2-finger scroll.
            if (prevDist >= 35.0 && currDist >= 25.0 && distDelta >= 2.2 && distDelta > centroidMove * 0.42)
            {
                NativeMethods.POINT cpt;
                int cx = NativeMethods.GetCursorPos(out cpt) ? cpt.X : _lastCursorX;
                int cy = NativeMethods.GetCursorPos(out cpt) ? cpt.Y : _lastCursorY;
                AdjustZoomByPinchRatio(currDist / prevDist, cx, cy);
            }
        }

        private void EnsureAnimTimerStarted()
        {
            if (_animTimer == null)
            {
                _animTimer = new DispatcherTimer(DispatcherPriority.Render);
                _animTimer.Interval = TimeSpan.FromMilliseconds(14);
                _animTimer.Tick += AnimTimer_Tick;
            }
            if (!_animTimer.IsEnabled)
            {
                _animTimer.Start();
            }
        }

        private void AnimTimer_Tick(object sender, EventArgs e)
        {
            if (!_magInitialized)
            {
                if (_animTimer != null) _animTimer.Stop();
                return;
            }

            NativeMethods.POINT pt;
            if (NativeMethods.GetCursorPos(out pt))
            {
                _lastCursorX = pt.X;
                _lastCursorY = pt.Y;
                _hasAnchorCursor = true;
            }

            float prevZoom = _currentZoom;
            float alpha = _isResetAnimating ? 0.42f : 0.30f;
            _currentZoom += (_targetZoom - _currentZoom) * alpha;

            if (Math.Abs(_targetZoom - _currentZoom) < 0.012f)
            {
                _currentZoom = _targetZoom;
            }

            if (_currentZoom <= 1.012f && _targetZoom <= 1.005f)
            {
                _currentZoom = 1.0f;
                _currentOffsetX = 0.0;
                _currentOffsetY = 0.0;
                SafeMagSetFullscreenTransform(1.0f, 0, 0);

                if (_isResetAnimating && !_isEnabled)
                {
                    _isResetAnimating = false;
                    TeardownMagnifierImmediate();
                    if (_animTimer != null) _animTimer.Stop();
                    NotifyStateChanged();
                    return;
                }

                if (!_isEnabled || _targetZoom <= 1.005f)
                {
                    if (_animTimer != null) _animTimer.Stop();
                }
                if (Math.Abs(prevZoom - _currentZoom) > 0.002f)
                {
                    NotifyStateChanged();
                }
                return;
            }

            Rectangle bounds = GetTargetMonitorBounds(_lastCursorX, _lastCursorY);
            double viewW = bounds.Width / (double)_currentZoom;
            double viewH = bounds.Height / (double)_currentZoom;

            int cx = _hasAnchorCursor ? _lastCursorX : (bounds.Left + bounds.Width / 2);
            int cy = _hasAnchorCursor ? _lastCursorY : (bounds.Top + bounds.Height / 2);

            double u = Math.Max(0.0, Math.Min(1.0, (cx - bounds.Left) / (double)Math.Max(1, bounds.Width)));
            double v = Math.Max(0.0, Math.Min(1.0, (cy - bounds.Top) / (double)Math.Max(1, bounds.Height)));

            double desiredOffX = bounds.Left + u * Math.Max(0.0, bounds.Width - viewW);
            double desiredOffY = bounds.Top + v * Math.Max(0.0, bounds.Height - viewH);

            if (Math.Abs(_currentOffsetX) < 0.01 && Math.Abs(_currentOffsetY) < 0.01 && prevZoom <= 1.01f)
            {
                _currentOffsetX = desiredOffX;
                _currentOffsetY = desiredOffY;
            }
            else
            {
                _currentOffsetX += (desiredOffX - _currentOffsetX) * 0.35;
                _currentOffsetY += (desiredOffY - _currentOffsetY) * 0.35;
            }

            int ix = (int)Math.Round(_currentOffsetX);
            int iy = (int)Math.Round(_currentOffsetY);
            SafeMagSetFullscreenTransform(_currentZoom, ix, iy);

            if (Math.Abs(prevZoom - _currentZoom) > 0.02f)
            {
                NotifyStateChanged();
            }
        }

        private void TeardownMagnifierImmediate()
        {
            _currentZoom = 1.0f;
            _targetZoom = 1.0f;
            _currentOffsetX = 0.0;
            _currentOffsetY = 0.0;
            if (_magInitialized)
            {
                SafeMagSetFullscreenTransform(1.0f, 0, 0);
                SafeMagUninitialize();
                _magInitialized = false;
            }
            NotifyStateChanged();
        }

        private static Rectangle GetTargetMonitorBounds(int x, int y)
        {
            try
            {
                Screen s = Screen.FromPoint(new Point(x, y));
                if (s != null && s.Bounds.Width > 0 && s.Bounds.Height > 0) return s.Bounds;
            }
            catch
            {
            }
            return Screen.PrimaryScreen != null ? Screen.PrimaryScreen.Bounds : new Rectangle(0, 0, 1920, 1080);
        }

        private static float ClampZoom(float z)
        {
            if (float.IsNaN(z) || z < MinZoom) return MinZoom;
            if (z > MaxZoom) return MaxZoom;
            return z;
        }

        private void NotifyStateChanged()
        {
            Action handler = StateChanged;
            if (handler != null) handler();
        }

        private void EnsureMouseHookInstalled()
        {
            if (_mouseHookHandle != IntPtr.Zero) return;

            _mouseHookDelegate = LowLevelMouseCallback;
            using (Process cur = Process.GetCurrentProcess())
            using (ProcessModule mod = cur.MainModule)
            {
                IntPtr hMod = mod != null ? NativeMethods.GetModuleHandle(mod.ModuleName) : IntPtr.Zero;
                _mouseHookHandle = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseHookDelegate, hMod, 0);
            }
        }

        private void UninstallMouseHook()
        {
            if (_mouseHookHandle != IntPtr.Zero)
            {
                NativeMethods.UnhookWindowsHookEx(_mouseHookHandle);
                _mouseHookHandle = IntPtr.Zero;
            }
            _mouseHookDelegate = null;
        }

        private IntPtr LowLevelMouseCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && _isEnabled && wParam.ToInt32() == NativeMethods.WM_MOUSEWHEEL)
            {
                bool ctrlDown = (NativeMethods.GetAsyncKeyState(NativeMethods.VK_CONTROL) & 0x8000) != 0;
                if (ctrlDown)
                {
                    NativeMethods.MSLLHOOKSTRUCT hs = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(
                        lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
                    short delta = unchecked((short)(hs.mouseData >> 16));
                    if (delta != 0)
                    {
                        int sinceHid = unchecked(Environment.TickCount - _lastHidPinchTick);
                        if (sinceHid < 0 || sinceHid > 320)
                        {
                            AdjustZoomByWheelDelta(delta, hs.pt.X, hs.pt.Y);
                        }
                        return new IntPtr(1);
                    }
                }
            }
            return NativeMethods.CallNextHookEx(_mouseHookHandle, nCode, wParam, lParam);
        }

        #region Windows Magnification & HID RawInput P/Invoke

        private static bool SafeMagInitialize()
        {
            try { return MagInitialize(); }
            catch { return false; }
        }

        private static void SafeMagUninitialize()
        {
            try { MagUninitialize(); }
            catch { }
        }

        private static void SafeMagSetFullscreenTransform(float level, int xOffset, int yOffset)
        {
            try { MagSetFullscreenTransform(level, xOffset, yOffset); }
            catch { }
        }

        private static void SafeMagEnableSmoothing(bool smooth)
        {
            try { MagSetFullscreenUseBitmapSmoothing(smooth); }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICELIST
        {
            public IntPtr hDevice;
            public uint dwType;
        }

        [StructLayout(LayoutKind.Explicit, Size = 32)]
        private struct RID_DEVICE_INFO
        {
            [FieldOffset(0)] public uint cbSize;
            [FieldOffset(4)] public uint dwType;
            [FieldOffset(20)] public ushort usUsagePage;
            [FieldOffset(22)] public ushort usUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTDEVICE
        {
            public ushort usUsagePage;
            public ushort usUsage;
            public uint dwFlags;
            public IntPtr hwndTarget;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RAWINPUTHEADER
        {
            public uint dwType;
            public uint dwSize;
            public IntPtr hDevice;
            public IntPtr wParam;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_CAPS
        {
            public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
            public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices;
            public ushort NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices;
            public ushort NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_VALUE_CAPS
        {
            public ushort UsagePage;
            public byte ReportID;
            public byte IsAlias;
            public ushort BitField;
            public ushort LinkCollection;
            public ushort LinkUsage;
            public ushort LinkUsagePage;
            public byte IsRange;
            public byte IsStringRange;
            public byte IsDesignatorRange;
            public byte IsAbsolute;
            public byte HasNull;
            public byte Reserved;
            public ushort BitSize;
            public ushort ReportCount;
            public ushort Reserved2_0, Reserved2_1, Reserved2_2, Reserved2_3, Reserved2_4;
            public uint UnitsExp;
            public uint Units;
            public int LogicalMin, LogicalMax, PhysicalMin, PhysicalMax;
            public ushort UsageMin, UsageMax;
            public ushort StringMin, StringMax;
            public ushort DesignatorMin, DesignatorMax;
            public ushort DataIndexMin, DataIndexMax;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HIDP_BUTTON_CAPS
        {
            public ushort UsagePage;
            public byte ReportID;
            public byte IsAlias;
            public ushort BitField;
            public ushort LinkCollection;
            public ushort LinkUsage;
            public ushort LinkUsagePage;
            public byte IsRange;
            public byte IsStringRange;
            public byte IsDesignatorRange;
            public byte IsAbsolute;
            public uint Reserved0, Reserved1, Reserved2, Reserved3, Reserved4, Reserved5, Reserved6, Reserved7, Reserved8, Reserved9;
            public ushort UsageMin, UsageMax;
            public ushort StringMin, StringMax;
            public ushort DesignatorMin, DesignatorMax;
            public ushort DataIndexMin, DataIndexMax;
        }

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagInitialize();

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagUninitialize();

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagSetFullscreenTransform(float magLevel, int xOffset, int yOffset);

        [DllImport("Magnification.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool MagSetFullscreenUseBitmapSmoothing([MarshalAs(UnmanagedType.Bool)] bool useSmoothing);

        [DllImport("user32.dll")]
        private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll", EntryPoint = "GetRawInputData")]
        private static extern uint GetRawInputDataBytes(IntPtr hRawInput, uint uiCommand, [Out] byte[] pData, ref uint pcbSize, uint cbSizeHeader);

        [DllImport("user32.dll")]
        private static extern uint GetRawInputDeviceList(IntPtr pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfo")]
        private static extern uint GetRawInputDeviceInfoStruct(IntPtr hDevice, uint uiCommand, ref RID_DEVICE_INFO pData, ref uint pcbSize);

        [DllImport("user32.dll", EntryPoint = "GetRawInputDeviceInfo")]
        private static extern uint GetRawInputDeviceInfoBytes(IntPtr hDevice, uint uiCommand, [Out] byte[] pData, ref uint pcbSize);

        [DllImport("hid.dll")]
        private static extern int HidP_GetCaps(byte[] PreparsedData, out HIDP_CAPS Capabilities);

        [DllImport("hid.dll")]
        private static extern int HidP_GetValueCaps(int ReportType, [Out] HIDP_VALUE_CAPS[] ValueCaps, ref ushort ValueCapsLength, byte[] PreparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetButtonCaps(int ReportType, [Out] HIDP_BUTTON_CAPS[] ButtonCaps, ref ushort ButtonCapsLength, byte[] PreparsedData);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsageValue(int ReportType, ushort UsagePage, ushort LinkCollection, ushort Usage, out uint UsageValue, byte[] PreparsedData, byte[] Report, uint ReportLength);

        [DllImport("hid.dll")]
        private static extern int HidP_GetUsages(int ReportType, ushort UsagePage, ushort LinkCollection, [Out] ushort[] UsageList, ref uint UsageLength, byte[] PreparsedData, byte[] Report, uint ReportLength);

        #endregion
    }
}
