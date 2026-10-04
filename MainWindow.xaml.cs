using Microsoft.Win32;
using Moonsplice.Core;
using Moonsplice.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TopazWPF.Themes;
using TopazWPF.Windows;

namespace Moonsplice
{
    public partial class MainWindow : CustomChromeWindow
    {
        private FFmpegWrapper _ffmpeg;
        private VideoInfo? _currentVideoInfo;
        private string? _currentVideoPath;
        private List<VideoSegment> _segments;
        private DispatcherTimer _playbackTimer;
        private bool _isPlaying;
        private bool _isSeeking;
        private bool _isSeekbarDragging;
        private double _frameInterval; // Milliseconds per frame
        private double _lastRangeMin;
        private double _lastRangeMax;

        private AppSettings _settings;

        public MainWindow()
        {
            InitializeComponent();

            // Load settings
            _settings = AppSettings.Load();


            _ffmpeg = new FFmpegWrapper();
            _segments = new List<VideoSegment>();
            _playbackTimer = new DispatcherTimer();
            _playbackTimer.Interval = TimeSpan.FromMilliseconds(16); // ~60fps UI update
            _playbackTimer.Tick += PlaybackTimer_Tick;

            ApplySettings();

            // Initialize range tracking
            _lastRangeMin = 0;
            _lastRangeMax = 100;

            // Poll for RangeSlider changes (since events don't exist on the control)
            var rangeCheckTimer = new DispatcherTimer();
            rangeCheckTimer.Interval = TimeSpan.FromMilliseconds(100);
            rangeCheckTimer.Tick += (s, e) => CheckRangeSliderChanges();
            rangeCheckTimer.Start();

            //ThemeManager.SetPrimaryColor("#4867FF");
            //ThemeManager.SetSecondaryColor("#32094E");
            //ThemeManager.SetTertiaryColor("#07B8FF");


        }

        private void ApplySettings()
        {
            // Apply UI settings
            TopMostCheckBox.IsChecked = _settings.AlwaysOnTop;
            SplashCheckBox.IsChecked = _settings.ShowSplashScreen;
            FFmpegPathTextBox.Text = _settings.FFmpegPath;

            this.Topmost = _settings.AlwaysOnTop;


            // Apply transition setting
            switch (_settings.SegmentTransition)
            {
                case "None":
                    XFadeNone.IsChecked = true;
                    break;
                case "Black":
                    XFadeBlack.IsChecked = true;
                    break;
                case "Crossfade":
                    XFadeCombine.IsChecked = true;
                    break;
            }

            TransitionDurationTextBox.Text = _settings.TransitionDurationMs.ToString();

            // Load hotkeys from settings
            foreach (var kvp in _settings.Hotkeys)
            {
                if (Enum.TryParse<Key>(kvp.Value, out var key))
                {
                    _hotkeys[kvp.Key] = key;
                }
            }

            // Update hotkey textboxes
            HotkeySetStartTextBox.Text = KeyToDisplayString(_hotkeys["SetStart"]);
            HotkeySetEndTextBox.Text = KeyToDisplayString(_hotkeys["SetEnd"]);
            Hotkey5SecondBackTextBox.Text = KeyToDisplayString(_hotkeys["Jump5Back"]);
            Hotkey5SecondForwardTextBox.Text = KeyToDisplayString(_hotkeys["Jump5Forward"]);
            Hotkey15SecondBackTextBox.Text = KeyToDisplayString(_hotkeys["Jump15Back"]);
            Hotkey15SecondForwardTextBox.Text = KeyToDisplayString(_hotkeys["Jump15Forward"]);
            HotkeyAddSegmentTextBox.Text = KeyToDisplayString(_hotkeys["AddSegment"]);
            HotkeyPlayPauseTextBox.Text = KeyToDisplayString(_hotkeys["PlayPause"]);
        }

        private void SaveSettings()
        {
            if (TopMostCheckBox == null || FFmpegPathTextBox == null)
                return; // UI not fully loaded yet

            _settings.AlwaysOnTop = TopMostCheckBox.IsChecked.Value;
            _settings.ShowSplashScreen = SplashCheckBox.IsChecked.Value;
            _settings.FFmpegPath = FFmpegPathTextBox.Text;

            // Save transition mode
            if (XFadeNone?.IsChecked == true)
                _settings.SegmentTransition = "None";
            else if (XFadeBlack?.IsChecked == true)
                _settings.SegmentTransition = "Black";
            else if (XFadeCombine?.IsChecked == true)
                _settings.SegmentTransition = "Crossfade";

            // Save hotkeys
            _settings.Hotkeys.Clear();
            foreach (var kvp in _hotkeys)
            {
                _settings.Hotkeys[kvp.Key] = kvp.Value.ToString();
            }

            _settings.Save();
        }

        private void VisitWebsiteButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://github.com/stephenmthomas/moonsplice/issues",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open website: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void ViewSourceButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://github.com/stephenmthomas/moonsplice",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Could not open source code: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        #region Video Loading

