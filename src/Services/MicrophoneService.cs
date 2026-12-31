using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace OrbitLauncher.Services
{
    public sealed class AudioInputDeviceInfo
    {
        public int WaveInIndex { get; set; }
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDefault { get; set; }
        public bool IsSystemMuted { get; set; }
    }

    public sealed class AudioMixSession : IDisposable
    {
        private readonly bool _captureMic;
        private readonly bool _captureSystemAudio;
        private readonly int _waveInIndex;
        private readonly Action<byte[], int> _onMixedPcmChunk;

        private volatile bool _isRunning;
        private volatile bool _isPaused;
        private volatile bool _isMicMuted;
        private volatile float _currentMicLevel;

        private IntPtr _hWaveIn;
        private WaveInProcDelegate _waveCallback;
        private readonly List<WaveBufferSlot> _waveSlots = new List<WaveBufferSlot>();
        private readonly object _audioBufferLock = new object();
        private readonly List<short> _micPendingSamples = new List<short>();
        private readonly List<short> _loopbackPendingSamples = new List<short>();

        private Thread _mixThread;
        private Thread _loopbackThread;

        private sealed class WaveBufferSlot
        {
            public IntPtr HeaderPtr;
            public GCHandle BufferHandle;
            public byte[] Buffer;
        }

        public AudioMixSession(int waveInIndex, bool captureMic, bool captureSystemAudio, bool initialMicMuted, Action<byte[], int> onMixedPcmChunk)
        {
            _waveInIndex = waveInIndex;
            _captureMic = captureMic;
            _captureSystemAudio = captureSystemAudio;
            _isMicMuted = initialMicMuted;
            _onMixedPcmChunk = onMixedPcmChunk;
        }

        public bool IsMicMuted
        {
            get { return _isMicMuted; }
            set
            {
                _isMicMuted = value;
                if (value) _currentMicLevel = 0f;
            }
        }

        public bool IsPaused
        {
            get { return _isPaused; }
            set { _isPaused = value; }
        }

        public float CurrentMicLevel
        {
            get { return _isMicMuted ? 0f : _currentMicLevel; }
        }

        public bool Start()
        {
            if (_isRunning) return true;
            _isRunning = true;

            if (_captureMic)
            {
                TryStartWaveIn(_waveInIndex);
            }

            if (_captureSystemAudio)
            {
                _loopbackThread = new Thread(LoopbackWorker);
                _loopbackThread.IsBackground = true;
                _loopbackThread.SetApartmentState(ApartmentState.MTA);
                _loopbackThread.Start();
            }

            _mixThread = new Thread(MixWorker);
            _mixThread.IsBackground = true;
            _mixThread.SetApartmentState(ApartmentState.MTA);
            _mixThread.Start();
            return true;
        }

        private void TryStartWaveIn(int deviceIndex)
        {
            try
            {
                uint count = waveInGetNumDevs();
                if (count == 0) return;

                int chosen = deviceIndex >= 0 && deviceIndex < (int)count ? deviceIndex : -1;
                WAVEFORMATEX fmt = new WAVEFORMATEX
                {
                    wFormatTag = 1, // WAVE_FORMAT_PCM
                    nChannels = 2,
                    nSamplesPerSec = 48000,
                    nAvgBytesPerSec = 192000,
                    nBlockAlign = 4,
                    wBitsPerSample = 16,
                    cbSize = 0
                };

                _waveCallback = OnWaveInMessage;
                IntPtr hWave;
                uint res = waveInOpen(out hWave, (uint)chosen, ref fmt, _waveCallback, IntPtr.Zero, CALLBACK_FUNCTION);
                if (res != 0 && chosen != -1)
                {
                    res = waveInOpen(out hWave, unchecked((uint)-1), ref fmt, _waveCallback, IntPtr.Zero, CALLBACK_FUNCTION);
                }
                if (res != 0 || hWave == IntPtr.Zero) return;

                _hWaveIn = hWave;

                // 4 rolling 20ms buffers (48000 * 4 * 0.02 = 3840 bytes)
                const int bufBytes = 3840;
                int hdrSize = Marshal.SizeOf(typeof(WAVEHDR));
                for (int i = 0; i < 4; i++)
                {
                    byte[] raw = new byte[bufBytes];
                    GCHandle handle = GCHandle.Alloc(raw, GCHandleType.Pinned);
                    IntPtr hdrPtr = Marshal.AllocHGlobal(hdrSize);
                    WAVEHDR hdr = new WAVEHDR
                    {
                        lpData = handle.AddrOfPinnedObject(),
                        dwBufferLength = (uint)bufBytes,
                        dwFlags = 0,
                        dwLoops = 0
                    };
                    Marshal.StructureToPtr(hdr, hdrPtr, false);
                    if (waveInPrepareHeader(_hWaveIn, hdrPtr, (uint)hdrSize) == 0 &&
                        waveInAddBuffer(_hWaveIn, hdrPtr, (uint)hdrSize) == 0)
                    {
                        _waveSlots.Add(new WaveBufferSlot
                        {
                            HeaderPtr = hdrPtr,
                            BufferHandle = handle,
                            Buffer = raw
                        });
                    }
                    else
                    {
                        Marshal.FreeHGlobal(hdrPtr);
                        handle.Free();
                    }
                }

                if (_waveSlots.Count > 0)
                {
                    waveInStart(_hWaveIn);
                }
            }
            catch
            {
            }
        }

        private void OnWaveInMessage(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2)
        {
            if (uMsg != WIM_DATA || dwParam1 == IntPtr.Zero) return;

            WAVEHDR hdr = (WAVEHDR)Marshal.PtrToStructure(dwParam1, typeof(WAVEHDR));
            int bytes = (int)hdr.dwBytesRecorded;

            if (_isRunning && bytes > 0)
            {
                WaveBufferSlot matched = null;
                for (int i = 0; i < _waveSlots.Count; i++)
                {
                    if (_waveSlots[i].HeaderPtr == dwParam1)
                    {
                        matched = _waveSlots[i];
                        break;
                    }
                }

                if (matched != null && !_isPaused)
                {
                    int sampleCount = bytes / 2;
                    float peak = 0f;
                    bool muted = _isMicMuted;

                    lock (_audioBufferLock)
                    {
                        if (_micPendingSamples.Count > 48000 * 2)
                        {
                            _micPendingSamples.RemoveRange(0, _micPendingSamples.Count - 48000);
                        }

                        for (int i = 0; i < sampleCount; i++)
                        {
                            short s = (short)(matched.Buffer[i * 2] | (matched.Buffer[i * 2 + 1] << 8));
                            float absVal = Math.Abs(s / 32768f);
                            if (absVal > peak) peak = absVal;
                            _micPendingSamples.Add(muted ? (short)0 : s);
                        }
                    }

                    _currentMicLevel = muted ? 0f : Math.Min(1f, peak * 1.4f);
                }
                else
                {
                    _currentMicLevel = 0f;
                }
            }

            if (_isRunning && _hWaveIn != IntPtr.Zero)
            {
                try
                {
                    waveInAddBuffer(_hWaveIn, dwParam1, (uint)Marshal.SizeOf(typeof(WAVEHDR)));
                }
                catch
                {
                }
            }
        }

        private void LoopbackWorker()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            IAudioClient client = null;
            IAudioCaptureClient capture = null;
            IntPtr mixFmtPtr = IntPtr.Zero;

            try
            {
                enumerator = MicrophoneService.CreateEnumerator();
                if (enumerator == null) return;
                if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null) return;

                Guid iidClient = typeof(IAudioClient).GUID;
                object clientObj;
                if (device.Activate(ref iidClient, 23, IntPtr.Zero, out clientObj) != 0) return;
                client = clientObj as IAudioClient;
                if (client == null) return;

                if (client.GetMixFormat(out mixFmtPtr) != 0 || mixFmtPtr == IntPtr.Zero) return;
                WAVEFORMATEX mixFmt = (WAVEFORMATEX)Marshal.PtrToStructure(mixFmtPtr, typeof(WAVEFORMATEX));
                int srcRate = (int)mixFmt.nSamplesPerSec;
                int srcChannels = Math.Max(1, (int)mixFmt.nChannels);
                bool isFloat = mixFmt.wFormatTag == 3 || mixFmt.wFormatTag == 0xFFFE;
                int bits = mixFmt.wBitsPerSample;

                const uint AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
                if (client.Initialize(0, AUDCLNT_STREAMFLAGS_LOOPBACK, 10000000L, 0, mixFmtPtr, IntPtr.Zero) != 0) return;

                Guid iidCap = typeof(IAudioCaptureClient).GUID;
                object capObj;
                if (client.GetService(ref iidCap, out capObj) != 0) return;
                capture = capObj as IAudioCaptureClient;
                if (capture == null) return;

                if (client.Start() != 0) return;

                while (_isRunning)
                {
                    uint packetLen = 0;
                    if (capture.GetNextPacketSize(out packetLen) != 0) break;

                    if (packetLen == 0)
                    {
                        Thread.Sleep(10);
                        continue;
                    }

                    while (packetLen > 0 && _isRunning)
                    {
                        IntPtr dataPtr;
                        uint frames;
                        uint flags;
                        ulong devPos, qpcPos;
                        if (capture.GetBuffer(out dataPtr, out frames, out flags, out devPos, out qpcPos) != 0) break;

                        try
                        {
                            if (!_isPaused && frames > 0)
                            {
                                bool silent = (flags & 0x2) != 0 || dataPtr == IntPtr.Zero;
                                AppendLoopbackFrames(dataPtr, (int)frames, srcRate, srcChannels, bits, isFloat, silent);
                            }
                        }
                        finally
                        {
                            capture.ReleaseBuffer(frames);
                        }

                        if (capture.GetNextPacketSize(out packetLen) != 0) break;
                    }
                }

                client.Stop();
            }
            catch
            {
            }
            finally
            {
                if (mixFmtPtr != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFmtPtr);
                if (capture != null) Marshal.ReleaseComObject(capture);
                if (client != null) Marshal.ReleaseComObject(client);
                if (device != null) Marshal.ReleaseComObject(device);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        private void AppendLoopbackFrames(IntPtr dataPtr, int frames, int srcRate, int srcChannels, int bits, bool isFloat, bool silent)
        {
            int dstFrames = srcRate == 48000
                ? frames
                : Math.Max(1, (int)Math.Round(frames * (48000.0 / Math.Max(8000, srcRate))));

            short[] outStereo = new short[dstFrames * 2];
            if (!silent)
            {
                int bytesPerFrame = srcChannels * Math.Max(1, bits / 8);
                byte[] raw = new byte[frames * bytesPerFrame];
                Marshal.Copy(dataPtr, raw, 0, raw.Length);

                for (int d = 0; d < dstFrames; d++)
                {
                    int sFrame = srcRate == 48000
                        ? d
                        : Math.Min(frames - 1, (int)((long)d * frames / dstFrames));

                    float left = ReadNormalizedSample(raw, sFrame * bytesPerFrame, bits, isFloat);
                    float right = srcChannels > 1
                        ? ReadNormalizedSample(raw, sFrame * bytesPerFrame + (bits / 8), bits, isFloat)
                        : left;

                    outStereo[d * 2] = ClampInt16((int)(left * 32767f));
                    outStereo[d * 2 + 1] = ClampInt16((int)(right * 32767f));
                }
            }

            lock (_audioBufferLock)
            {
                if (_loopbackPendingSamples.Count > 48000 * 2)
                {
                    _loopbackPendingSamples.RemoveRange(0, _loopbackPendingSamples.Count - 48000);
                }
                _loopbackPendingSamples.AddRange(outStereo);
            }
        }

        private static float ReadNormalizedSample(byte[] raw, int offset, int bits, bool isFloat)
        {
            if (offset + (bits / 8) > raw.Length) return 0f;
            if (bits == 32 && isFloat)
            {
                return BitConverter.ToSingle(raw, offset);
            }
            if (bits == 16)
            {
                return BitConverter.ToInt16(raw, offset) / 32768f;
            }
            if (bits == 32)
            {
                return BitConverter.ToInt32(raw, offset) / 2147483648f;
            }
            return 0f;
        }

        private void MixWorker()
        {
            // Emit consistent 20ms stereo 48kHz chunks (960 frames = 1920 shorts = 3840 bytes)
            const int chunkSamples = 1920;
            const int chunkBytes = chunkSamples * 2;
            byte[] outBytes = new byte[chunkBytes];

            while (_isRunning)
            {
                Thread.Sleep(18);
                if (!_isRunning) break;
                if (_isPaused) continue;

                Array.Clear(outBytes, 0, outBytes.Length);
                bool emit = false;

                lock (_audioBufferLock)
                {
                    int micAvail = _micPendingSamples.Count;
                    int sysAvail = _loopbackPendingSamples.Count;

                    int micTake = Math.Min(chunkSamples, micAvail);
                    int sysTake = Math.Min(chunkSamples, sysAvail);

                    if (micTake >= chunkSamples || sysTake >= chunkSamples || (_captureMic && !_captureSystemAudio && _hWaveIn == IntPtr.Zero))
                    {
                        for (int i = 0; i < chunkSamples; i++)
                        {
                            int sum = 0;
                            if (i < micTake) sum += _micPendingSamples[i];
                            if (i < sysTake) sum += _loopbackPendingSamples[i];
                            short mixed = ClampInt16(sum);
                            outBytes[i * 2] = (byte)(mixed & 0xFF);
                            outBytes[i * 2 + 1] = (byte)((mixed >> 8) & 0xFF);
                        }
                        if (micTake > 0) _micPendingSamples.RemoveRange(0, micTake);
                        if (sysTake > 0) _loopbackPendingSamples.RemoveRange(0, sysTake);
                        emit = true;
                    }
                }

                if (emit && _onMixedPcmChunk != null)
                {
                    _onMixedPcmChunk(outBytes, chunkBytes);
                }
            }
        }

        private static short ClampInt16(int v)
        {
            if (v > 32767) return 32767;
            if (v < -32768) return -32768;
            return (short)v;
        }

        public void Dispose()
        {
            if (!_isRunning && _hWaveIn == IntPtr.Zero) return;
            _isRunning = false;

            try
            {
                if (_mixThread != null && _mixThread.IsAlive) _mixThread.Join(350);
                if (_loopbackThread != null && _loopbackThread.IsAlive) _loopbackThread.Join(350);
            }
            catch
            {
            }

            if (_hWaveIn != IntPtr.Zero)
            {
                try { waveInStop(_hWaveIn); } catch { }
                try { waveInReset(_hWaveIn); } catch { }
                uint hdrSize = (uint)Marshal.SizeOf(typeof(WAVEHDR));
                for (int i = 0; i < _waveSlots.Count; i++)
                {
                    WaveBufferSlot slot = _waveSlots[i];
                    try { waveInUnprepareHeader(_hWaveIn, slot.HeaderPtr, hdrSize); } catch { }
                    try { if (slot.BufferHandle.IsAllocated) slot.BufferHandle.Free(); } catch { }
                    try { if (slot.HeaderPtr != IntPtr.Zero) Marshal.FreeHGlobal(slot.HeaderPtr); } catch { }
                }
                _waveSlots.Clear();
                try { waveInClose(_hWaveIn); } catch { }
                _hWaveIn = IntPtr.Zero;
            }
        }

        #region WinMM & CoreAudio P/Invoke

        private const uint CALLBACK_FUNCTION = 0x00030000;
        private const uint WIM_DATA = 0x03C0;

        private delegate void WaveInProcDelegate(IntPtr hwi, uint uMsg, IntPtr dwInstance, IntPtr dwParam1, IntPtr dwParam2);

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEFORMATEX
        {
            public ushort wFormatTag;
            public ushort nChannels;
            public uint nSamplesPerSec;
            public uint nAvgBytesPerSec;
            public ushort nBlockAlign;
            public ushort wBitsPerSample;
            public ushort cbSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WAVEHDR
        {
            public IntPtr lpData;
            public uint dwBufferLength;
            public uint dwBytesRecorded;
            public IntPtr dwUser;
            public uint dwFlags;
            public uint dwLoops;
            public IntPtr lpNext;
            public IntPtr reserved;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll")]
        private static extern uint waveInOpen(out IntPtr phwi, uint uDeviceID, ref WAVEFORMATEX lpFormat, WaveInProcDelegate dwCallback, IntPtr dwInstance, uint fdwOpen);

        [DllImport("winmm.dll")]
        private static extern uint waveInPrepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInUnprepareHeader(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInAddBuffer(IntPtr hwi, IntPtr pwh, uint cbwh);

        [DllImport("winmm.dll")]
        private static extern uint waveInStart(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInStop(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInReset(IntPtr hwi);

        [DllImport("winmm.dll")]
        private static extern uint waveInClose(IntPtr hwi);

        #endregion
    }

    /// <summary>
    /// Discovers microphone capture devices, reads real-time CoreAudio input peak meters,
    /// and reads or toggles Windows default microphone hardware mute cleanly.
    /// </summary>
    public static class MicrophoneService
    {
        private static readonly Guid ClsidMmDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static readonly Guid IidIAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
        private static readonly Guid IidIAudioMeterInformation = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");

        private static readonly PROPERTYKEY PkeyDeviceFriendlyName = new PROPERTYKEY
        {
            fmtid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
            pid = 14
        };

        internal static IMMDeviceEnumerator CreateEnumerator()
        {
            Type t = Type.GetTypeFromCLSID(ClsidMmDeviceEnumerator, false);
            if (t == null) return null;
            return Activator.CreateInstance(t) as IMMDeviceEnumerator;
        }

        public static List<AudioInputDeviceInfo> EnumerateMicrophones()
        {
            List<AudioInputDeviceInfo> list = new List<AudioInputDeviceInfo>();
            uint waveCount = waveInGetNumDevs();
            int capSize = Marshal.SizeOf(typeof(WAVEINCAPSW));

            string defaultName = GetDefaultCaptureDeviceName();
            bool defaultMuted = IsSystemMicMuted();

            for (int i = 0; i < (int)waveCount; i++)
            {
                WAVEINCAPSW caps = new WAVEINCAPSW();
                if (waveInGetDevCaps((IntPtr)i, ref caps, (uint)capSize) == 0)
                {
                    string name = (caps.szPname ?? string.Empty).Trim();
                    bool isDef = i == 0 || (!string.IsNullOrEmpty(defaultName) &&
                        defaultName.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0);
                    list.Add(new AudioInputDeviceInfo
                    {
                        WaveInIndex = i,
                        Id = "wavein:" + i,
                        Name = string.IsNullOrEmpty(name) ? ("Microphone " + (i + 1)) : name,
                        IsDefault = isDef,
                        IsSystemMuted = isDef && defaultMuted
                    });
                }
            }

            if (list.Count == 0 && !string.IsNullOrEmpty(defaultName))
            {
                list.Add(new AudioInputDeviceInfo
                {
                    WaveInIndex = -1,
                    Id = "default",
                    Name = defaultName,
                    IsDefault = true,
                    IsSystemMuted = defaultMuted
                });
            }

            return list;
        }

        public static string GetDefaultCaptureDeviceName()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice dev = null;
            IPropertyStore props = null;
            PROPVARIANT pv = new PROPVARIANT();
            try
            {
                enumerator = CreateEnumerator();
                if (enumerator == null) return string.Empty;
                // eCapture = 1, eConsole = 0
                if (enumerator.GetDefaultAudioEndpoint(1, 0, out dev) != 0 || dev == null) return string.Empty;
                if (dev.OpenPropertyStore(0, out props) != 0 || props == null) return string.Empty;
                PROPERTYKEY pk = PkeyDeviceFriendlyName;
                if (props.GetValue(ref pk, out pv) == 0 && pv.vt == 31 && pv.ptr != IntPtr.Zero)
                {
                    return Marshal.PtrToStringUni(pv.ptr) ?? string.Empty;
                }
                return string.Empty;
            }
            catch
            {
                return string.Empty;
            }
            finally
            {
                PropVariantClear(ref pv);
                if (props != null) Marshal.ReleaseComObject(props);
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        public static bool IsSystemMicMuted()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice dev = null;
            object volObj = null;
            try
            {
                enumerator = CreateEnumerator();
                if (enumerator == null) return false;
                if (enumerator.GetDefaultAudioEndpoint(1, 0, out dev) != 0 || dev == null) return false;
                Guid iid = IidIAudioEndpointVolume;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out volObj) != 0 || volObj == null) return false;
                IAudioEndpointVolume vol = volObj as IAudioEndpointVolume;
                if (vol == null) return false;
                bool muted;
                if (vol.GetMute(out muted) == 0)
                {
                    return muted;
                }
                return false;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (volObj != null) Marshal.ReleaseComObject(volObj);
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        public static bool SetSystemMicMuted(bool mute)
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice dev = null;
            object volObj = null;
            try
            {
                enumerator = CreateEnumerator();
                if (enumerator == null) return false;
                if (enumerator.GetDefaultAudioEndpoint(1, 0, out dev) != 0 || dev == null) return false;
                Guid iid = IidIAudioEndpointVolume;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out volObj) != 0 || volObj == null) return false;
                IAudioEndpointVolume vol = volObj as IAudioEndpointVolume;
                if (vol == null) return false;
                return vol.SetMute(mute, IntPtr.Zero) == 0;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (volObj != null) Marshal.ReleaseComObject(volObj);
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        public static float ReadSystemMicPeakLevel()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDevice dev = null;
            object meterObj = null;
            try
            {
                enumerator = CreateEnumerator();
                if (enumerator == null) return 0f;
                if (enumerator.GetDefaultAudioEndpoint(1, 0, out dev) != 0 || dev == null) return 0f;
                Guid iid = IidIAudioMeterInformation;
                if (dev.Activate(ref iid, 23, IntPtr.Zero, out meterObj) != 0 || meterObj == null) return 0f;
                IAudioMeterInformation meter = meterObj as IAudioMeterInformation;
                if (meter == null) return 0f;
                float peak;
                if (meter.GetPeakValue(out peak) == 0)
                {
                    return Math.Max(0f, Math.Min(1f, peak * 1.4f));
                }
                return 0f;
            }
            catch
            {
                return 0f;
            }
            finally
            {
                if (meterObj != null) Marshal.ReleaseComObject(meterObj);
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (enumerator != null) Marshal.ReleaseComObject(enumerator);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WAVEINCAPSW
        {
            public ushort wMid;
            public ushort wPid;
            public uint vDriverVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string szPname;
            public uint dwFormats;
            public ushort wChannels;
            public ushort wReserved1;
        }

        [DllImport("winmm.dll")]
        private static extern uint waveInGetNumDevs();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern uint waveInGetDevCaps(IntPtr uDeviceID, ref WAVEINCAPSW pwic, uint cbwic);

        [DllImport("ole32.dll")]
        private static extern int PropVariantClear(ref PROPVARIANT pvar);
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PROPVARIANT
    {
        public ushort vt;
        public ushort wReserved1;
        public ushort wReserved2;
        public ushort wReserved3;
        public IntPtr ptr;
        public IntPtr ptr2;
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr pClient);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr pClient);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IPropertyStore ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out uint pdwState);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    internal interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint cProps);
        [PreserveSig] int GetAt(uint iProp, out PROPERTYKEY pkey);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
        [PreserveSig] int GetChannelCount(out uint pnChannelCount);
        [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, IntPtr pguidEventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, IntPtr pguidEventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
        [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, IntPtr pguidEventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, IntPtr pguidEventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, IntPtr pguidEventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    internal interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
        [PreserveSig] int GetMeteringChannelCount(out uint pnChannels);
        [PreserveSig] int GetChannelsPeakValues(uint u32ChannelCount, IntPtr afPeakValues);
        [PreserveSig] int QueryHardwareSupport(out uint pdwHardwareSupportMask);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    internal interface IAudioClient
    {
        [PreserveSig] int Initialize(int ShareMode, uint StreamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr AudioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int ShareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317")]
    internal interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint NumFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }
}
