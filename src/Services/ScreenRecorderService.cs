using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using OrbitLauncher.Interop;

namespace OrbitLauncher.Services
{
    public enum CaptureTargetKind
    {
        SingleWindow = 0,
        FullScreen = 1
    }

    public enum RecordingQualityPreset
    {
        Standard = 0,
        High = 1,
        Compact = 2
    }

    public sealed class MonitorCaptureOption
    {
        public int Index { get; set; }
        public string DeviceName { get; set; }
        public string DisplayLabel { get; set; }
        public Rectangle Bounds { get; set; }
    }

    public sealed class CaptureOptions
    {
        public CaptureTargetKind TargetKind { get; set; }
        public IntPtr LockedWindowHandle { get; set; }
        public string LockedWindowTitle { get; set; }
        public Rectangle MonitorBounds { get; set; }
        public RecordingQualityPreset Quality { get; set; }
        public bool CaptureMic { get; set; }
        public bool StartMicMuted { get; set; }
        public bool CaptureSystemAudio { get; set; }
        public int WaveInDeviceIndex { get; set; }
        public string OutputFilePath { get; set; }
    }

    public sealed class CaptureStopResult
    {
        public bool Success { get; set; }
        public string OutputFilePath { get; set; }
        public long FileSizeBytes { get; set; }
        public TimeSpan Duration { get; set; }
        public string ErrorMessage { get; set; }
    }

    public sealed class FrameCapturedEventArgs : EventArgs
    {
        public byte[] TopDownBgraPixels { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool TargetMinimized { get; set; }
        public bool TargetClosed { get; set; }
    }

    /// <summary>
    /// Captures a single locked application window (unaffected by switching focus or overlapping apps)
    /// or full monitor display, streams live frames to an optional Share Stage preview, and encodes
    /// H.264/AAC MP4 video via Windows Media Foundation IMFSinkWriter.
    /// </summary>
    public sealed class ScreenCaptureSession : IDisposable
    {
        private readonly CaptureOptions _options;
        private readonly bool _recordToFile;

        private Thread _captureThread;
        private Thread _initThread;
        private volatile bool _isRunning;
        private volatile bool _isPaused;
        private volatile bool _isStopping;
        private volatile bool _writerReady;
        private volatile bool _initFailed;
        private volatile bool _targetMinimized;
        private volatile bool _targetClosed;

        private readonly object _writerLock = new object();
        private readonly object _pauseLock = new object();
        private readonly Stopwatch _clock = new Stopwatch();
        private long _pausedAccumulatedTicks;
        private long _pauseStartedTicks;

        private readonly List<PendingFrame> _pendingFrames = new List<PendingFrame>();
        private readonly List<byte[]> _pendingAudioChunks = new List<byte[]>();

        private sealed class PendingFrame
        {
            public byte[] Pixels;
            public long TimestampHns;
            public long DurationHns;
        }

        private IMFSinkWriter _sinkWriter;
        private uint _videoStreamIndex;
        private uint _audioStreamIndex;
        private bool _hasAudioStream;
        private bool _mfStarted;
        private long _lastVideoHns = -1;
        private long _lastAudioHns = 0;

        private AudioMixSession _audioSession;
        private int _videoW;
        private int _videoH;
        private int _fps = 30;
        private uint _bitrate = 6000000;
        private string _lastError = string.Empty;

        public event EventHandler<FrameCapturedEventArgs> FrameCaptured;
        public event EventHandler<string> ErrorOccurred;

        public ScreenCaptureSession(CaptureOptions options, bool recordToFile)
        {
            _options = options ?? new CaptureOptions();
            _recordToFile = recordToFile;
        }

        public bool IsRecordingToFile { get { return _recordToFile; } }
        public bool IsRunning { get { return _isRunning; } }
        public bool IsPaused { get { return _isPaused; } }
        public bool IsTargetMinimized { get { return _targetMinimized; } }
        public bool IsTargetClosed { get { return _targetClosed; } }
        public string OutputFilePath { get { return _options.OutputFilePath; } }
        public string LockedLabel
        {
            get
            {
                if (_options.TargetKind == CaptureTargetKind.SingleWindow)
                {
                    return string.IsNullOrWhiteSpace(_options.LockedWindowTitle)
                        ? "Locked Application"
                        : _options.LockedWindowTitle;
                }
                return "Full Screen";
            }
        }

        public bool IsMicMuted
        {
            get { return _audioSession != null ? _audioSession.IsMicMuted : _options.StartMicMuted; }
            set
            {
                _options.StartMicMuted = value;
                if (_audioSession != null)
                {
                    _audioSession.IsMicMuted = value;
                }
            }
        }

        public float CurrentMicLevel
        {
            get { return _audioSession != null ? _audioSession.CurrentMicLevel : 0f; }
        }

        public TimeSpan Elapsed
        {
            get
            {
                lock (_pauseLock)
                {
                    if (!_clock.IsRunning && _pausedAccumulatedTicks == 0) return TimeSpan.Zero;
                    long now = _clock.ElapsedTicks;
                    long extraPause = _isPaused && _pauseStartedTicks > 0 ? (now - _pauseStartedTicks) : 0;
                    long activeTicks = Math.Max(0, now - _pausedAccumulatedTicks - extraPause);
                    return TimeSpan.FromTicks((long)(activeTicks * (10000000.0 / Stopwatch.Frequency)));
                }
            }
        }

        public bool Start(out string errorMessage)
        {
            errorMessage = string.Empty;
            if (_isRunning) return true;

            DetermineDimensionsAndRate();

            if (_recordToFile)
            {
                if (string.IsNullOrWhiteSpace(_options.OutputFilePath))
                {
                    _options.OutputFilePath = ScreenRecorderService.BuildCaptureFilePath(
                        _options.TargetKind == CaptureTargetKind.SingleWindow ? _options.LockedWindowTitle : "Screen",
                        ".mp4");
                }

                string dir = Path.GetDirectoryName(_options.OutputFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(_options.OutputFilePath))
                {
                    try { File.Delete(_options.OutputFilePath); } catch { }
                }
            }

            _isRunning = true;
            _isPaused = false;
            _isStopping = false;
            _writerReady = !_recordToFile;
            _initFailed = false;
            _pendingFrames.Clear();
            _pendingAudioChunks.Clear();
            _pausedAccumulatedTicks = 0;
            _pauseStartedTicks = 0;
            _lastVideoHns = -1;
            _lastAudioHns = 0;
            _clock.Restart();

            if (_recordToFile && (_options.CaptureMic || _options.CaptureSystemAudio))
            {
                _audioSession = new AudioMixSession(
                    _options.WaveInDeviceIndex,
                    _options.CaptureMic,
                    _options.CaptureSystemAudio,
                    _options.StartMicMuted,
                    OnMixedAudioChunk);
            }

            // Capture Frame 0 + live cursor immediately (< 30ms) while Media Foundation warms up in parallel!
            _captureThread = new Thread(CaptureLoop);
            _captureThread.IsBackground = true;
            _captureThread.SetApartmentState(ApartmentState.MTA);
            _captureThread.Priority = ThreadPriority.AboveNormal;
            _captureThread.Start();

            if (_recordToFile)
            {
                if (_audioSession != null)
                {
                    _audioSession.Start();
                }

                _initThread = new Thread(InitializeRecordingPipelineWorker);
                _initThread.IsBackground = true;
                _initThread.SetApartmentState(ApartmentState.MTA);
                _initThread.Start();
            }

            return true;
        }

