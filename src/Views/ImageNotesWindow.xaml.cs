using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OrbitLauncher.Interop;

namespace OrbitLauncher.Views
{
    public sealed class PinnedImageItem : INotifyPropertyChanged
    {
        private bool _isSelected;

        public string Id { get; set; }
        public string Caption { get; set; }
        public BitmapSource Image { get; set; }

        public bool IsSelected
        {
            get { return _isSelected; }
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    OnChanged("IsSelected");
                    OnChanged("BorderBrush");
                }
            }
        }

        public Brush BorderBrush
        {
            get
            {
                return _isSelected
                    ? new SolidColorBrush(Color.FromRgb(137, 207, 240))
                    : new SolidColorBrush(Color.FromArgb(40, 255, 255, 255));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnChanged(string prop)
        {
            PropertyChangedEventHandler h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(prop));
        }
    }

    /// <summary>
    /// Collapsible floating image board that accepts clipboard Ctrl+V pasted screenshots,
    /// copied image files, and drag-and-drop images for side-by-side reference checking.
    /// </summary>
    public partial class ImageNotesWindow : Window
    {
        private readonly ObservableCollection<PinnedImageItem> _images = new ObservableCollection<PinnedImageItem>();
        private PinnedImageItem _selected;
        private bool _isCollapsed;
        private bool _isFitMode = true;
        private bool _isPinnedOnTop = true;
        private double _imageZoomScale = 1.0;
        private double _expandedWidth = 580.0;
        private double _expandedHeight = 450.0;
        private bool _allowForceClose;
        private DispatcherTimer _toastTimer;
        private DispatcherTimer _desktopWatchTimer;
        private NativeMethods.IVirtualDesktopManager _virtualDesktopManager;

        public event EventHandler BoardChanged;

        public ImageNotesWindow()
        {
            InitializeComponent();
            ThumbsList.ItemsSource = _images;
            IsVisibleChanged += Window_IsVisibleChanged;
            UpdatePinButtonVisual();
            UpdateEmptyAndCounts();
        }

        public int ImageCount { get { return _images.Count; } }
        public bool IsCollapsed { get { return _isCollapsed; } }

        public void BringToFrontAndEnsurePinned()
        {
            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }
            if (!IsVisible)
            {
                Show();
            }
            Topmost = _isPinnedOnTop;
            UpdatePinButtonVisual();
            EnsureStaysVisibleAcrossDesktops();
            if (_isPinnedOnTop)
            {
                AssertTopmostNoActivate();
            }
            Activate();
        }

        public void SetCollapsedState(bool collapsed)
        {
            if (_isCollapsed == collapsed) return;
            _isCollapsed = collapsed;

            if (collapsed)
            {
                if (ActualWidth >= 420) _expandedWidth = ActualWidth;
                if (ActualHeight >= 220) _expandedHeight = ActualHeight;

                ExpandedContentGrid.Visibility = Visibility.Collapsed;
                CollapsedBarGrid.Visibility = Visibility.Visible;
                ResizeMode = ResizeMode.NoResize;
                MinWidth = 340;
                MinHeight = 56;
                Width = 368;
                Height = 62;
            }
            else
            {
                CollapsedBarGrid.Visibility = Visibility.Collapsed;
                ExpandedContentGrid.Visibility = Visibility.Visible;
                MinWidth = 460;
                MinHeight = 280;
                Width = Math.Max(480, _expandedWidth);
                Height = Math.Max(320, _expandedHeight);
                ResizeMode = ResizeMode.CanResizeWithGrip;
            }

            PlayEntrancePulse();
            NotifyBoardChanged();
        }

        public bool PasteFromClipboard()
        {
            try
            {
                // 1. Prefer raw PNG clipboard data when present (preserves crisp alpha without DIB issues).
                if (Clipboard.ContainsData("PNG"))
                {
                    object rawPng = Clipboard.GetData("PNG");
                    Stream pngStream = rawPng as Stream;
                    if (pngStream != null)
                    {
                        BitmapImage pngBmp = new BitmapImage();
                        pngBmp.BeginInit();
                        pngBmp.CacheOption = BitmapCacheOption.OnLoad;
                        pngBmp.StreamSource = pngStream;
                        pngBmp.EndInit();
                        pngBmp.Freeze();
                        AddImageSource(pngBmp, "Pasted Image");
                        return true;
                    }
                }

                // 2. Standard Windows bitmap clipboard format (Snipping Tool, browsers, etc.).
                if (Clipboard.ContainsImage())
                {
                    BitmapSource clipImg = Clipboard.GetImage();
                    if (clipImg != null)
                    {
                        BitmapSource clean = NormalizeFrozenBitmap(clipImg);
                        AddImageSource(clean, "Pasted Screenshot");
                        return true;
                    }
                }

                // 3. File list copied in Explorer.
                if (Clipboard.ContainsFileDropList())
                {
                    System.Collections.Specialized.StringCollection files = Clipboard.GetFileDropList();
                    bool added = false;
                    for (int i = 0; i < files.Count; i++)
                    {
                        if (TryLoadImageFromFile(files[i])) added = true;
                    }
                    if (added) return true;
                }

                ShowToast("No image found in clipboard");
                return false;
            }
            catch
            {
                ShowToast("Could not read clipboard image");
                return false;
            }
        }

        public void AddImageSource(BitmapSource source, string caption)
        {
            if (source == null) return;

            BitmapSource frozen = NormalizeFrozenBitmap(source);
            string label = string.IsNullOrWhiteSpace(caption) ? "Pinned Image" : caption;
            label = string.Format("{0} ({1}x{2})", label, frozen.PixelWidth, frozen.PixelHeight);

            PinnedImageItem item = new PinnedImageItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Caption = label,
                Image = frozen
            };
            _images.Add(item);
            SelectItem(item);
            UpdateEmptyAndCounts();
            ShowToast("Pinned image (" + _images.Count + ")");
            NotifyBoardChanged();
        }

        public bool CopySelectedToClipboard()
        {
            PinnedImageItem target = _selected ?? (_images.Count > 0 ? _images[0] : null);
            return CopyItemToClipboard(target);
        }

        public bool CopyItemToClipboard(PinnedImageItem item)
        {
            if (item == null || item.Image == null)
            {
                ShowToast("No image selected to copy");
                return false;
            }

            BitmapSource src = NormalizeFrozenBitmap(item.Image);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    DataObject data = new DataObject();
                    data.SetImage(src);

                    MemoryStream pngStream = new MemoryStream();
                    PngBitmapEncoder encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(src));
                    encoder.Save(pngStream);
                    pngStream.Position = 0;
                    data.SetData("PNG", pngStream, false);

                    Clipboard.SetDataObject(data, true);
                    ShowToast("Copied image to clipboard!");
                    return true;
                }
                catch
                {
                    Thread.Sleep(18);
                }
            }

            ShowToast("Could not copy image to clipboard");
            return false;
        }

        public void ClearImages()
        {
            _images.Clear();
            _selected = null;
            ActivePreviewImage.Source = null;
            CollapsedThumbImg.Source = null;
            UpdateEmptyAndCounts();
            NotifyBoardChanged();
        }

        private bool TryLoadImageFromFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            string ext = Path.GetExtension(path) ?? string.Empty;
            if (!IsSupportedImageExtension(ext)) return false;

            try
            {
                BitmapImage bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();
                AddImageSource(bmp, Path.GetFileName(path));
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSupportedImageExtension(string ext)
        {
            return string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".jpeg", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".bmp", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".gif", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".webp", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(ext, ".ico", StringComparison.OrdinalIgnoreCase);
        }

        private static BitmapSource NormalizeFrozenBitmap(BitmapSource src)
        {
            if (src == null) return null;
            if (src.Format != PixelFormats.Pbgra32 && src.Format != PixelFormats.Bgra32)
            {
                FormatConvertedBitmap conv = new FormatConvertedBitmap(src, PixelFormats.Pbgra32, null, 0);
                conv.Freeze();
                return conv;
            }
            if (!src.IsFrozen && src.CanFreeze)
            {
                src.Freeze();
            }
            return src;
        }

        private void SelectItem(PinnedImageItem item)
        {
            for (int i = 0; i < _images.Count; i++)
            {
                _images[i].IsSelected = (_images[i] == item);
            }
            _selected = item;
            ActivePreviewImage.Source = item != null ? item.Image : null;
            CollapsedThumbImg.Source = item != null ? item.Image : null;
            ApplyZoomLayout();
        }

        private void UpdateEmptyAndCounts()
        {
            int count = _images.Count;
            ImageCountText.Text = count.ToString();
            CollapsedCountText.Text = count == 1 ? "Image Board (1)" : ("Image Board (" + count + ")");
            EmptyBoardState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            PreviewScroller.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            ThumbsFooterGrid.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            CopyBoardBtn.IsEnabled = count > 0;
            CollapsedCopyBtn.IsEnabled = count > 0;
            if (count == 0)
            {
                CollapsedThumbImg.Source = null;
            }
        }

        private void ApplyZoomLayout()
        {
            if (_selected == null || _selected.Image == null)
            {
                ZoomToggleBtn.Content = "Fit";
                return;
            }

            if (_isFitMode)
            {
                ActivePreviewImage.Width = double.NaN;
                ActivePreviewImage.Height = double.NaN;
                ActivePreviewImage.Stretch = Stretch.Uniform;
                ZoomToggleBtn.Content = "Fit";
            }
            else
            {
                ActivePreviewImage.Stretch = Stretch.Fill;
                ActivePreviewImage.Width = _selected.Image.PixelWidth * _imageZoomScale;
                ActivePreviewImage.Height = _selected.Image.PixelHeight * _imageZoomScale;
                ZoomToggleBtn.Content = Math.Round(_imageZoomScale * 100) + "%";
            }
        }

        private void ShowToast(string message)
        {
            BoardStatusText.Text = message;
            BoardStatusPill.Visibility = Visibility.Visible;
            if (_toastTimer == null)
            {
                _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                _toastTimer.Tick += delegate
                {
                    _toastTimer.Stop();
                    BoardStatusPill.Visibility = Visibility.Collapsed;
                };
            }
            _toastTimer.Stop();
            _toastTimer.Start();
        }

        private void PlayEntrancePulse()
        {
            QuarticEase ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            RootScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
            RootScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.95, 1.0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease });
        }

        private void NotifyBoardChanged()
        {
            EventHandler h = BoardChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        private void Window_SourceInitialized(object sender, EventArgs e)
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                // Apply WS_EX_TOOLWINDOW without WS_EX_NOACTIVATE so the board stays visible across all
                // Windows virtual desktops and stays exempt from taskbar minimize, while still accepting Ctrl+V / Ctrl+C.
                NativeMethods.ApplyExtendedStyle(hwnd, NativeMethods.WS_EX_TOOLWINDOW);
                NativeMethods.RemoveExtendedStyle(hwnd, NativeMethods.WS_EX_APPWINDOW);
                NativeMethods.RemoveStyle(hwnd, NativeMethods.WS_MINIMIZEBOX | NativeMethods.WS_MAXIMIZEBOX);

                HwndSource source = HwndSource.FromHwnd(hwnd);
                if (source != null)
                {
                    source.AddHook(BoardWndProc);
                }
            }
        }

        private IntPtr BoardWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == NativeMethods.WM_SYSCOMMAND)
            {
                int cmd = wParam.ToInt32() & 0xFFF0;
                if (cmd == NativeMethods.SC_MINIMIZE)
                {
                    // Prevent external minimize commands (e.g. shortcuts) from hiding the floating board.
                    handled = true;
                    return IntPtr.Zero;
                }
            }
            return IntPtr.Zero;
        }

        private void Window_StateChanged(object sender, EventArgs e)
        {
            if (!_allowForceClose && IsVisible && WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
                if (_isPinnedOnTop) AssertTopmostNoActivate();
            }
        }

        private void Window_Deactivated(object sender, EventArgs e)
        {
            if (!_allowForceClose && IsVisible)
            {
                if (WindowState == WindowState.Minimized)
                {
                    WindowState = WindowState.Normal;
                }
                if (_isPinnedOnTop)
                {
                    Topmost = true;
                    AssertTopmostNoActivate();
                }
            }
        }

        private void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (IsVisible)
            {
                StartDesktopWatchTimer();
                EnsureStaysVisibleAcrossDesktops();
            }
            else
            {
                StopDesktopWatchTimer();
            }
        }

        private void StartDesktopWatchTimer()
        {
            if (_desktopWatchTimer == null)
            {
                _desktopWatchTimer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(350)
                };
                _desktopWatchTimer.Tick += delegate
                {
                    EnsureStaysVisibleAcrossDesktops();
                };
            }
            if (!_desktopWatchTimer.IsEnabled)
            {
                _desktopWatchTimer.Start();
            }
        }

        private void StopDesktopWatchTimer()
        {
            if (_desktopWatchTimer != null && _desktopWatchTimer.IsEnabled)
            {
                _desktopWatchTimer.Stop();
            }
        }

        private void EnsureStaysVisibleAcrossDesktops()
        {
            if (_allowForceClose || !IsVisible) return;

            if (WindowState == WindowState.Minimized)
            {
                WindowState = WindowState.Normal;
            }

            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;

            try
            {
                if (_virtualDesktopManager == null)
                {
                    Type vdmType = Type.GetTypeFromCLSID(new Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a"));
                    if (vdmType != null)
                    {
                        _virtualDesktopManager = Activator.CreateInstance(vdmType) as NativeMethods.IVirtualDesktopManager;
                    }
                }

                int cloaked = 0;
                NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, 4);
                bool shellCloaked = (cloaked & NativeMethods.DWM_CLOAKED_SHELL) != 0;

                bool onCurrent = true;
                if (_virtualDesktopManager != null)
                {
                    try { onCurrent = _virtualDesktopManager.IsWindowOnCurrentVirtualDesktop(hwnd); }
                    catch { onCurrent = true; }
                }

                if (shellCloaked || !onCurrent)
                {
                    bool movedViaCom = false;
                    if (_virtualDesktopManager != null)
                    {
                        IntPtr fg = NativeMethods.GetForegroundWindow();
                        if (fg != IntPtr.Zero && fg != hwnd)
                        {
                            try
                            {
                                Guid deskId = _virtualDesktopManager.GetWindowDesktopId(fg);
                                if (deskId != Guid.Empty)
                                {
                                    _virtualDesktopManager.MoveWindowToDesktop(hwnd, deskId);
                                    movedViaCom = true;
                                }
                            }
                            catch
                            {
                            }
                        }
                    }

                    bool stillOff = false;
                    if (!movedViaCom)
                    {
                        stillOff = true;
                    }
                    else
                    {
                        NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_CLOAKED, out cloaked, 4);
                        stillOff = (cloaked & NativeMethods.DWM_CLOAKED_SHELL) != 0;
                        if (!stillOff && _virtualDesktopManager != null)
                        {
                            try { stillOff = !_virtualDesktopManager.IsWindowOnCurrentVirtualDesktop(hwnd); }
                            catch { stillOff = false; }
                        }
                    }

                    if (stillOff)
                    {
                        // Re-map native HWND onto the active virtual desktop without stealing focus or clearing images.
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_HIDE);
                        NativeMethods.ShowWindow(hwnd, NativeMethods.SW_SHOWNOACTIVATE);
                    }

                    if (_isPinnedOnTop)
                    {
                        AssertTopmostNoActivate();
                    }
                }
            }
            catch
            {
            }
        }

        private void AssertTopmostNoActivate()
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return;
            NativeMethods.SetWindowPos(
                hwnd,
                NativeMethods.HWND_TOPMOST,
                0,
                0,
                0,
                0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            PlayEntrancePulse();
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (e.Key == Key.V)
                {
                    e.Handled = true;
                    PasteFromClipboard();
                }
                else if (e.Key == Key.C)
                {
                    e.Handled = true;
                    CopySelectedToClipboard();
                }
            }
        }

        private void Window_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.Bitmap))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null)
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        TryLoadImageFromFile(files[i]);
                    }
                }
            }
            else if (e.Data.GetDataPresent(DataFormats.Bitmap))
            {
                BitmapSource bmp = e.Data.GetData(DataFormats.Bitmap) as BitmapSource;
                if (bmp != null) AddImageSource(bmp, "Dropped Image");
            }
        }

        private void HeaderDrag_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && _isCollapsed)
            {
                SetCollapsedState(false);
                return;
            }
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void PasteButton_Click(object sender, RoutedEventArgs e)
        {
            PasteFromClipboard();
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            CopySelectedToClipboard();
        }

        private void CopyThumbMenu_Click(object sender, RoutedEventArgs e)
        {
            MenuItem mi = sender as MenuItem;
            ContextMenu cm = mi != null ? mi.Parent as ContextMenu : null;
            FrameworkElement target = cm != null ? cm.PlacementTarget as FrameworkElement : null;
            PinnedImageItem item = target != null ? target.DataContext as PinnedImageItem : null;
            CopyItemToClipboard(item ?? _selected);
        }

        private void BrowseImageBtn_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog dlg = new OpenFileDialog
            {
                Title = "Open Image to Check",
                Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true && dlg.FileNames != null)
            {
                for (int i = 0; i < dlg.FileNames.Length; i++)
                {
                    TryLoadImageFromFile(dlg.FileNames[i]);
                }
            }
        }

        private void ZoomToggleBtn_Click(object sender, RoutedEventArgs e)
        {
            _isFitMode = !_isFitMode;
            _imageZoomScale = 1.0;
            ApplyZoomLayout();
        }

        private void PreviewScroller_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (_selected == null) return;
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control || !_isFitMode)
            {
                e.Handled = true;
                _isFitMode = false;
                _imageZoomScale = Math.Max(0.25, Math.Min(4.0, _imageZoomScale * (e.Delta > 0 ? 1.15 : 0.87)));
                ApplyZoomLayout();
            }
        }

        private void PinTopBtn_Click(object sender, RoutedEventArgs e)
        {
            _isPinnedOnTop = !_isPinnedOnTop;
            Topmost = _isPinnedOnTop;
            UpdatePinButtonVisual();
            if (_isPinnedOnTop)
            {
                AssertTopmostNoActivate();
            }
            ShowToast(_isPinnedOnTop ? "Pinned on top" : "Unpinned");
        }

        private void UpdatePinButtonVisual()
        {
            PinTopLabel.Text = _isPinnedOnTop ? "📌 Pinned" : "Unpinned";
            PinTopBtn.Foreground = _isPinnedOnTop
                ? new SolidColorBrush(Color.FromRgb(189, 230, 252))
                : new SolidColorBrush(Color.FromRgb(155, 166, 182));
            PinTopBtn.Background = _isPinnedOnTop
                ? new SolidColorBrush(Color.FromArgb(31, 137, 207, 240))
                : new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
            PinTopBtn.BorderBrush = _isPinnedOnTop
                ? new SolidColorBrush(Color.FromArgb(85, 137, 207, 240))
                : new SolidColorBrush(Color.FromArgb(44, 255, 255, 255));
            PinTopBtn.ToolTip = _isPinnedOnTop
                ? "Pinned always on top across desktops — click to unpin"
                : "Not pinned on top — click to pin on top";
        }

        private void CollapseBoardBtn_Click(object sender, RoutedEventArgs e)
        {
            SetCollapsedState(true);
        }

        private void ExpandBoardBtn_Click(object sender, RoutedEventArgs e)
        {
            SetCollapsedState(false);
        }

        private void ThumbItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement fe = sender as FrameworkElement;
            PinnedImageItem item = fe != null ? fe.DataContext as PinnedImageItem : null;
            if (item != null) SelectItem(item);
        }

        private void RemoveThumbButton_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            FrameworkElement fe = sender as FrameworkElement;
            PinnedImageItem item = fe != null ? fe.DataContext as PinnedImageItem : null;
            if (item == null) return;

            int idx = _images.IndexOf(item);
            _images.Remove(item);
            if (_selected == item)
            {
                if (_images.Count > 0)
                {
                    SelectItem(_images[Math.Min(idx, _images.Count - 1)]);
                }
                else
                {
                    SelectItem(null);
                }
            }
            UpdateEmptyAndCounts();
            NotifyBoardChanged();
        }

        private void ClearAllBtn_Click(object sender, RoutedEventArgs e)
        {
            ClearImages();
        }

        private void CloseBoardBtn_Click(object sender, RoutedEventArgs e)
        {
            StopDesktopWatchTimer();
            Hide();
            NotifyBoardChanged();
        }

        public void ForceCloseWindow()
        {
            StopDesktopWatchTimer();
            _allowForceClose = true;
            try { Close(); } catch { }
        }

        private void Window_Closing(object sender, CancelEventArgs e)
        {
            // Hide instead of destroying pasted images unless app or test explicitly closes it.
            if (!_allowForceClose && Application.Current != null && !Application.Current.Dispatcher.HasShutdownStarted)
            {
                e.Cancel = true;
                StopDesktopWatchTimer();
                Hide();
                NotifyBoardChanged();
            }
        }
    }
}
