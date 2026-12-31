using System;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OrbitLauncher.Services;

namespace OrbitLauncher.Views
{
    public partial class ShareStageWindow : Window
    {
        private ScreenCaptureSession _session;
        private WriteableBitmap _bitmap;
        private FrameCapturedEventArgs _pendingFrame;
        private int _uiDispatchScheduled;

        public event EventHandler StageClosed;

        public ShareStageWindow()
        {
            InitializeComponent();
        }

        public void AttachSession(ScreenCaptureSession session, string lockedName)
        {
            DetachSession();
            _session = session;
            string safeLabel = string.IsNullOrWhiteSpace(lockedName) ? "Screen" : lockedName;
            Title = "Orbit Screen Share - " + safeLabel;
            LockBadgeText.Text = "🔒 LOCKED: " + safeLabel;
            StageTitleText.Text = "Locked onto " + safeLabel + " (switching to other apps won't switch this view)";
            StageNoticeText.Text = "Live";

            if (_session != null)
            {
                _session.FrameCaptured += OnSessionFrameCaptured;
            }
        }

        private void OnSessionFrameCaptured(object sender, FrameCapturedEventArgs e)
        {
            if (e == null || e.TopDownBgraPixels == null || e.Width <= 0 || e.Height <= 0) return;

            Interlocked.Exchange(ref _pendingFrame, e);
            if (Interlocked.CompareExchange(ref _uiDispatchScheduled, 1, 0) == 0)
            {
                Dispatcher.BeginInvoke(new Action(RenderLatestFrame), DispatcherPriority.Render);
            }
        }

        private void RenderLatestFrame()
        {
            try
            {
                FrameCapturedEventArgs frame = Interlocked.Exchange(ref _pendingFrame, null);
                if (frame == null || frame.TopDownBgraPixels == null) return;

                if (_bitmap == null || _bitmap.PixelWidth != frame.Width || _bitmap.PixelHeight != frame.Height)
                {
                    _bitmap = new WriteableBitmap(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null);
                    StageImage.Source = _bitmap;
                }

                int stride = frame.Width * 4;
                if (frame.TopDownBgraPixels.Length >= stride * frame.Height)
                {
                    _bitmap.WritePixels(new Int32Rect(0, 0, frame.Width, frame.Height), frame.TopDownBgraPixels, stride, 0);
                }

                MinimizedOverlay.Visibility = frame.TargetMinimized ? Visibility.Visible : Visibility.Collapsed;
                if (frame.TargetClosed)
                {
                    StageNoticeText.Text = "Target window closed";
                }
                else if (frame.TargetMinimized)
                {
                    StageNoticeText.Text = "Minimized";
                }
                else
                {
                    StageNoticeText.Text = "Live • Locked";
                }
            }
            finally
            {
                Interlocked.Exchange(ref _uiDispatchScheduled, 0);
            }
        }

        private void DetachSession()
        {
            if (_session != null)
            {
                _session.FrameCaptured -= OnSessionFrameCaptured;
                _session = null;
            }
        }

        private void StopStageButton_Click(object sender, RoutedEventArgs e)
        {
            try { Close(); } catch { }
        }

        private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            DetachSession();
            EventHandler handler = StageClosed;
            if (handler != null) handler(this, EventArgs.Empty);
        }
    }
}