        private void InitializeRecordingPipelineWorker()
        {
            string err;
            bool ok = InitializeSinkWriter(out err);
            if (!ok)
            {
                _lastError = string.IsNullOrWhiteSpace(err) ? "Could not initialize video writer." : err;
                _initFailed = true;
                _writerReady = false;
                RunOnMta(delegate
                {
                    lock (_writerLock)
                    {
                        CleanupMediaFoundation();
                    }
                });
                EventHandler<string> errHandler = ErrorOccurred;
                if (errHandler != null) errHandler(this, _lastError);
                return;
            }

            _writerReady = true;
        }

        public void SetPaused(bool paused)
        {
            if (!_isRunning || _isPaused == paused) return;

            lock (_pauseLock)
            {
                if (_isPaused == paused) return;
                if (paused)
                {
                    _pauseStartedTicks = _clock.ElapsedTicks;
                    _isPaused = true;
                }
                else
                {
                    if (_pauseStartedTicks > 0)
                    {
                        _pausedAccumulatedTicks += Math.Max(0, _clock.ElapsedTicks - _pauseStartedTicks);
                    }
                    _pauseStartedTicks = 0;
                    _isPaused = false;
                }
            }

            if (_audioSession != null)
            {
                _audioSession.IsPaused = paused;
            }
        }

        public CaptureStopResult Stop()
        {
            CaptureStopResult result = new CaptureStopResult
            {
                OutputFilePath = _options.OutputFilePath,
                Duration = Elapsed
            };

            if (!_isRunning && _sinkWriter == null)
            {
                result.Success = true;
                return result;
            }

            _isStopping = true;
            _isRunning = false;

            if (_audioSession != null)
            {
                try { _audioSession.Dispose(); } catch { }
                _audioSession = null;
            }

            try
            {
                if (_captureThread != null && _captureThread.IsAlive)
                {
                    _captureThread.Join(3000);
                }
                if (_initThread != null && _initThread.IsAlive)
                {
                    _initThread.Join(4000);
                }
            }
            catch
            {
            }

            _clock.Stop();

            if (_recordToFile)
            {
                RunOnMta(delegate
                {
                    lock (_writerLock)
                    {
                        if (_sinkWriter != null && _writerReady && !_initFailed)
                        {
                            FlushPendingMediaLocked();
                        }
                        _pendingFrames.Clear();
                        _pendingAudioChunks.Clear();

                        if (_sinkWriter != null)
                        {
                            try
                            {
                                int hr = _sinkWriter.Finalize();
                                if (hr < 0 && string.IsNullOrEmpty(_lastError))
                                {
                                    _lastError = "Media Foundation Finalize failed (0x" + hr.ToString("X8") + ").";
                                }
                            }
                            catch (Exception ex)
                            {
                                _lastError = ex.Message;
                            }
                        }
                        CleanupMediaFoundation();
                    }
                });

                if (!string.IsNullOrEmpty(_options.OutputFilePath) && File.Exists(_options.OutputFilePath))
                {
                    FileInfo fi = new FileInfo(_options.OutputFilePath);
                    result.FileSizeBytes = fi.Length;
                    result.Success = fi.Length > 0 && string.IsNullOrEmpty(_lastError);
                }
                else
                {
                    result.Success = false;
                }

                if (!result.Success && string.IsNullOrEmpty(_lastError))
                {
                    _lastError = "No video output file was created.";
                }
                result.ErrorMessage = _lastError;
            }
            else
            {
                result.Success = true;
            }

            return result;
        }

        public void Dispose()
        {
            Stop();
        }

        private void DetermineDimensionsAndRate()
        {
            int maxDimW = 1920;
            int maxDimH = 1080;

            if (_options.Quality == RecordingQualityPreset.High)
            {
                _fps = 30;
                _bitrate = 10000000;
                maxDimW = 2560;
                maxDimH = 1440;
            }
            else if (_options.Quality == RecordingQualityPreset.Compact)
            {
                _fps = 24;
                _bitrate = 3500000;
                maxDimW = 1280;
                maxDimH = 720;
            }
            else
            {
                _fps = 30;
                _bitrate = 6000000;
                maxDimW = 1920;
                maxDimH = 1080;
            }

            int srcW = 1280;
            int srcH = 720;

            if (_options.TargetKind == CaptureTargetKind.SingleWindow && _options.LockedWindowHandle != IntPtr.Zero)
            {
                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(_options.LockedWindowHandle, out r))
                {
                    srcW = Math.Max(64, r.Right - r.Left);
                    srcH = Math.Max(64, r.Bottom - r.Top);
                }
            }
            else if (_options.MonitorBounds.Width > 0 && _options.MonitorBounds.Height > 0)
            {
                srcW = _options.MonitorBounds.Width;
                srcH = _options.MonitorBounds.Height;
            }
            else
            {
                Rectangle primary = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1920, 1080);
                srcW = primary.Width;
                srcH = primary.Height;
                _options.MonitorBounds = primary;
            }

            double scale = Math.Min(1.0, Math.Min((double)maxDimW / srcW, (double)maxDimH / srcH));
            int w = Math.Max(64, (int)Math.Round(srcW * scale));
            int h = Math.Max(64, (int)Math.Round(srcH * scale));

            // H.264 strictly requires even width and height.
            w &= ~1;
            h &= ~1;
            if (w < 64) w = 64;
            if (h < 64) h = 64;

            _videoW = w;
            _videoH = h;
        }

        private bool InitializeSinkWriterOnMta(out string errorMessage)
        {
            string localErr = string.Empty;
            bool ok = false;
            RunOnMta(delegate
            {
                ok = InitializeSinkWriter(out localErr);
            });
            errorMessage = localErr;
            return ok;
        }