        private async void Window_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0)
                {
                    await LoadVideoAsync(files[0]);
                }

            }
        }

        private async void VideoPlaceholder_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Video Files|*.mp4;*.avi;*.mkv;*.mov;*.wmv|All Files|*.*",
                Title = "Select Video File"
            };

            AllowNativeChromeMessages = true;
            var result = dialog.ShowDialog();
            AllowNativeChromeMessages = false;

            if (result == true)
            {
                await LoadVideoAsync(dialog.FileName);
            }
        }

        private async System.Threading.Tasks.Task LoadVideoAsync(string filePath)
        {


            try
            {
                if (!File.Exists(filePath))
                {
                    AllowNativeChromeMessages = true;
                    MessageBox.Show("File not found!", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    AllowNativeChromeMessages = false;
                    return;
                }

                // Get video info from FFmpeg
                _currentVideoInfo = await _ffmpeg.GetVideoInfoAsync(filePath);
                if (_currentVideoInfo == null)
                {
                    AllowNativeChromeMessages = true;
                    MessageBox.Show("Could not read video information. Make sure FFmpeg is installed.",
                        "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    AllowNativeChromeMessages = false;
                    return;
                }

                // Load video into MediaElement
                _currentVideoPath = filePath;
                if (VideoPlayer != null)
                {
                    VideoPlayer.Source = new Uri(filePath);
                    VideoPlayer.Play();

                }

                if (VideoPlaceholder != null)
                {
                    VideoPlaceholder.Visibility = Visibility.Collapsed;
                }

                // Calculate frame interval for frame-accurate seeking
                _frameInterval = 1000.0 / _currentVideoInfo.FrameRate;

                // Setup timeline
                TimelineSlider.Maximum = _currentVideoInfo.Duration.TotalMilliseconds;
                TimelineSlider.RangeMax = _currentVideoInfo.Duration.TotalMilliseconds;



                UpdateTimeDisplays();

                this.Title = $"Moonsplice - {Path.GetFileName(filePath)}";
            }
            catch (Exception ex)
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show($"Error loading video: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                AllowNativeChromeMessages = false;
            }
        }

        private void VideoPlayer_MediaOpened(object sender, RoutedEventArgs e)
        {

            if (VideoPlayer != null)
            {
                VideoPlayer.Volume = VolumeSlider.Value / 100.0;


                VideoPlayer.Position = TimeSpan.FromMilliseconds(0);
                VideoPlayer.Pause();

            }
        }

        private void VideoPlayer_MediaEnded(object sender, RoutedEventArgs e)
        {
            StopPlayback();
            if (VideoPlayer != null)
            {
                VideoPlayer.Position = TimeSpan.FromMilliseconds(TimelineSlider.Minimum);
                SeekTo(TimeSpan.FromMilliseconds(TimelineSlider.Minimum));
            }
        }

        #endregion

        #region Playback Controls

        private void PlayButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            // Sync to the yellow seek marker position
            var seekMs = Math.Clamp(TimelineSlider.SeekPosition, TimelineSlider.Minimum, TimelineSlider.Maximum);

            // If at or past the end, reset to start
            if (seekMs >= TimelineSlider.Maximum)
                seekMs = TimelineSlider.Minimum;

            VideoPlayer.Position = TimeSpan.FromMilliseconds(seekMs);
            TimelineSlider.SeekPosition = seekMs;

            VideoPlayer.Play();
            _isPlaying = true;
            _playbackTimer.Start();

            PlayButton.Visibility = Visibility.Collapsed;
            PauseButton.Visibility = Visibility.Visible;
        }

        private void PauseButton_Click(object sender, RoutedEventArgs e)
        {
            StopPlayback();
        }

        private void StopPlayback()
        {
            if (VideoPlayer != null)
            {
                VideoPlayer.Pause();
            }
            _isPlaying = false;
            _playbackTimer.Stop();

            PlayButton.Visibility = Visibility.Visible;
            PauseButton.Visibility = Visibility.Collapsed;
        }

        private void PlaybackTimer_Tick(object? sender, EventArgs e)
        {
            if (!_isSeeking && VideoPlayer?.Source != null)
            {
                var currentMs = VideoPlayer.Position.TotalMilliseconds;

                // Stop at video end
                if (currentMs >= TimelineSlider.Maximum)
                {
                    StopPlayback();
                    VideoPlayer.Position = TimeSpan.FromMilliseconds(TimelineSlider.Maximum);
                    return;
                }

                // Update seek position (don't fight the user's drag)
                if (!_isSeekbarDragging)
                {
                    TimelineSlider.SeekPosition = currentMs;
                }

                UpdateTimeDisplays();
            }
        }

        private void SkipBackButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            var newPosition = VideoPlayer.Position - TimeSpan.FromSeconds(5);
            if (newPosition < TimeSpan.FromMilliseconds(TimelineSlider.Minimum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Minimum);

            VideoPlayer.Position = newPosition;

            SeekTo(newPosition);
        }

        private void SkipForwardButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            var newPosition = VideoPlayer.Position + TimeSpan.FromSeconds(5);
            if (newPosition > TimeSpan.FromMilliseconds(TimelineSlider.Maximum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Maximum);

            VideoPlayer.Position = newPosition;

            SeekTo(newPosition);
        }

        private void FrameBackButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            var newPosition = VideoPlayer.Position - TimeSpan.FromMilliseconds(_frameInterval);
            if (newPosition < TimeSpan.FromMilliseconds(TimelineSlider.Minimum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Minimum);

            VideoPlayer.Position = newPosition;

            SeekTo(newPosition);
        }

        private void FrameForwardButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            var newPosition = VideoPlayer.Position + TimeSpan.FromMilliseconds(_frameInterval);
            if (newPosition > TimeSpan.FromMilliseconds(TimelineSlider.Maximum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Maximum);

            VideoPlayer.Position = newPosition;

            SeekTo(newPosition);
        }

        private void VolumeButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer.Volume > 0)
            {
                VideoPlayer.Volume = 0;
                VolumeSlider.Value = 0;
                VolumeButton.Content = "\uE74F"; // Muted icon
            }
            else
            {
                VideoPlayer.Volume = 0.7;
                VolumeSlider.Value = 70;
                VolumeButton.Content = "\uE767"; // Volume icon
            }
        }

        private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (VideoPlayer != null)
            {
                VideoPlayer.Volume = VolumeSlider.Value / 100.0;
            }

            if (VolumeButton != null)
            {
                VolumeButton.Content = VolumeSlider.Value > 0 ? "\uE767" : "\uE74F";
            }
        }

        #endregion

        #region Timeline Management

        private void SetStartButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            TimelineSlider.RangeMin = VideoPlayer.Position.TotalMilliseconds;
        }

        private void SetEndButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            TimelineSlider.RangeMax = VideoPlayer.Position.TotalMilliseconds;
        }

        private void UpdateTimeDisplays()
        {
            if (_currentVideoInfo == null) return;

            var startTime = TimeSpan.FromMilliseconds(TimelineSlider.RangeMin);
            var endTime = TimeSpan.FromMilliseconds(TimelineSlider.RangeMax);
            var duration = endTime - startTime;

            if (StartTimeText != null)
                StartTimeText.Text = FormatTime(startTime);

            if (EndTimeText != null)
                EndTimeText.Text = FormatTime(endTime);

            if (DurationText != null)
                DurationText.Text = $"Duration: {FormatTime(duration)}";

            // Update current playback time
            if (CurrentTimeText != null && VideoPlayer?.Source != null)
            {
                CurrentTimeText.Text = FormatTime(VideoPlayer.Position);
            }
        }

        private string FormatTime(TimeSpan time)
        {
            return $"{(int)time.TotalHours:D2}:{time.Minutes:D2}:{time.Seconds:D2}.{time.Milliseconds / 10:D2}";
        }

        #endregion

        #region Segment Management

        private void AddSegmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentVideoPath == null || _currentVideoInfo == null)
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show("Please load a video first.", "No Video",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                AllowNativeChromeMessages = false;
                return;
            }

            var startTime = TimeSpan.FromMilliseconds(TimelineSlider.RangeMin);
            var endTime = TimeSpan.FromMilliseconds(TimelineSlider.RangeMax);

            if (endTime <= startTime)
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show("End time must be after start time.", "Invalid Range",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                AllowNativeChromeMessages = false;
                return;
            }

            var segment = new VideoSegment
            {
                Id = _segments.Count + 1,
                StartTime = startTime,
                EndTime = endTime
            };

            _segments.Add(segment);
            AddSegmentToPanel(segment);

            // Reset range markers to full video extent (keep seek marker where it is)
            TimelineSlider.RangeMin = TimelineSlider.Minimum;
            TimelineSlider.RangeMax = TimelineSlider.Maximum;

            // Generate thumbnail 
            //_ = GenerateThumbnailAsync(segment);
            _ = CaptureThumbnailFromPlayer(segment);
        }

        private async System.Threading.Tasks.Task CaptureThumbnailFromPlayer(VideoSegment segment)
        {
            if (VideoPlayer?.Source == null) return;

            try
            {
                // Store current position and playing state
                var previousPosition = VideoPlayer.Position;
                var wasPlaying = _isPlaying;

                if (wasPlaying)
                {
                    VideoPlayer.Pause();
                    _isPlaying = false;
                }

                // Seek to segment start
                VideoPlayer.Position = segment.StartTime;

                // Wait for frame to render
                await Task.Delay(100);

                // Capture the frame
                var bitmap = await CaptureVideoFrame();

                if (bitmap != null)
                {
                    segment.Thumbnail = bitmap;
                    RefreshSegmentCard(segment);
                    System.Diagnostics.Debug.WriteLine($"✓ Thumbnail captured for segment {segment.Id}");
                }

                // Return to previous position
                VideoPlayer.Position = previousPosition;

                if (wasPlaying)
                {
                    VideoPlayer.Play();
                    _isPlaying = true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"✗ Failed to capture thumbnail: {ex.Message}");
                StatusBarText.Text = "Failed to capture thumbnail.";
            }
        }

        private async Task<BitmapImage?> CaptureVideoFrame()
        {
            try
            {
                // Force the frame to render
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                await Task.Delay(50);

                // Create a render target bitmap from the MediaElement
                var renderBitmap = new RenderTargetBitmap(
                    (int)VideoPlayer.ActualWidth,
                    (int)VideoPlayer.ActualHeight,
                    96, 96,
                    PixelFormats.Pbgra32);

                renderBitmap.Render(VideoPlayer);

                // Convert to BitmapImage
                var encoder = new JpegBitmapEncoder { QualityLevel = 90 };
                encoder.Frames.Add(BitmapFrame.Create(renderBitmap));

                using (var stream = new MemoryStream())
                {
                    encoder.Save(stream);
                    stream.Position = 0;

                    var bitmapImage = new BitmapImage();
                    bitmapImage.BeginInit();
                    bitmapImage.CacheOption = BitmapCacheOption.OnLoad;
                    bitmapImage.StreamSource = stream;
                    bitmapImage.EndInit();
                    bitmapImage.Freeze();

                    return bitmapImage;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Frame capture failed: {ex.Message}");
                StatusBarText.Text = "Failed to capture thumbnail.";
                return null;
            }
        }

        private async System.Threading.Tasks.Task GenerateThumbnailAsync(VideoSegment segment)
        {


            if (_currentVideoPath == null) return;

            try
            {
                var thumbnailPath = Path.Combine(Path.GetTempPath(), $"moonsplice_thumb_{segment.Id}.jpg");

                // Seek slightly ahead (0.1s) to avoid black frames at the very start
                var thumbnailTime = segment.StartTime + TimeSpan.FromMilliseconds(100);
                if (thumbnailTime >= segment.EndTime)
                    thumbnailTime = segment.StartTime;



                var success = await _ffmpeg.ExtractThumbnailAsync(_currentVideoPath, thumbnailPath, thumbnailTime);


                if (success && File.Exists(thumbnailPath))
                {
                    // Add delay to ensure file is fully written
                    await Task.Delay(100);

                    await Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            var bitmap = new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                            bitmap.UriSource = new Uri(thumbnailPath);
                            bitmap.EndInit();
                            bitmap.Freeze(); // Important for cross-thread access

                            segment.Thumbnail = bitmap;

                            // Update the segment card UI
                            RefreshSegmentCard(segment);

                            System.Diagnostics.Debug.WriteLine($"Thumbnail generated for segment {segment.Id}");
                            StatusBarText.Text = "Generated thumbnail.";
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Failed to load thumbnail bitmap: {ex.Message}");
                        }
                    });
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"FFmpeg thumbnail extraction failed for segment {segment.Id}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to generate thumbnail: {ex.Message}");
            }
        }

        private void AddSegmentToPanel(VideoSegment segment)
        {
            var card = CreateSegmentCard(segment);
            SegmentsPanel.Children.Add(card);
        }

        private Border CreateSegmentCard(VideoSegment segment)
        {
            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("Theme.Brush.Surface.Base"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("Theme.Brush.Border.Default"),
                BorderThickness = new Thickness(1),
                CornerRadius = (CornerRadius)FindResource("Theme.Radius.Medium"),
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(3),
                Tag = segment
            };

            var grid = new Grid();
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Duration
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Thumbnail
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Time range
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Buttons

            // Duration text (top)
            var durationText = new TextBlock
            {
                Text = $"Δ: {segment.DurationFormatted}",
                FontSize = 9,
                Foreground = (System.Windows.Media.Brush)FindResource("Theme.Brush.Text.Primary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 3)
            };
            Grid.SetRow(durationText, 0);

            // Thumbnail (center) - use Image with UniformToFill to crop properly
            var thumbnailBorder = new Border
            {
                Width = 160,
                Height = 90,
                Background = (System.Windows.Media.Brush)FindResource("Theme.Brush.Surface.Dark"),
                CornerRadius = (CornerRadius)FindResource("Theme.Radius.Small"),
                Margin = new Thickness(0, 0, 0, 3),
                HorizontalAlignment = HorizontalAlignment.Center,
                ClipToBounds = true // Important for cropping
            };
            Grid.SetRow(thumbnailBorder, 1);

            // Placeholder content (will be replaced by thumbnail)
            var thumbnailContent = new TextBlock
            {
                Text = segment.Id.ToString(),
                FontSize = 32,
                FontWeight = FontWeights.Bold,
                Foreground = (System.Windows.Media.Brush)FindResource("Theme.Brush.Text.Tertiary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            thumbnailBorder.Child = thumbnailContent;

            // Time range text (below thumbnail)
            var rangeText = new TextBlock
            {
                Text = segment.TimeRangeFormatted,
                FontSize = 8,
                Foreground = (System.Windows.Media.Brush)FindResource("Theme.Brush.Text.Secondary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 3)
            };
            Grid.SetRow(rangeText, 2);

            // Button panel (bottom)
            var buttonPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            Grid.SetRow(buttonPanel, 3);

            // Play button
            var playBtn = CreateSegmentButton("\uE768", "Play Segment", (s, e) => PlaySegment(segment));
            buttonPanel.Children.Add(playBtn);

            // Move Up button
            var upBtn = CreateSegmentButton("\uE64C", "Move Up", (s, e) => MoveSegmentUp(segment));
            buttonPanel.Children.Add(upBtn);

            // Move Down button
            var downBtn = CreateSegmentButton("\uE64B", "Move Down", (s, e) => MoveSegmentDown(segment));
            buttonPanel.Children.Add(downBtn);

            // Delete button
            var deleteBtn = CreateSegmentButton("\uE74D", "Delete Segment", (s, e) => DeleteSegment(segment));
            deleteBtn.Margin = new Thickness(0);
            buttonPanel.Children.Add(deleteBtn);

            grid.Children.Add(durationText);
            grid.Children.Add(thumbnailBorder);
            grid.Children.Add(rangeText);
            grid.Children.Add(buttonPanel);
            card.Child = grid;

            return card;
        }
        private Button CreateSegmentButton(string icon, string tooltip, RoutedEventHandler clickHandler)
        {
            var button = new Button
            {
                Content = icon,
                ToolTip = tooltip,
                Width = 24,
                Height = 24,
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons"),
                FontWeight = FontWeights.Thin,
                FontSize = 12,
                Style = (Style)FindResource("OutlineButtonStyle"),
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 3, 0)
            };
            button.Click += clickHandler;
            return button;
        }

        private void RefreshSegmentCard(VideoSegment segment)
        {
            // Find and refresh the card for this segment
            foreach (Border card in SegmentsPanel.Children)
            {
                if (card.Tag == segment && segment.Thumbnail != null)
                {
                    var grid = (Grid)card.Child;
                    var thumbnailBorder = (Border)grid.Children[1]; // Thumbnail is now second child (index 1)

                    var image = new Image
                    {
                        Source = segment.Thumbnail,
                        Stretch = System.Windows.Media.Stretch.UniformToFill, // Crop to fill
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    thumbnailBorder.Child = image;
                    break;
                }
            }
        }
        private void PlaySegment(VideoSegment segment)
        {
            if (VideoPlayer?.Source == null) return;

            TimelineSlider.RangeMin = segment.StartTime.TotalMilliseconds;
            TimelineSlider.RangeMax = segment.EndTime.TotalMilliseconds;
            VideoPlayer.Position = segment.StartTime;
            SeekTo(segment.StartTime);
            PlayButton_Click(PlayButton, new RoutedEventArgs());
        }

        private void MoveSegmentUp(VideoSegment segment)
        {
            var index = _segments.IndexOf(segment);
            if (index > 0)
            {
                _segments.RemoveAt(index);
                _segments.Insert(index - 1, segment);
                RefreshSegmentsList();
            }
        }

        private void MoveSegmentDown(VideoSegment segment)
        {
            var index = _segments.IndexOf(segment);
            if (index < _segments.Count - 1)
            {
                _segments.RemoveAt(index);
                _segments.Insert(index + 1, segment);
                RefreshSegmentsList();
            }
        }

        private void DeleteSegment(VideoSegment segment)
        {
            AllowNativeChromeMessages = true;
            var result = MessageBox.Show($"Delete segment {segment.Id}?", "Confirm Delete",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            AllowNativeChromeMessages = false;

            if (result == MessageBoxResult.Yes)
            {
                _segments.Remove(segment);
                RefreshSegmentsList();
            }
        }

        private void RefreshSegmentsList()
        {
            SegmentsPanel.Children.Clear();

            // Reassign IDs
            for (int i = 0; i < _segments.Count; i++)
            {
                _segments[i].Id = i + 1;
                AddSegmentToPanel(_segments[i]);
            }
            SegmentCountText.Text = $"{_segments.Count} segments";
        }


        private double _playbackSpeed = 1.0;

        private void DecreaseRateButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            // Decrease by 0.25x, minimum 0.25x
            _playbackSpeed = Math.Max(0.25, _playbackSpeed - 0.25);
            VideoPlayer.SpeedRatio = _playbackSpeed;

            // Optional: Update button tooltip or show speed indicator
            System.Diagnostics.Debug.WriteLine($"Playback speed: {_playbackSpeed}x");
            PlaybackSpeedText.Text = $"{_playbackSpeed:F2}×";
        }

        private void IncreaseRateButton_Click(object sender, RoutedEventArgs e)
        {
            if (VideoPlayer?.Source == null) return;

            // Increase by 0.25x, maximum 2.0x
            _playbackSpeed = Math.Min(2.0, _playbackSpeed + 0.25);
            VideoPlayer.SpeedRatio = _playbackSpeed;

            // Optional: Update button tooltip or show speed indicator
            System.Diagnostics.Debug.WriteLine($"Playback speed: {_playbackSpeed}x");
            PlaybackSpeedText.Text = $"{_playbackSpeed:F2}×";
        }

        private void PreviousSegmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (_segments.Count == 0 || VideoPlayer?.Source == null) return;

            var currentTime = VideoPlayer.Position;
            var previousSegment = _segments.LastOrDefault(s => s.StartTime < currentTime);

            if (previousSegment != null)
            {
                PlaySegment(previousSegment);
            }
        }

        private void NextSegmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (_segments.Count == 0 || VideoPlayer?.Source == null) return;

            var currentTime = VideoPlayer.Position;
            var nextSegment = _segments.FirstOrDefault(s => s.StartTime > currentTime);

            if (nextSegment != null)
            {
                PlaySegment(nextSegment);
            }
        }

        #endregion

        #region Seekbar & Playhead

        private void CheckRangeSliderChanges()
        {
            if (TimelineSlider.RangeMin != _lastRangeMin || TimelineSlider.RangeMax != _lastRangeMax)
            {
                bool rangeMinChanged = TimelineSlider.RangeMin != _lastRangeMin;
                bool rangeMaxChanged = TimelineSlider.RangeMax != _lastRangeMax;

                _lastRangeMin = TimelineSlider.RangeMin;
                _lastRangeMax = TimelineSlider.RangeMax;
                UpdateTimeDisplays();

                // Update video preview when dragging range thumbs (but DON'T move yellow marker)
                if (!_isPlaying && VideoPlayer?.Source != null)
                {
                    if (rangeMinChanged)
                    {
                        // Preview the start position WITHOUT updating SeekPosition
                        VideoPlayer.Position = TimeSpan.FromMilliseconds(TimelineSlider.RangeMin);
                    }
                    else if (rangeMaxChanged)
                    {
                        // Preview the end position WITHOUT updating SeekPosition
                        VideoPlayer.Position = TimeSpan.FromMilliseconds(TimelineSlider.RangeMax);
                    }
                }
            }
        }



        private void TimelineSlider_SeekDragStarted(object sender, RoutedEventArgs e)
        {
            _isSeekbarDragging = true;
        }

        private void TimelineSlider_SeekDragCompleted(object sender, RoutedEventArgs e)
        {
            _isSeekbarDragging = false;
            if (VideoPlayer?.Source != null)
            {
                VideoPlayer.Position = TimeSpan.FromMilliseconds(TimelineSlider.SeekPosition);
            }
        }
        private void TimelineSlider_SeekPositionChanged(object sender, RoutedEventArgs e)
        {
            // Update current time display even when video is paused
            if (CurrentTimeText != null)
            {
                CurrentTimeText.Text = FormatTime(TimeSpan.FromMilliseconds(TimelineSlider.SeekPosition));
            }

            // If user is dragging, live preview the frame
            if (_isSeekbarDragging && VideoPlayer?.Source != null)
            {
                VideoPlayer.Position = TimeSpan.FromMilliseconds(TimelineSlider.SeekPosition);
            }
        }

        /// <summary>
        /// Seek video to a specific time and update the seek position indicator
        /// </summary>
        private void SeekTo(TimeSpan position)
        {
            if (VideoPlayer?.Source == null) return;

            var ms = position.TotalMilliseconds;
            ms = Math.Clamp(ms, TimelineSlider.Minimum, TimelineSlider.Maximum);

            VideoPlayer.Position = TimeSpan.FromMilliseconds(ms);
            TimelineSlider.SeekPosition = ms;
        }






        #endregion

        #region Export

        private async void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            if (_currentVideoPath == null || _segments.Count == 0)
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show("Please load a video and add at least one segment before exporting.",
                    "Nothing to Export", MessageBoxButton.OK, MessageBoxImage.Information);
                AllowNativeChromeMessages = false;
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "MP4 Video|*.mp4|All Files|*.*",
                Title = "Export Spliced Video",
                FileName = $"{Path.GetFileNameWithoutExtension(_currentVideoPath)}_spliced.mp4"
            };

            AllowNativeChromeMessages = true;
            var dialogResult = dialog.ShowDialog();
            AllowNativeChromeMessages = false;

            if (dialogResult != true) return;

            var outputPath = dialog.FileName;

            ExportButton.IsEnabled = false;
            StatusBarText.Text = "Starting export...";

            try
            {
                if (_segments.Count == 1)
                {
                    // Single segment: just extract it directly
                    var seg = _segments[0];
                    StatusBarText.Text = "Extracting segment...";
                    var success = await _ffmpeg.ExtractSegmentAsync(_currentVideoPath, outputPath, seg.StartTime, seg.EndTime);

                    if (success)
                    {
                        StatusBarText.Text = "Export complete!";
                        AllowNativeChromeMessages = true;
                        MessageBox.Show($"Export complete!\n{outputPath}", "Success",
                            MessageBoxButton.OK, MessageBoxImage.Information);
                        AllowNativeChromeMessages = false;
                    }
                    else
                    {
                        StatusBarText.Text = "Export failed.";
                        AllowNativeChromeMessages = true;
                        MessageBox.Show("FFmpeg export failed. Check the FFmpeg path in Settings.",
                            "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                        AllowNativeChromeMessages = false;
                    }
                }
                else
                {
                    // Multiple segments: extract each, then concatenate with transition
                    var tempFiles = new List<string>();

                    try
                    {
                        for (int i = 0; i < _segments.Count; i++)
                        {
                            var seg = _segments[i];
                            var tempPath = Path.Combine(Path.GetTempPath(), $"moonsplice_seg_{i}_{Guid.NewGuid():N}.mp4");
                            tempFiles.Add(tempPath);

                            StatusBarText.Text = $"Cutting segment {i + 1}/{_segments.Count}...";

                            var success = await _ffmpeg.ExtractSegmentAsync(_currentVideoPath, tempPath, seg.StartTime, seg.EndTime);
                            if (!success)
                            {
                                StatusBarText.Text = "Export failed.";
                                AllowNativeChromeMessages = true;
                                MessageBox.Show($"Failed to extract segment {i + 1}.",
                                    "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                                AllowNativeChromeMessages = false;
                                return;
                            }
                        }

                        bool joinSuccess;

                        // In ExportButton_Click for Splicer:
                        var transitionMode = _settings.SegmentTransition;
                        var transitionDurationSeconds = _settings.TransitionDurationMs / 1000.0;

                        if (transitionMode == "Crossfade" && tempFiles.Count > 1)
                        {
                            StatusBarText.Text = "Applying crossfade transitions (this may take a while)...";
                            joinSuccess = await _ffmpeg.ConcatenateWithCrossfadeAsync(tempFiles.ToArray(), outputPath, transitionDurationSeconds);
                        }
                        else if (transitionMode == "Black" && tempFiles.Count > 1)
                        {
                            StatusBarText.Text = "Applying fade to black transitions...";
                            joinSuccess = await _ffmpeg.ConcatenateWithFadeToBlackAsync(tempFiles.ToArray(), outputPath, transitionDurationSeconds);
                        }
                        else
                        {
                            StatusBarText.Text = "Concatenating segments...";
                            joinSuccess = await _ffmpeg.ConcatenateVideosAsync(tempFiles.ToArray(), outputPath);
                        }

                        if (joinSuccess)
                        {
                            StatusBarText.Text = "Export complete!";
                            AllowNativeChromeMessages = true;
                            MessageBox.Show($"Export complete!\n{outputPath}", "Success",
                                MessageBoxButton.OK, MessageBoxImage.Information);
                            AllowNativeChromeMessages = false;
                        }
                        else
                        {
                            StatusBarText.Text = "Export failed.";
                            AllowNativeChromeMessages = true;
                            MessageBox.Show("FFmpeg failed to join segments. Check the FFmpeg path in Settings.",
                                "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                            AllowNativeChromeMessages = false;
                        }
                    }
                    finally
                    {
                        // Clean up temp files
                        foreach (var tempFile in tempFiles)
                        {
                            try { if (File.Exists(tempFile)) File.Delete(tempFile); }
                            catch { }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                StatusBarText.Text = "Export error.";
                AllowNativeChromeMessages = true;
                MessageBox.Show($"Export error: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                AllowNativeChromeMessages = false;
            }
            finally
            {
                ExportButton.IsEnabled = true;
                StatusBarText.Text = "Ready";
            }
        }
        #endregion

        #region Navigation & Settings

        private void NavButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string indexStr)
            {
                if (int.TryParse(indexStr, out int index))
                {
                    MainTabControl.SelectedIndex = index;
                }

                foreach (var child in TabSwitches.Children.OfType<Button>())
                {
                    child.Style = (child == button)
                        ? (Style)FindResource("CaptionBarNavButtonActiveStyle")
                        : (Style)FindResource("CaptionBarNavButtonStyle");
                }
            }
        }


        private void TopMostToggle(object sender, RoutedEventArgs e)
        {
            this.Topmost = TopMostCheckBox.IsChecked.Value;
            SaveSettings();
        }


        private void SplashToggle(object sender, RoutedEventArgs e)
        {
            SaveSettings();
        }


        private void BrowseFFmpegButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Executable Files|*.exe|All Files|*.*",
                Title = "Select FFmpeg Executable"
            };

            AllowNativeChromeMessages = true;
            var result = dialog.ShowDialog();
            AllowNativeChromeMessages = false;

            if (result == true)
            {
                if (FFmpegPathTextBox != null)
                {
                    FFmpegPathTextBox.Text = dialog.FileName;
                    _ffmpeg = new FFmpegWrapper(dialog.FileName);
                    SaveSettings();
                }
            }
        }


        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            base.OnClosing(e);
            SaveSettings();
        }

        #endregion

        #region Hotkey System

        private Dictionary<string, Key> _hotkeys = new Dictionary<string, Key>
            {
                { "SetStart", Key.OemOpenBrackets },      // [
                { "SetEnd", Key.OemCloseBrackets },       // ]
                { "Jump5Back", Key.OemComma },            // ,
                { "Jump5Forward", Key.OemPeriod },        // .
                { "Jump15Back", Key.K },
                { "Jump15Forward", Key.L },
                { "AddSegment", Key.Enter },
                { "PlayPause", Key.Space }
            };

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            // Don't process hotkeys if user is typing in a textbox (except our hotkey config boxes)
            if (e.OriginalSource is TextBox textBox && !textBox.IsReadOnly)
                return;

            // Arrow keys (hardcoded)
            if (e.Key == Key.Left)
            {
                FrameBackButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Right)
            {
                FrameForwardButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Up)
            {
                AdjustVolume(5); // +5%
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Down)
            {
                AdjustVolume(-5); // -5%
                e.Handled = true;
                return;
            }

            // Custom hotkeys
            if (_hotkeys["SetStart"] == e.Key)
            {
                SetStartButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (_hotkeys["SetEnd"] == e.Key)
            {
                SetEndButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (_hotkeys["Jump5Back"] == e.Key)
            {
                Jump5SecondsBack();
                e.Handled = true;
            }
            else if (_hotkeys["Jump5Forward"] == e.Key)
            {
                Jump5SecondsForward();
                e.Handled = true;
            }
            else if (_hotkeys["Jump15Back"] == e.Key)
            {
                Jump15SecondsBack();
                e.Handled = true;
            }
            else if (_hotkeys["Jump15Forward"] == e.Key)
            {
                Jump15SecondsForward();
                e.Handled = true;
            }
            else if (_hotkeys["AddSegment"] == e.Key)
            {
                AddSegmentButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (_hotkeys["PlayPause"] == e.Key)
            {
                TogglePlayPause();
                e.Handled = true;
            }
        }
        private void HotkeyTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            e.Handled = true;

            if (sender is TextBox textBox && textBox.Tag is string action)
            {
                if (e.Key == Key.Left || e.Key == Key.Right || e.Key == Key.Up || e.Key == Key.Down)
                    return;

                string keyText = KeyToDisplayString(e.Key);
                textBox.Text = keyText;

                _hotkeys[action] = e.Key;
                SaveSettings(); // Auto-save on change
            }
        }

        private string KeyToDisplayString(Key key)
        {
            return key switch
            {
                Key.Space => "Space",
                Key.Enter => "Enter",
                Key.OemOpenBrackets => "[",
                Key.OemCloseBrackets => "]",
                Key.OemComma => ",",
                Key.OemPeriod => ".",
                Key.OemQuestion => "/",
                Key.OemSemicolon => ";",
                Key.OemQuotes => "'",
                Key.OemMinus => "-",
                Key.OemPlus => "+",
                _ => key.ToString()
            };
        }

        private void TogglePlayPause()
        {
            if (_isPlaying)
                PauseButton_Click(this, new RoutedEventArgs());
            else
                PlayButton_Click(this, new RoutedEventArgs());
        }

        private void Jump5SecondsBack()
        {
            if (VideoPlayer?.Source == null) return;
            var newPosition = VideoPlayer.Position - TimeSpan.FromSeconds(5);
            if (newPosition < TimeSpan.FromMilliseconds(TimelineSlider.Minimum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Minimum);
            SeekTo(newPosition);
        }

        private void Jump5SecondsForward()
        {
            if (VideoPlayer?.Source == null) return;
            var newPosition = VideoPlayer.Position + TimeSpan.FromSeconds(5);
            if (newPosition > TimeSpan.FromMilliseconds(TimelineSlider.Maximum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Maximum);
            SeekTo(newPosition);
        }

        private void Jump15SecondsBack()
        {
            if (VideoPlayer?.Source == null) return;
            var newPosition = VideoPlayer.Position - TimeSpan.FromSeconds(15);
            if (newPosition < TimeSpan.FromMilliseconds(TimelineSlider.Minimum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Minimum);
            SeekTo(newPosition);
        }

        private void Jump15SecondsForward()
        {
            if (VideoPlayer?.Source == null) return;
            var newPosition = VideoPlayer.Position + TimeSpan.FromSeconds(15);
            if (newPosition > TimeSpan.FromMilliseconds(TimelineSlider.Maximum))
                newPosition = TimeSpan.FromMilliseconds(TimelineSlider.Maximum);
            SeekTo(newPosition);
        }

        private void AdjustVolume(double delta)
        {
            if (VolumeSlider == null) return;
            var newVolume = VolumeSlider.Value + delta;
            VolumeSlider.Value = Math.Clamp(newVolume, 0, 100);
        }

        #endregion

        #region Joiner Tab

        private List<JoinItem> _joinItems = new List<JoinItem>();

        private void JoinPanel_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private async void JoinPanel_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                foreach (var file in files)
                {
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext == ".mp4" || ext == ".mkv" || ext == ".avi" || ext == ".mov" || ext == ".wmv")
                    {
                        await AddJoinItemAsync(file);
                    }
                }
            }
        }

        private async void JoinAddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Video Files|*.mp4;*.avi;*.mkv;*.mov;*.wmv|All Files|*.*",
                Title = "Select Video Files to Join",
                Multiselect = true
            };

            AllowNativeChromeMessages = true;
            var result = dialog.ShowDialog();
            AllowNativeChromeMessages = false;

            if (result == true)
            {
                foreach (var file in dialog.FileNames)
                {
                    await AddJoinItemAsync(file);
                }
            }
        }

        private async System.Threading.Tasks.Task AddJoinItemAsync(string filePath)
        {
            try
            {
                var info = await _ffmpeg.GetVideoInfoAsync(filePath);
                if (info == null)
                {
                    System.Diagnostics.Debug.WriteLine($"Could not read video info: {filePath}");
                    return;
                }

                var item = new JoinItem
                {
                    Id = _joinItems.Count + 1,
                    FilePath = filePath,
                    FileName = Path.GetFileName(filePath),
                    Duration = info.Duration,
                    TrimStart = TimeSpan.Zero,
                    TrimEnd = info.Duration,
                    FrameRate = info.FrameRate,
                    Width = info.Width,
                    Height = info.Height
                };

                _joinItems.Add(item);
                AddJoinCardToPanel(item);
                UpdateJoinTotals();

                // Generate thumbnail
                await GenerateJoinThumbnailAsync(item);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to add join item: {ex.Message}");
            }
        }

        private async System.Threading.Tasks.Task GenerateJoinThumbnailAsync(JoinItem item)
        {
            try
            {
                var thumbnailPath = Path.Combine(Path.GetTempPath(), $"moonsplice_join_thumb_{item.Id}_{Guid.NewGuid():N}.jpg");
                var thumbnailTime = item.TrimStart + TimeSpan.FromMilliseconds(100);
                if (thumbnailTime >= item.TrimEnd)
                    thumbnailTime = item.TrimStart;

                var success = await _ffmpeg.ExtractThumbnailAsync(item.FilePath, thumbnailPath, thumbnailTime);

                if (success && File.Exists(thumbnailPath))
                {
                    await Task.Delay(100);

                    await Dispatcher.InvokeAsync(() =>
                    {
                        try
                        {
                            var bitmap = new BitmapImage();
                            bitmap.BeginInit();
                            bitmap.CacheOption = BitmapCacheOption.OnLoad;
                            bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                            bitmap.UriSource = new Uri(thumbnailPath);
                            bitmap.EndInit();
                            bitmap.Freeze();

                            item.Thumbnail = bitmap;
                            RefreshJoinCard(item);
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Failed to load join thumbnail: {ex.Message}");
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to generate join thumbnail: {ex.Message}");
            }
        }

        private void AddJoinCardToPanel(JoinItem item)
        {
            var card = CreateJoinCard(item);
            JoinItemsPanel.Children.Add(card);
            JoinPlaceholder.Visibility = Visibility.Collapsed;
        }

        private Border CreateJoinCard(JoinItem item)
        {
            var card = new Border
            {
                Background = (System.Windows.Media.Brush)FindResource("Theme.Brush.Surface.Base"),
                BorderBrush = (System.Windows.Media.Brush)FindResource("Theme.Brush.Border.Default"),
                BorderThickness = new Thickness(1),
                CornerRadius = (CornerRadius)FindResource("Theme.Radius.Medium"),
                Margin = new Thickness(0, 0, 0, 6),
                Padding = new Thickness(9),
                Tag = item
            };

            var outerGrid = new Grid();
            outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // LEFT: Thumbnail
            var thumbnailBorder = new Border
            {
                Width = 128,
                Height = 72,
                Background = (System.Windows.Media.Brush)FindResource("Theme.Brush.Surface.Dark"),
                CornerRadius = (CornerRadius)FindResource("Theme.Radius.Small"),
                ClipToBounds = true,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            Grid.SetColumn(thumbnailBorder, 0);

            var thumbnailPlaceholder = new TextBlock
            {
                Text = item.Id.ToString(),
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = (System.Windows.Media.Brush)FindResource("Theme.Brush.Text.Tertiary"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            thumbnailBorder.Child = thumbnailPlaceholder;

            // CENTER: Info + Range Slider
            var centerPanel = new StackPanel { Margin = new Thickness(12, 0, 12, 0) };
            Grid.SetColumn(centerPanel, 1);

            // Filename
            var fileNameText = new TextBlock
            {
                Text = item.FileName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (System.Windows.Media.Brush)FindResource("Theme.Brush.Text.Primary"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 0, 3)
            };
            centerPanel.Children.Add(fileNameText);

            // Duration + Resolution
            var infoText = new TextBlock
            {
                Text = $"Duration: {item.TotalDurationFormatted}  •  {item.Width}×{item.Height}",
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("Theme.Brush.Text.Secondary"),
                Margin = new Thickness(0, 0, 0, 6)
            };
            centerPanel.Children.Add(infoText);

            // Range Slider for trimming
            var rangeSlider = new TopazWPF.Controls.RangeSlider
            {
                Minimum = 0,
                Maximum = item.Duration.TotalMilliseconds,
                RangeMin = 0,
                RangeMax = item.Duration.TotalMilliseconds,
                Height = 20,
                Margin = new Thickness(0, 0, 0, 3),
                Tag = item
            };
            centerPanel.Children.Add(rangeSlider);

            // Trim range text
            var trimText = new TextBlock
            {
                Text = item.TrimRangeFormatted,
                FontSize = 10,
                Foreground = (System.Windows.Media.Brush)FindResource("Theme.Brush.Text.Secondary"),
                Tag = item
            };
            centerPanel.Children.Add(trimText);

            // Poll range slider for changes
            var lastMin = rangeSlider.RangeMin;
            var lastMax = rangeSlider.RangeMax;
            var rangeTimer = new System.Windows.Threading.DispatcherTimer();
            rangeTimer.Interval = TimeSpan.FromMilliseconds(100);
            rangeTimer.Tick += (s, e) =>
            {
                if (rangeSlider.RangeMin != lastMin || rangeSlider.RangeMax != lastMax)
                {
                    lastMin = rangeSlider.RangeMin;
                    lastMax = rangeSlider.RangeMax;

                    item.TrimStart = TimeSpan.FromMilliseconds(rangeSlider.RangeMin);
                    item.TrimEnd = TimeSpan.FromMilliseconds(rangeSlider.RangeMax);
                    trimText.Text = item.TrimRangeFormatted;
                    UpdateJoinTotals();
                }
            };
            rangeTimer.Start();

            // RIGHT: Action buttons (vertical)
            var buttonPanel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(buttonPanel, 2);

            var upBtn = CreateJoinButton("\uE64C", "Move Up", (s, e) => MoveJoinItemUp(item));
            buttonPanel.Children.Add(upBtn);

            var downBtn = CreateJoinButton("\uE64B", "Move Down", (s, e) => MoveJoinItemDown(item));
            buttonPanel.Children.Add(downBtn);

            var deleteBtn = CreateJoinButton("\uE74D", "Remove", (s, e) => RemoveJoinItem(item));
            deleteBtn.Margin = new Thickness(0);
            buttonPanel.Children.Add(deleteBtn);

            outerGrid.Children.Add(thumbnailBorder);
            outerGrid.Children.Add(centerPanel);
            outerGrid.Children.Add(buttonPanel);
            card.Child = outerGrid;

            return card;
        }

        private Button CreateJoinButton(string icon, string tooltip, RoutedEventHandler clickHandler)
        {
            var button = new Button
            {
                Content = icon,
                ToolTip = tooltip,
                Width = 24,
                Height = 24,
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons"),
                FontWeight = FontWeights.Thin,
                FontSize = 12,
                Style = (Style)FindResource("OutlineButtonStyle"),
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 0, 3)
            };
            button.Click += clickHandler;
            return button;
        }

        private void RefreshJoinCard(JoinItem item)
        {
            foreach (Border card in JoinItemsPanel.Children)
            {
                if (card.Tag == item && item.Thumbnail != null)
                {
                    var outerGrid = (Grid)card.Child;
                    var thumbnailBorder = (Border)outerGrid.Children[0];

                    var image = new Image
                    {
                        Source = item.Thumbnail,
                        Stretch = System.Windows.Media.Stretch.UniformToFill,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    thumbnailBorder.Child = image;
                    break;
                }
            }
        }

        private void MoveJoinItemUp(JoinItem item)
        {
            var index = _joinItems.IndexOf(item);
            if (index > 0)
            {
                _joinItems.RemoveAt(index);
                _joinItems.Insert(index - 1, item);
                RefreshJoinItemsList();
            }
        }

        private void MoveJoinItemDown(JoinItem item)
        {
            var index = _joinItems.IndexOf(item);
            if (index < _joinItems.Count - 1)
            {
                _joinItems.RemoveAt(index);
                _joinItems.Insert(index + 1, item);
                RefreshJoinItemsList();
            }
        }

        private void RemoveJoinItem(JoinItem item)
        {
            _joinItems.Remove(item);
            RefreshJoinItemsList();
            UpdateJoinTotals();

            if (_joinItems.Count == 0)
            {
                JoinPlaceholder.Visibility = Visibility.Visible;
            }
        }

        private void JoinClear_Click(object sender, RoutedEventArgs e)
        {
            if (_joinItems.Count == 0) return;

            AllowNativeChromeMessages = true;
            var result = MessageBox.Show("Remove all files from the join list?", "Clear All",
                MessageBoxButton.YesNo, MessageBoxImage.Question);
            AllowNativeChromeMessages = false;

            if (result == MessageBoxResult.Yes)
            {
                _joinItems.Clear();
                JoinItemsPanel.Children.Clear();
                JoinPlaceholder.Visibility = Visibility.Visible;
                UpdateJoinTotals();
            }
        }

        private void RefreshJoinItemsList()
        {
            JoinItemsPanel.Children.Clear();

            for (int i = 0; i < _joinItems.Count; i++)
            {
                _joinItems[i].Id = i + 1;
                AddJoinCardToPanel(_joinItems[i]);
            }
        }

        private void UpdateJoinTotals()
        {
            var totalDuration = TimeSpan.Zero;
            foreach (var item in _joinItems)
            {
                totalDuration += item.TrimmedDuration;
            }

            if (JoinTotalText != null)
            {
                var hours = (int)totalDuration.TotalHours;
                var formatted = $"{hours:D2}:{totalDuration.Minutes:D2}:{totalDuration.Seconds:D2}.{totalDuration.Milliseconds / 10:D2}";
                JoinTotalText.Text = $"Total: {formatted} ({_joinItems.Count})";
            }
        }

        private async void JoinExport_Click(object sender, RoutedEventArgs e)
        {
            if (_joinItems.Count == 0)
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show("Please add at least one video file to join.",
                    "Nothing to Join", MessageBoxButton.OK, MessageBoxImage.Information);
                AllowNativeChromeMessages = false;
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "MP4 Video|*.mp4|All Files|*.*",
                Title = "Export Joined Video",
                FileName = "joined_output.mp4"
            };

            AllowNativeChromeMessages = true;
            var dialogResult = dialog.ShowDialog();
            AllowNativeChromeMessages = false;

            if (dialogResult != true) return;

            var outputPath = dialog.FileName;

            JoinExportButton.IsEnabled = false;
            StatusBarText.Text = "Starting export...";

            try
            {
                var tempFiles = new List<string>();

                try
                {
                    // Extract each trimmed segment to temp files
                    for (int i = 0; i < _joinItems.Count; i++)
                    {
                        var item = _joinItems[i];
                        var tempPath = Path.Combine(Path.GetTempPath(), $"moonsplice_join_{i}_{Guid.NewGuid():N}.mp4");
                        tempFiles.Add(tempPath);

                        StatusBarText.Text = $"Trimming {i + 1}/{_joinItems.Count}: {item.FileName}";

                        // Check if trimming is needed
                        bool needsTrim = item.TrimStart > TimeSpan.Zero ||
                                         Math.Abs((item.TrimEnd - item.Duration).TotalMilliseconds) > 100;

                        if (needsTrim)
                        {
                            var success = await _ffmpeg.ExtractSegmentAsync(item.FilePath, tempPath, item.TrimStart, item.TrimEnd);
                            if (!success)
                            {
                                StatusBarText.Text = "Export failed.";
                                AllowNativeChromeMessages = true;
                                MessageBox.Show($"Failed to trim: {item.FileName}",
                                    "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                                AllowNativeChromeMessages = false;
                                return;
                            }
                        }
                        else
                        {
                            // No trim needed, just copy the file
                            File.Copy(item.FilePath, tempPath, true);
                        }
                    }

                    // Concatenate with transition based on settings
                    var transitionMode = _settings.SegmentTransition;
                    bool joinSuccess;

                    if (transitionMode == "Crossfade" && tempFiles.Count > 1)
                    {
                        StatusBarText.Text = "Applying crossfade transitions (this may take a while)...";
                        joinSuccess = await _ffmpeg.ConcatenateWithCrossfadeAsync(tempFiles.ToArray(), outputPath, 1.0);
                    }
                    else if (transitionMode == "Black" && tempFiles.Count > 1)
                    {
                        StatusBarText.Text = "Applying fade to black transitions...";
                        joinSuccess = await _ffmpeg.ConcatenateWithFadeToBlackAsync(tempFiles.ToArray(), outputPath, 0.5);
                    }
                    else // "None" or single file
                    {
                        StatusBarText.Text = "Concatenating segments...";
                        joinSuccess = await _ffmpeg.ConcatenateVideosAsync(tempFiles.ToArray(), outputPath);
                    }

                    if (joinSuccess)
                    {
                        StatusBarText.Text = "Export complete!";
                        AllowNativeChromeMessages = true;
                        MessageBox.Show($"Joined video exported!\n{outputPath}", "Success",
                            MessageBoxButton.OK, MessageBoxImage.Information);
                        AllowNativeChromeMessages = false;
                    }
                    else
                    {
                        StatusBarText.Text = "Export failed.";
                        AllowNativeChromeMessages = true;
                        MessageBox.Show("FFmpeg failed to join the files. Check the FFmpeg path in Settings.",
                            "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                        AllowNativeChromeMessages = false;
                    }
                }
                finally
                {
                    // Clean up temp files
                    foreach (var tempFile in tempFiles)
                    {
                        try { if (File.Exists(tempFile)) File.Delete(tempFile); }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                StatusBarText.Text = "Export error.";
                AllowNativeChromeMessages = true;
                MessageBox.Show($"Export error: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                AllowNativeChromeMessages = false;
            }
            finally
            {
                JoinExportButton.IsEnabled = true;
                StatusBarText.Text = "Ready";
            }
        }

        #endregion

        #region Framer Tab

        private string? _framerPath;
        private VideoInfo? _framerInfo;

        private void FramerPanel_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private async void FramerPanel_Drop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])e.Data.GetData(DataFormats.FileDrop);
                if (files.Length > 0)
                {
                    await LoadFramerVideoAsync(files[0]);
                }
            }
        }

        private async void FramerPlaceholder_MouseDown(object sender, MouseButtonEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Filter = "Video Files|*.mp4;*.avi;*.mkv;*.mov;*.wmv|All Files|*.*",
                Title = "Select Video File"
            };

            AllowNativeChromeMessages = true;
            var result = dialog.ShowDialog();
            AllowNativeChromeMessages = false;

            if (result == true)
            {
                await LoadFramerVideoAsync(dialog.FileName);
            }
        }

        private async System.Threading.Tasks.Task LoadFramerVideoAsync(string filePath)
        {
            try
            {
                if (!File.Exists(filePath))
                {
                    AllowNativeChromeMessages = true;
                    MessageBox.Show("File not found!", "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    AllowNativeChromeMessages = false;
                    return;
                }

                _framerInfo = await _ffmpeg.GetVideoInfoAsync(filePath);
                if (_framerInfo == null)
                {
                    AllowNativeChromeMessages = true;
                    MessageBox.Show("Could not read video information. Make sure FFmpeg is installed.",
                        "Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    AllowNativeChromeMessages = false;
                    return;
                }

                _framerPath = filePath;

                FramerPlayer.Source = new Uri(filePath);
                FramerPlaceholder.Visibility = Visibility.Collapsed;

                FramerSourceText.Text = $"{Path.GetFileName(filePath)}\n{_framerInfo.Width}×{_framerInfo.Height}";

                UpdateFramerSummary();
            }
            catch (Exception ex)
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show($"Error loading video: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                AllowNativeChromeMessages = false;
            }
        }

        private void FramerPlayer_MediaOpened(object sender, RoutedEventArgs e)
        {
            // Show the first frame as a still
            FramerPlayer.Volume = 0;
            FramerPlayer.Position = TimeSpan.Zero;
            FramerPlayer.Pause();
        }

        private void FramerField_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateFramerSummary();
        }

        private void FramerCenter_Click(object sender, RoutedEventArgs e)
        {
            if (_framerInfo == null) return;
            if (!TryGetFramerSize(out int w, out int h)) return;

            FramerXTextBox.Text = Math.Max(0, (_framerInfo.Width - w) / 2).ToString();
            FramerYTextBox.Text = Math.Max(0, (_framerInfo.Height - h) / 2).ToString();
        }

        private void FramerFull_Click(object sender, RoutedEventArgs e)
        {
            if (_framerInfo == null) return;

            FramerWidthTextBox.Text = _framerInfo.Width.ToString();
            FramerHeightTextBox.Text = _framerInfo.Height.ToString();
            FramerXTextBox.Text = "0";
            FramerYTextBox.Text = "0";
        }

        private bool TryGetFramerSize(out int width, out int height)
        {
            return int.TryParse(FramerWidthTextBox.Text, out width) &
                   int.TryParse(FramerHeightTextBox.Text, out height);
        }

        private bool TryGetFramerCrop(out int width, out int height, out int x, out int y, out string? error)
        {
            width = height = x = y = 0;
            error = null;

            if (!int.TryParse(FramerWidthTextBox.Text, out width) ||
                !int.TryParse(FramerHeightTextBox.Text, out height) ||
                !int.TryParse(FramerXTextBox.Text, out x) ||
                !int.TryParse(FramerYTextBox.Text, out y))
            {
                error = "All four fields must be whole numbers.";
                return false;
            }

            if (width <= 0 || height <= 0)
            {
                error = "Width and height must be greater than zero.";
                return false;
            }

            if (x < 0 || y < 0)
            {
                error = "X and Y cannot be negative.";
                return false;
            }

            if (width % 2 != 0 || height % 2 != 0)
            {
                error = "Width and height must be even numbers (H.264 requirement).";
                return false;
            }

            if (_framerInfo != null && (x + width > _framerInfo.Width || y + height > _framerInfo.Height))
            {
                error = $"Crop box extends past the source frame ({_framerInfo.Width}×{_framerInfo.Height}).";
                return false;
            }

            return true;
        }

        private void UpdateFramerSummary()
        {
            if (FramerSummaryText == null) return;

            if (_framerInfo == null)
            {
                FramerSummaryText.Text = "";
                return;
            }

            if (TryGetFramerCrop(out int w, out int h, out int x, out int y, out string? error))
            {
                FramerSummaryText.Text = $"Output: {w}×{h}\nTaking x {x}–{x + w}, y {y}–{y + h} from {_framerInfo.Width}×{_framerInfo.Height}.";
            }
            else
            {
                FramerSummaryText.Text = error;
            }
        }

        private async void FramerExport_Click(object sender, RoutedEventArgs e)
        {
            if (_framerPath == null || _framerInfo == null)
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show("Please load a video first.", "No Video",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                AllowNativeChromeMessages = false;
                return;
            }

            if (!TryGetFramerCrop(out int w, out int h, out int x, out int y, out string? error))
            {
                AllowNativeChromeMessages = true;
                MessageBox.Show(error, "Invalid Crop", MessageBoxButton.OK, MessageBoxImage.Warning);
                AllowNativeChromeMessages = false;
                return;
            }

            var dialog = new SaveFileDialog
            {
                Filter = "MP4 Video|*.mp4|All Files|*.*",
                Title = "Export Cropped Video",
                FileName = $"{Path.GetFileNameWithoutExtension(_framerPath)}_{w}x{h}.mp4"
            };

            AllowNativeChromeMessages = true;
            var dialogResult = dialog.ShowDialog();
            AllowNativeChromeMessages = false;

            if (dialogResult != true) return;

            FramerExportButton.IsEnabled = false;
            StatusBarText.Text = "Cropping (re-encoding, this may take a while)...";

            try
            {
                var success = await _ffmpeg.CropAsync(_framerPath, dialog.FileName, w, h, x, y);

                if (success)
                {
                    StatusBarText.Text = "Export complete!";
                    AllowNativeChromeMessages = true;
                    MessageBox.Show($"Export complete!\n{dialog.FileName}", "Success",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                    AllowNativeChromeMessages = false;
                }
                else
                {
                    StatusBarText.Text = "Export failed.";
                    AllowNativeChromeMessages = true;
                    MessageBox.Show("FFmpeg crop failed. Check the FFmpeg path in Settings.",
                        "Export Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                    AllowNativeChromeMessages = false;
                }
            }
            catch (Exception ex)
            {
                StatusBarText.Text = "Export error.";
                AllowNativeChromeMessages = true;
                MessageBox.Show($"Export error: {ex.Message}", "Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                AllowNativeChromeMessages = false;
            }
            finally
            {
                FramerExportButton.IsEnabled = true;
                StatusBarText.Text = "Ready";
            }
        }

        #endregion

        private void SegmentXFade_Click(object sender, RoutedEventArgs e)
        {
            SaveSettings();
        }

        private void TransitionDurationTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_settings == null || TransitionDurationTextBox == null) return;

            if (int.TryParse(TransitionDurationTextBox.Text, out int duration))
            {
                // Clamp to reasonable values
                duration = Math.Clamp(duration, 100, 15000);
                _settings.TransitionDurationMs = duration;
                SaveSettings();
            }
        }

        private void NewSplice_Click(object sender, RoutedEventArgs e)
        {
            StopPlayback();

            _segments.Clear();
            SegmentsPanel.Children.Clear();
            SegmentCountText.Text = "0 segments";

            VideoPlayer.Source = null;
            _currentVideoPath = null;
            _currentVideoInfo = null;
            VideoPlaceholder.Visibility = Visibility.Visible;
            this.Title = "Moonsplice";

            TimelineSlider.Minimum = 0;
            TimelineSlider.Maximum = 100;
            TimelineSlider.RangeMin = 0;
            TimelineSlider.RangeMax = 100;
            TimelineSlider.SeekPosition = 0;
            _lastRangeMin = 0;
            _lastRangeMax = 100;

            StartTimeText.Text = "00:00:00.00";
            EndTimeText.Text = "00:00:00.00";
            DurationText.Text = "Duration: 00:00:00.00";
            CurrentTimeText.Text = "00:00:00.00";

            _playbackSpeed = 1.0;
            VideoPlayer.SpeedRatio = 1.0;
            PlaybackSpeedText.Text = "1.00×";
        }
    }
}