        private static void RunOnMta(Action action)
        {
            if (action == null) return;
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
            {
                action();
                return;
            }
            Exception err = null;
            Thread t = new Thread(delegate()
            {
                try { action(); }
                catch (Exception ex) { err = ex; }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            t.Join();
            if (err != null) throw err;
        }

        private bool InitializeSinkWriter(out string errorMessage)
        {
            errorMessage = string.Empty;
            IMFAttributes attrs = null;
            IMFMediaType vOut = null;
            IMFMediaType vIn = null;
            IMFMediaType aOut = null;
            IMFMediaType aIn = null;

            try
            {
                int hr = MFStartup(MF_VERSION, 0);
                if (hr < 0)
                {
                    errorMessage = "MFStartup failed (0x" + hr.ToString("X8") + ").";
                    return false;
                }
                _mfStarted = true;

                MFCreateAttributes(out attrs, 2);
                if (attrs != null)
                {
                    attrs.SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
                    attrs.SetUINT32(MF_SINK_WRITER_DISABLE_THROTTLING, 1);
                }

                hr = MFCreateSinkWriterFromURL(_options.OutputFilePath, IntPtr.Zero, attrs, out _sinkWriter);
                if (hr < 0 || _sinkWriter == null)
                {
                    errorMessage = "Could not create MP4 writer (0x" + hr.ToString("X8") + ").";
                    return false;
                }

                // 1. Video Stream (H.264 Output -> RGB32 Input)
                MFCreateMediaType(out vOut);
                vOut.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
                vOut.SetGUID(MF_MT_SUBTYPE, MFVideoFormat_H264);
                vOut.SetUINT32(MF_MT_AVG_BITRATE, _bitrate);
                vOut.SetUINT32(MF_MT_INTERLACE_MODE, 2);
                vOut.SetUINT64(MF_MT_FRAME_SIZE, PackUInt64(_videoW, _videoH));
                vOut.SetUINT64(MF_MT_FRAME_RATE, PackUInt64(_fps, 1));
                vOut.SetUINT64(MF_MT_PIXEL_ASPECT_RATIO, PackUInt64(1, 1));
                hr = _sinkWriter.AddStream(vOut, out _videoStreamIndex);
                if (hr < 0)
                {
                    errorMessage = "Could not configure H.264 stream (0x" + hr.ToString("X8") + ").";
                    return false;
                }

                MFCreateMediaType(out vIn);
                vIn.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
                vIn.SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
                vIn.SetUINT32(MF_MT_INTERLACE_MODE, 2);
                vIn.SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, 1);
                vIn.SetUINT64(MF_MT_FRAME_SIZE, PackUInt64(_videoW, _videoH));
                vIn.SetUINT64(MF_MT_FRAME_RATE, PackUInt64(_fps, 1));
                vIn.SetUINT64(MF_MT_PIXEL_ASPECT_RATIO, PackUInt64(1, 1));
                vIn.SetUINT32(MF_MT_DEFAULT_STRIDE, (uint)(_videoW * 4));
                hr = _sinkWriter.SetInputMediaType(_videoStreamIndex, vIn, IntPtr.Zero);
                if (hr < 0)
                {
                    errorMessage = "Could not set RGB32 video input type (0x" + hr.ToString("X8") + ").";
                    return false;
                }

                // 2. Optional Audio Stream (AAC Output -> 48kHz Stereo 16-bit PCM Input)
                if (_options.CaptureMic || _options.CaptureSystemAudio)
                {
                    MFCreateMediaType(out aOut);
                    aOut.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
                    aOut.SetGUID(MF_MT_SUBTYPE, MFAudioFormat_AAC);
                    aOut.SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                    aOut.SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, 48000);
                    aOut.SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2);
                    aOut.SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000);
                    int ahr = _sinkWriter.AddStream(aOut, out _audioStreamIndex);

                    if (ahr >= 0)
                    {
                        MFCreateMediaType(out aIn);
                        aIn.SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio);
                        aIn.SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM);
                        aIn.SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
                        aIn.SetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, 48000);
                        aIn.SetUINT32(MF_MT_AUDIO_NUM_CHANNELS, 2);
                        aIn.SetUINT32(MF_MT_AUDIO_BLOCK_ALIGNMENT, 4);
                        aIn.SetUINT32(MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 192000);
                        aIn.SetUINT32(MF_MT_ALL_SAMPLES_INDEPENDENT, 1);
                        ahr = _sinkWriter.SetInputMediaType(_audioStreamIndex, aIn, IntPtr.Zero);
                    }

                    _hasAudioStream = ahr >= 0;
                }

                hr = _sinkWriter.BeginWriting();
                if (hr < 0)
                {
                    errorMessage = "Could not start writing MP4 stream (0x" + hr.ToString("X8") + ").";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                return false;
            }
            finally
            {
                if (aIn != null) Marshal.ReleaseComObject(aIn);
                if (aOut != null) Marshal.ReleaseComObject(aOut);
                if (vIn != null) Marshal.ReleaseComObject(vIn);
                if (vOut != null) Marshal.ReleaseComObject(vOut);
                if (attrs != null) Marshal.ReleaseComObject(attrs);
            }
        }

        private void CaptureLoop()
        {
            long frameIntervalHns = 10000000L / Math.Max(1, _fps);
            double frameIntervalMs = 1000.0 / Math.Max(1, _fps);
            int stride = _videoW * 4;
            int totalBytes = stride * _videoH;

            byte[] cleanTopDownPixels = new byte[totalBytes];
            byte[] topDownPixels = new byte[totalBytes];
            byte[] bottomUpPixels = _recordToFile ? new byte[totalBytes] : null;
            byte[][] stageBuffers = new byte[2][];
            int stageToggle = 0;
            bool hasValidFrame = false;

            Bitmap outputCanvas = new Bitmap(_videoW, _videoH, PixelFormat.Format32bppRgb);
            Bitmap scratchWindowBmp = null;
            NativeMethods.RECT lastWinRect = new NativeMethods.RECT();
            Rectangle lastDstRect = new Rectangle(0, 0, _videoW, _videoH);

            try
            {
                long frameNumber = 0;

                while (_isRunning)
                {
                    long loopStartTicks = _clock.ElapsedTicks;

                    if (_isPaused)
                    {
                        Thread.Sleep(35);
                        continue;
                    }

                    long sampleTimeHns = GetActiveClockHns();
                    if (sampleTimeHns <= _lastVideoHns)
                    {
                        sampleTimeHns = _lastVideoHns + frameIntervalHns;
                    }

                    bool targetClosed = false;
                    bool targetMinimized = false;
                    bool capturedFresh = false;

                    if (_options.TargetKind == CaptureTargetKind.SingleWindow)
                    {
                        capturedFresh = CaptureLockedWindowIntoCanvas(
                            _options.LockedWindowHandle,
                            outputCanvas,
                            ref scratchWindowBmp,
                            ref lastWinRect,
                            ref lastDstRect,
                            out targetMinimized,
                            out targetClosed);
                    }
                    else
                    {
                        capturedFresh = CaptureFullMonitorIntoCanvas(_options.MonitorBounds, outputCanvas);
                    }

                    _targetMinimized = targetMinimized;
                    _targetClosed = targetClosed;

                    if (capturedFresh)
                    {
                        CopyCanvasToBgraBytes(outputCanvas, cleanTopDownPixels, stride, totalBytes);
                        hasValidFrame = true;
                    }
                    else if (hasValidFrame)
                    {
                        // Locked app minimized or transiently cloaked: restore clean cursor-free frame cleanly.
                        CopyBgraBytesToCanvas(cleanTopDownPixels, outputCanvas, stride, totalBytes);
                    }

                    if (hasValidFrame)
                    {
                        bool drewCursor = false;
                        if (_options.TargetKind == CaptureTargetKind.SingleWindow)
                        {
                            using (Graphics cg = Graphics.FromImage(outputCanvas))
                            {
                                drewCursor = DrawCursorForLockedWindow(cg, lastWinRect, lastDstRect);
                            }
                        }

                        if (drewCursor)
                        {
                            CopyCanvasToBgraBytes(outputCanvas, topDownPixels, stride, totalBytes);
                        }
                        else
                        {
                            Buffer.BlockCopy(cleanTopDownPixels, 0, topDownPixels, 0, totalBytes);
                        }
                    }

                    if (hasValidFrame && _recordToFile && bottomUpPixels != null && !_initFailed)
                    {
                        // Copy top-down rows in reverse for Media Foundation bottom-up RGB32 buffer.
                        for (int y = 0; y < _videoH; y++)
                        {
                            int srcOffset = y * stride;
                            int dstOffset = (_videoH - 1 - y) * stride;
                            Buffer.BlockCopy(topDownPixels, srcOffset, bottomUpPixels, dstOffset, stride);
                        }

                        if (_writerReady)
                        {
                            if (_pendingFrames.Count > 0 || _pendingAudioChunks.Count > 0)
                            {
                                lock (_writerLock)
                                {
                                    FlushPendingMediaLocked();
                                }
                            }
                            WriteVideoSample(bottomUpPixels, sampleTimeHns, frameIntervalHns);
                        }
                        else if (_pendingFrames.Count < 150)
                        {
                            byte[] queued = new byte[totalBytes];
                            Buffer.BlockCopy(bottomUpPixels, 0, queued, 0, totalBytes);
                            lock (_writerLock)
                            {
                                _pendingFrames.Add(new PendingFrame
                                {
                                    Pixels = queued,
                                    TimestampHns = sampleTimeHns,
                                    DurationHns = frameIntervalHns
                                });
                            }
                        }
                        _lastVideoHns = sampleTimeHns;
                    }

                    EventHandler<FrameCapturedEventArgs> handler = FrameCaptured;
                    if (handler != null && (hasValidFrame || targetMinimized || targetClosed))
                    {
                        byte[] stageCopy = stageBuffers[stageToggle];
                        if (stageCopy == null || stageCopy.Length != totalBytes)
                        {
                            stageCopy = new byte[totalBytes];
                            stageBuffers[stageToggle] = stageCopy;
                        }
                        stageToggle ^= 1;
                        Buffer.BlockCopy(topDownPixels, 0, stageCopy, 0, totalBytes);
                        handler(this, new FrameCapturedEventArgs
                        {
                            TopDownBgraPixels = stageCopy,
                            Width = _videoW,
                            Height = _videoH,
                            TargetMinimized = targetMinimized,
                            TargetClosed = targetClosed
                        });
                    }

                    frameNumber++;
                    double elapsedThisStepMs = (_clock.ElapsedTicks - loopStartTicks) * 1000.0 / Stopwatch.Frequency;
                    int waitMs = (int)Math.Floor(frameIntervalMs - elapsedThisStepMs);
                    if (waitMs > 1 && _isRunning)
                    {
                        Thread.Sleep(waitMs);
                    }
                }
            }
            catch (Exception ex)
            {
                _lastError = ex.Message;
                EventHandler<string> errHandler = ErrorOccurred;
                if (errHandler != null) errHandler(this, ex.Message);
            }
            finally
            {
                if (scratchWindowBmp != null) scratchWindowBmp.Dispose();
                outputCanvas.Dispose();
            }
        }

        private static void CopyCanvasToBgraBytes(Bitmap canvas, byte[] dst, int stride, int totalBytes)
        {
            int w = canvas.Width;
            int h = canvas.Height;
            BitmapData bd = canvas.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try
            {
                if (bd.Stride == stride)
                {
                    Marshal.Copy(bd.Scan0, dst, 0, totalBytes);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(IntPtr.Add(bd.Scan0, y * bd.Stride), dst, y * stride, stride);
                    }
                }
            }
            finally
            {
                canvas.UnlockBits(bd);
            }

            // Force opaque alpha byte = 0xFF for WPF Bgra32 Share Stage compatibility.
            for (int p = 3; p < totalBytes; p += 4)
            {
                dst[p] = 0xFF;
            }
        }

        private static void CopyBgraBytesToCanvas(byte[] src, Bitmap canvas, int stride, int totalBytes)
        {
            int w = canvas.Width;
            int h = canvas.Height;
            BitmapData bd = canvas.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try
            {
                if (bd.Stride == stride)
                {
                    Marshal.Copy(src, 0, bd.Scan0, totalBytes);
                }
                else
                {
                    for (int y = 0; y < h; y++)
                    {
                        Marshal.Copy(src, y * stride, IntPtr.Add(bd.Scan0, y * bd.Stride), stride);
                    }
                }
            }
            finally
            {
                canvas.UnlockBits(bd);
            }
        }

        private bool CaptureLockedWindowIntoCanvas(
            IntPtr hwnd,
            Bitmap outputCanvas,
            ref Bitmap scratchWindowBmp,
            ref NativeMethods.RECT lastWinRect,
            ref Rectangle lastDstRect,
            out bool targetMinimized,
            out bool targetClosed)
        {
            targetMinimized = false;
            targetClosed = false;

            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            {
                targetClosed = true;
                return false;
            }

            if (NativeMethods.IsIconic(hwnd))
            {
                targetMinimized = true;
                return false;
            }

            NativeMethods.RECT winRect;
            if (!NativeMethods.GetWindowRect(hwnd, out winRect))
            {
                return false;
            }

            int srcW = winRect.Right - winRect.Left;
            int srcH = winRect.Bottom - winRect.Top;
            if (srcW <= 4 || srcH <= 4)
            {
                return false;
            }

            if (scratchWindowBmp == null || scratchWindowBmp.Width != srcW || scratchWindowBmp.Height != srcH)
            {
                if (scratchWindowBmp != null) scratchWindowBmp.Dispose();
                scratchWindowBmp = new Bitmap(srcW, srcH, PixelFormat.Format32bppRgb);
            }

            bool printed;
            using (Graphics wg = Graphics.FromImage(scratchWindowBmp))
            {
                IntPtr hdc = wg.GetHdc();
                try
                {
                    printed = NativeMethods.PrintWindow(hwnd, hdc, NativeMethods.PW_RENDERFULLCONTENT);
                    if (!printed)
                    {
                        printed = NativeMethods.PrintWindow(hwnd, hdc, 0);
                    }
                }
                finally
                {
                    wg.ReleaseHdc(hdc);
                }
            }

            if (!printed)
            {
                return false;
            }

            double scale = Math.Min((double)_videoW / srcW, (double)_videoH / srcH);
            int dstW = Math.Max(1, (int)Math.Round(srcW * scale));
            int dstH = Math.Max(1, (int)Math.Round(srcH * scale));
            int dstX = (_videoW - dstW) / 2;
            int dstY = (_videoH - dstH) / 2;

            lastWinRect = winRect;
            lastDstRect = new Rectangle(dstX, dstY, dstW, dstH);

            using (Graphics og = Graphics.FromImage(outputCanvas))
            {
                og.Clear(Color.FromArgb(14, 16, 20));
                og.InterpolationMode = InterpolationMode.HighQualityBilinear;
                og.PixelOffsetMode = PixelOffsetMode.Half;
                og.DrawImage(scratchWindowBmp, lastDstRect, new Rectangle(0, 0, srcW, srcH), GraphicsUnit.Pixel);
            }

            return true;
        }

        private static bool DrawCursorForLockedWindow(Graphics g, NativeMethods.RECT winRect, Rectangle dstRect)
        {
            try
            {
                int srcW = winRect.Right - winRect.Left;
                int srcH = winRect.Bottom - winRect.Top;
                if (srcW <= 4 || srcH <= 4 || dstRect.Width <= 0 || dstRect.Height <= 0) return false;

                NativeMethods.CURSORINFO ci = new NativeMethods.CURSORINFO();
                ci.cbSize = Marshal.SizeOf(typeof(NativeMethods.CURSORINFO));
                if (!NativeMethods.GetCursorInfo(out ci)) return false;
                if ((ci.flags & NativeMethods.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return false;

                // Always track the real cursor right from Frame 0 and across app/virtual-desktop switches.
                double normX = (ci.ptScreenPos.X - winRect.Left) / (double)srcW;
                double normY = (ci.ptScreenPos.Y - winRect.Top) / (double)srcH;

                int mappedX = dstRect.Left + (int)Math.Round(normX * dstRect.Width);
                int mappedY = dstRect.Top + (int)Math.Round(normY * dstRect.Height);

                // Keep cursor visible smoothly within the locked frame even if moved onto another desktop/window.
                int minX = dstRect.Left + 2;
                int maxX = Math.Max(minX, dstRect.Right - 6);
                int minY = dstRect.Top + 2;
                int maxY = Math.Max(minY, dstRect.Bottom - 6);
                if (mappedX < minX) mappedX = minX;
                if (mappedX > maxX) mappedX = maxX;
                if (mappedY < minY) mappedY = minY;
                if (mappedY > maxY) mappedY = maxY;

                int hotX = 0;
                int hotY = 0;
                NativeMethods.ICONINFO ii;
                if (NativeMethods.GetIconInfo(ci.hCursor, out ii))
                {
                    hotX = ii.xHotspot;
                    hotY = ii.yHotspot;
                    if (ii.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmColor);
                }

                IntPtr hdc = g.GetHdc();
                try
                {
                    return NativeMethods.DrawIconEx(hdc, mappedX - hotX, mappedY - hotY, ci.hCursor, 0, 0, 0, IntPtr.Zero, 0x0003);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            catch
            {
                return false;
            }
        }

        private bool CaptureFullMonitorIntoCanvas(Rectangle monitorBounds, Bitmap outputCanvas)
        {
            if (monitorBounds.Width <= 0 || monitorBounds.Height <= 0) return false;

            if (monitorBounds.Width == _videoW && monitorBounds.Height == _videoH)
            {
                using (Graphics g = Graphics.FromImage(outputCanvas))
                {
                    g.CopyFromScreen(monitorBounds.Left, monitorBounds.Top, 0, 0, monitorBounds.Size, CopyPixelOperation.SourceCopy);
                    DrawCursorIntoGraphics(g, monitorBounds.Left, monitorBounds.Top, monitorBounds.Width, monitorBounds.Height);
                }
                return true;
            }

            using (Bitmap rawScreen = new Bitmap(monitorBounds.Width, monitorBounds.Height, PixelFormat.Format32bppRgb))
            {
                using (Graphics sg = Graphics.FromImage(rawScreen))
                {
                    sg.CopyFromScreen(monitorBounds.Left, monitorBounds.Top, 0, 0, monitorBounds.Size, CopyPixelOperation.SourceCopy);
                    DrawCursorIntoGraphics(sg, monitorBounds.Left, monitorBounds.Top, monitorBounds.Width, monitorBounds.Height);
                }

                using (Graphics og = Graphics.FromImage(outputCanvas))
                {
                    og.Clear(Color.Black);
                    og.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    og.PixelOffsetMode = PixelOffsetMode.Half;
                    og.DrawImage(rawScreen, new Rectangle(0, 0, _videoW, _videoH));
                }
            }
            return true;
        }

        private static void DrawCursorIntoGraphics(Graphics g, int originX, int originY, int boundsW, int boundsH)
        {
            try
            {
                NativeMethods.CURSORINFO ci = new NativeMethods.CURSORINFO();
                ci.cbSize = Marshal.SizeOf(typeof(NativeMethods.CURSORINFO));
                if (!NativeMethods.GetCursorInfo(out ci)) return;
                if ((ci.flags & NativeMethods.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;

                int relX = ci.ptScreenPos.X - originX;
                int relY = ci.ptScreenPos.Y - originY;
                if (relX < -16 || relY < -16 || relX > boundsW + 16 || relY > boundsH + 16) return;

                int drawX = relX;
                int drawY = relY;
                NativeMethods.ICONINFO ii;
                if (NativeMethods.GetIconInfo(ci.hCursor, out ii))
                {
                    drawX -= ii.xHotspot;
                    drawY -= ii.yHotspot;
                    if (ii.hbmMask != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmMask);
                    if (ii.hbmColor != IntPtr.Zero) NativeMethods.DeleteObject(ii.hbmColor);
                }

                IntPtr hdc = g.GetHdc();
                try
                {
                    NativeMethods.DrawIconEx(hdc, drawX, drawY, ci.hCursor, 0, 0, 0, IntPtr.Zero, 0x0003);
                }
                finally
                {
                    g.ReleaseHdc(hdc);
                }
            }
            catch
            {
            }
        }

        private void FlushPendingMediaLocked()
        {
            if (_sinkWriter == null || !_writerReady || _initFailed) return;

            for (int i = 0; i < _pendingFrames.Count; i++)
            {
                PendingFrame pf = _pendingFrames[i];
                WriteVideoSampleLocked(pf.Pixels, pf.TimestampHns, pf.DurationHns);
            }
            _pendingFrames.Clear();

            if (_hasAudioStream)
            {
                for (int i = 0; i < _pendingAudioChunks.Count; i++)
                {
                    byte[] pcm = _pendingAudioChunks[i];
                    WriteAudioChunkLocked(pcm, pcm.Length);
                }
            }
            _pendingAudioChunks.Clear();
        }

        private void WriteVideoSample(byte[] bottomUpPixels, long sampleTimeHns, long durationHns)
        {
            lock (_writerLock)
            {
                WriteVideoSampleLocked(bottomUpPixels, sampleTimeHns, durationHns);
            }
        }

        private void WriteVideoSampleLocked(byte[] bottomUpPixels, long sampleTimeHns, long durationHns)
        {
            if (_sinkWriter == null || _isStopping || _initFailed) return;

            IMFMediaBuffer buf = null;
            IMFSample sample = null;
            try
            {
                if (MFCreateMemoryBuffer((uint)bottomUpPixels.Length, out buf) < 0 || buf == null) return;
                IntPtr pData;
                uint maxLen, curLen;
                if (buf.Lock(out pData, out maxLen, out curLen) >= 0)
                {
                    Marshal.Copy(bottomUpPixels, 0, pData, bottomUpPixels.Length);
                    buf.Unlock();
                    buf.SetCurrentLength((uint)bottomUpPixels.Length);

                    if (MFCreateSample(out sample) >= 0 && sample != null)
                    {
                        sample.AddBuffer(buf);
                        sample.SetSampleTime(sampleTimeHns);
                        sample.SetSampleDuration(durationHns);
                        _sinkWriter.WriteSample(_videoStreamIndex, sample);
                    }
                }
            }
            finally
            {
                if (sample != null) Marshal.ReleaseComObject(sample);
                if (buf != null) Marshal.ReleaseComObject(buf);
            }
        }

        private void OnMixedAudioChunk(byte[] pcmBytes, int length)
        {
            if (!_isRunning || _isPaused || _isStopping || _initFailed) return;

            lock (_writerLock)
            {
                if (!_writerReady)
                {
                    if (_pendingAudioChunks.Count < 150)
                    {
                        byte[] copy = new byte[length];
                        Buffer.BlockCopy(pcmBytes, 0, copy, 0, length);
                        _pendingAudioChunks.Add(copy);
                    }
                    return;
                }

                if (_sinkWriter == null || _isStopping || !_hasAudioStream) return;
                WriteAudioChunkLocked(pcmBytes, length);
            }
        }

        private void WriteAudioChunkLocked(byte[] pcmBytes, int length)
        {
            if (_sinkWriter == null || !_hasAudioStream || _initFailed) return;

            // 48000 Hz stereo 16-bit = 192000 bytes/sec -> 10,000,000 hns / 192,000 bytes
            long durationHns = (long)length * 10000000L / 192000L;
            long sampleTime = _lastAudioHns;
            _lastAudioHns += durationHns;

            IMFMediaBuffer buf = null;
            IMFSample sample = null;
            try
            {
                if (MFCreateMemoryBuffer((uint)length, out buf) < 0 || buf == null) return;
                IntPtr pData;
                uint maxLen, curLen;
                if (buf.Lock(out pData, out maxLen, out curLen) >= 0)
                {
                    Marshal.Copy(pcmBytes, 0, pData, length);
                    buf.Unlock();
                    buf.SetCurrentLength((uint)length);

                    if (MFCreateSample(out sample) >= 0 && sample != null)
                    {
                        sample.AddBuffer(buf);
                        sample.SetSampleTime(sampleTime);
                        sample.SetSampleDuration(durationHns);
                        _sinkWriter.WriteSample(_audioStreamIndex, sample);
                    }
                }
            }
            finally
            {
                if (sample != null) Marshal.ReleaseComObject(sample);
                if (buf != null) Marshal.ReleaseComObject(buf);
            }
        }

        private long GetActiveClockHns()
        {
            lock (_pauseLock)
            {
                long now = _clock.ElapsedTicks;
                long activeTicks = Math.Max(0, now - _pausedAccumulatedTicks);
                return (long)(activeTicks * (10000000.0 / Stopwatch.Frequency));
            }
        }

        private void CleanupMediaFoundation()
        {
            if (_sinkWriter != null)
            {
                try { Marshal.ReleaseComObject(_sinkWriter); } catch { }
                _sinkWriter = null;
            }
            if (_mfStarted)
            {
                try { MFShutdown(); } catch { }
                _mfStarted = false;
            }
        }

        private static ulong PackUInt64(int hi, int lo)
        {
            return ((ulong)(uint)hi << 32) | (uint)lo;
        }

        #region Media Foundation P/Invoke & COM

        private const uint MF_VERSION = 0x00020070;

        private static readonly Guid MF_MT_MAJOR_TYPE = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
        private static readonly Guid MF_MT_SUBTYPE = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
        private static readonly Guid MF_MT_AVG_BITRATE = new Guid("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
        private static readonly Guid MF_MT_INTERLACE_MODE = new Guid("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
        private static readonly Guid MF_MT_FRAME_SIZE = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
        private static readonly Guid MF_MT_FRAME_RATE = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
        private static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new Guid("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
        private static readonly Guid MF_MT_DEFAULT_STRIDE = new Guid("644b4e48-1e02-4516-b0eb-f1cb4d0c5d87");
        private static readonly Guid MF_MT_ALL_SAMPLES_INDEPENDENT = new Guid("c9173739-5e56-461c-b713-46fb995cb95f");
        private static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new Guid("37e48bf5-645e-4c5b-89de-ada9e29b696a");
        private static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new Guid("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
        private static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new Guid("1aab75c8-cfef-451c-ab95-ac034b8e1731");
        private static readonly Guid MF_MT_AUDIO_BLOCK_ALIGNMENT = new Guid("322de230-9eeb-43bd-ab7a-ff412251541d");
        private static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new Guid("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");

        private static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new Guid("a634a91c-822b-41b9-a494-4de4643612b0");
        private static readonly Guid MF_SINK_WRITER_DISABLE_THROTTLING = new Guid("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");

        private static readonly Guid MFMediaType_Video = new Guid("73646976-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFMediaType_Audio = new Guid("73647561-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_H264 = new Guid("34363248-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFVideoFormat_RGB32 = new Guid("00000016-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFAudioFormat_AAC = new Guid("00001610-0000-0010-8000-00aa00389b71");
        private static readonly Guid MFAudioFormat_PCM = new Guid("00000001-0000-0010-8000-00aa00389b71");

        [DllImport("mfplat.dll")] private static extern int MFStartup(uint Version, uint dwFlags);
        [DllImport("mfplat.dll")] private static extern int MFShutdown();
        [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IMFAttributes ppMFAttributes, uint cInitialSize);
        [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IMFMediaType ppMFType);
        [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(uint cbMaxLength, out IMFMediaBuffer ppBuffer);
        [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IMFSample ppIMFSample);
        [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
        private static extern int MFCreateSinkWriterFromURL(string pwszOutputURL, IntPtr pByteStream, IMFAttributes pAttributes, out IMFSinkWriter ppSinkWriter);

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("2cd2d921-c447-44a7-a13c-4adabfc247e3")]
        private interface IMFAttributes
        {
            [PreserveSig] int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            [PreserveSig] int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            [PreserveSig] int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] int GetString(ref Guid guidKey, StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] int GetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] int GetUnknown(ref Guid guidKey, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
            [PreserveSig] int SetItem(ref Guid guidKey, IntPtr Value);
            [PreserveSig] int DeleteItem(ref Guid guidKey);
            [PreserveSig] int DeleteAllItems();
            [PreserveSig] int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] int SetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize);
            [PreserveSig] int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] int LockStore();
            [PreserveSig] int UnlockStore();
            [PreserveSig] int GetCount(out uint pcItems);
            [PreserveSig] int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] int CopyAllItems(IMFAttributes pDest);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555")]
        private interface IMFMediaType : IMFAttributes
        {
            [PreserveSig] new int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] new int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            [PreserveSig] new int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] new int GetString(ref Guid guidKey, StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] new int GetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
            [PreserveSig] new int SetItem(ref Guid guidKey, IntPtr Value);
            [PreserveSig] new int DeleteItem(ref Guid guidKey);
            [PreserveSig] new int DeleteAllItems();
            [PreserveSig] new int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] new int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] new int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] new int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] new int SetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize);
            [PreserveSig] new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] new int LockStore();
            [PreserveSig] new int UnlockStore();
            [PreserveSig] new int GetCount(out uint pcItems);
            [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] new int CopyAllItems(IMFAttributes pDest);
            [PreserveSig] int GetMajorType(out Guid pguidMajorType);
            [PreserveSig] int IsCompressedFormat(out bool pfCompressed);
            [PreserveSig] int IsEqual(IMFMediaType pIMediaType, out uint pdwFlags);
            [PreserveSig] int GetRepresentation(Guid guidRepresentation, out IntPtr ppvRepresentation);
            [PreserveSig] int FreeRepresentation(Guid guidRepresentation, IntPtr pvRepresentation);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("045FA593-8799-42b8-BC8D-8968C6453507")]
        private interface IMFMediaBuffer
        {
            [PreserveSig] int Lock(out IntPtr ppbBuffer, out uint pcbMaxLength, out uint pcbCurrentLength);
            [PreserveSig] int Unlock();
            [PreserveSig] int GetCurrentLength(out uint pcbCurrentLength);
            [PreserveSig] int SetCurrentLength(uint cbCurrentLength);
            [PreserveSig] int GetMaxLength(out uint pcbMaxLength);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4")]
        private interface IMFSample : IMFAttributes
        {
            [PreserveSig] new int GetItem(ref Guid guidKey, IntPtr pValue);
            [PreserveSig] new int GetItemType(ref Guid guidKey, out int pType);
            [PreserveSig] new int CompareItem(ref Guid guidKey, IntPtr Value, out bool pbResult);
            [PreserveSig] new int Compare(IMFAttributes pTheirs, int MatchType, out bool pbResult);
            [PreserveSig] new int GetUINT32(ref Guid guidKey, out uint punValue);
            [PreserveSig] new int GetUINT64(ref Guid guidKey, out ulong punValue);
            [PreserveSig] new int GetDouble(ref Guid guidKey, out double pfValue);
            [PreserveSig] new int GetGUID(ref Guid guidKey, out Guid pguidValue);
            [PreserveSig] new int GetStringLength(ref Guid guidKey, out uint pcchLength);
            [PreserveSig] new int GetString(ref Guid guidKey, StringBuilder pwszValue, uint cchBufSize, out uint pcchLength);
            [PreserveSig] new int GetAllocatedString(ref Guid guidKey, out IntPtr ppwszValue, out uint pcchLength);
            [PreserveSig] new int GetBlobSize(ref Guid guidKey, out uint pcbBlobSize);
            [PreserveSig] new int GetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize, out uint pcbBlobSize);
            [PreserveSig] new int GetAllocatedBlob(ref Guid guidKey, out IntPtr ppBuf, out uint pcbSize);
            [PreserveSig] new int GetUnknown(ref Guid guidKey, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
            [PreserveSig] new int SetItem(ref Guid guidKey, IntPtr Value);
            [PreserveSig] new int DeleteItem(ref Guid guidKey);
            [PreserveSig] new int DeleteAllItems();
            [PreserveSig] new int SetUINT32(ref Guid guidKey, uint unValue);
            [PreserveSig] new int SetUINT64(ref Guid guidKey, ulong unValue);
            [PreserveSig] new int SetDouble(ref Guid guidKey, double fValue);
            [PreserveSig] new int SetGUID(ref Guid guidKey, ref Guid guidValue);
            [PreserveSig] new int SetString(ref Guid guidKey, [MarshalAs(UnmanagedType.LPWStr)] string wszValue);
            [PreserveSig] new int SetBlob(ref Guid guidKey, byte[] pBuf, uint cbBufSize);
            [PreserveSig] new int SetUnknown(ref Guid guidKey, [MarshalAs(UnmanagedType.IUnknown)] object pUnknown);
            [PreserveSig] new int LockStore();
            [PreserveSig] new int UnlockStore();
            [PreserveSig] new int GetCount(out uint pcItems);
            [PreserveSig] new int GetItemByIndex(uint unIndex, out Guid pguidKey, IntPtr pValue);
            [PreserveSig] new int CopyAllItems(IMFAttributes pDest);
            [PreserveSig] int GetSampleFlags(out uint pdwSampleFlags);
            [PreserveSig] int SetSampleFlags(uint dwSampleFlags);
            [PreserveSig] int GetSampleTime(out long phnsSampleTime);
            [PreserveSig] int SetSampleTime(long hnsSampleTime);
            [PreserveSig] int GetSampleDuration(out long phnsSampleDuration);
            [PreserveSig] int SetSampleDuration(long hnsSampleDuration);
            [PreserveSig] int GetBufferCount(out uint pdwBufferCount);
            [PreserveSig] int GetBufferByIndex(uint dwIndex, out IMFMediaBuffer ppBuffer);
            [PreserveSig] int ConvertToContiguousBuffer(out IMFMediaBuffer ppBuffer);
            [PreserveSig] int AddBuffer(IMFMediaBuffer pBuffer);
            [PreserveSig] int RemoveBufferByIndex(uint dwIndex);
            [PreserveSig] int RemoveAllBuffers();
            [PreserveSig] int GetTotalLength(out uint pcbTotalLength);
            [PreserveSig] int CopyToBuffer(IMFMediaBuffer pBuffer);
        }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d")]
        private interface IMFSinkWriter
        {
            [PreserveSig] int AddStream(IMFMediaType pTargetMediaType, out uint pdwStreamIndex);
            [PreserveSig] int SetInputMediaType(uint dwStreamIndex, IMFMediaType pInputMediaType, IntPtr pEncodingParameters);
            [PreserveSig] int BeginWriting();
            [PreserveSig] int WriteSample(uint dwStreamIndex, IMFSample pSample);
            [PreserveSig] int SendStreamTick(uint dwStreamIndex, long llTimestamp);
            [PreserveSig] int PlaceMarker(uint dwStreamIndex, IntPtr pvContext);
            [PreserveSig] int NotifyEndOfSegment(uint dwStreamIndex);
            [PreserveSig] int Flush(uint dwStreamIndex);
            [PreserveSig] int Finalize();
            [PreserveSig] int GetServiceForStream(uint dwStreamIndex, ref Guid guidService, ref Guid riid, out IntPtr ppvObject);
            [PreserveSig] int GetStatistics(uint dwStreamIndex, IntPtr pStats);
        }

        #endregion
    }

    public static class ScreenRecorderService
    {
        public static string GetCapturesDirectory()
        {
            string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            if (string.IsNullOrWhiteSpace(videos))
            {
                videos = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            }
            return Path.Combine(videos, "Orbit Captures");
        }

        public static string BuildCaptureFilePath(string label, string extension)
        {
            string safe = SanitizeFileName(label);
            if (string.IsNullOrEmpty(safe)) safe = "Capture";
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string ext = string.IsNullOrEmpty(extension) ? ".mp4" : extension;
            if (!ext.StartsWith(".")) ext = "." + ext;
            string dir = GetCapturesDirectory();
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, string.Format("Orbit_{0}_{1}{2}", safe, stamp, ext));
        }

        public static List<MonitorCaptureOption> EnumerateMonitors()
        {
            List<MonitorCaptureOption> list = new List<MonitorCaptureOption>();
            Screen[] screens = Screen.AllScreens;
            for (int i = 0; i < screens.Length; i++)
            {
                Screen s = screens[i];
                Rectangle workBounds = s.WorkingArea;
                if (workBounds.Width <= 0 || workBounds.Height <= 0)
                {
                    workBounds = s.Bounds;
                }
                list.Add(new MonitorCaptureOption
                {
                    Index = i,
                    DeviceName = s.DeviceName,
                    Bounds = workBounds,
                    DisplayLabel = string.Format("Monitor {0} ({1}x{2} • No Taskbar){3}",
                        i + 1,
                        workBounds.Width,
                        workBounds.Height,
                        s.Primary ? " • Primary" : string.Empty)
                });
            }
            return list;
        }

        public static string CaptureSingleSnapshotPng(CaptureOptions options)
        {
            if (options == null) return string.Empty;

            if (options.TargetKind == CaptureTargetKind.SingleWindow && options.LockedWindowHandle != IntPtr.Zero)
            {
                if (!NativeMethods.IsWindow(options.LockedWindowHandle) || NativeMethods.IsIconic(options.LockedWindowHandle))
                {
                    return string.Empty;
                }

                NativeMethods.RECT rect;
                if (!NativeMethods.GetWindowRect(options.LockedWindowHandle, out rect))
                {
                    return string.Empty;
                }

                int w = rect.Right - rect.Left;
                int h = rect.Bottom - rect.Top;
                if (w <= 4 || h <= 4) return string.Empty;

                using (Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                {
                    bool printed;
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        IntPtr hdc = g.GetHdc();
                        try
                        {
                            printed = NativeMethods.PrintWindow(options.LockedWindowHandle, hdc, NativeMethods.PW_RENDERFULLCONTENT);
                            if (!printed) printed = NativeMethods.PrintWindow(options.LockedWindowHandle, hdc, 0);
                        }
                        finally
                        {
                            g.ReleaseHdc(hdc);
                        }
                    }
                    if (!printed) return string.Empty;

                    string outPath = BuildCaptureFilePath(options.LockedWindowTitle, ".png");
                    bmp.Save(outPath, ImageFormat.Png);
                    return outPath;
                }
            }
            else
            {
                Rectangle bounds = options.MonitorBounds;
                if (bounds.Width <= 0 || bounds.Height <= 0)
                {
                    bounds = Screen.PrimaryScreen != null ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1920, 1080);
                }

                using (Bitmap bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                    }
                    string outPath = BuildCaptureFilePath("Screen", ".png");
                    bmp.Save(outPath, ImageFormat.Png);
                    return outPath;
                }
            }
        }

        private static string SanitizeFileName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length && sb.Length < 36; i++)
            {
                char ch = raw[i];
                if (char.IsWhiteSpace(ch))
                {
                    sb.Append('_');
                    continue;
                }
                bool bad = false;
                for (int j = 0; j < invalid.Length; j++)
                {
                    if (ch == invalid[j]) { bad = true; break; }
                }
                if (!bad) sb.Append(ch);
            }
            return sb.ToString().Trim('_', ' ');
        }
    }
}
