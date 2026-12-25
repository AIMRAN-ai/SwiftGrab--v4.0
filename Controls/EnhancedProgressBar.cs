using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace SwiftGrab.Controls
{
    /// <summary>
    /// An enhanced progress bar with gradient fill, pulse animation, and segment indicators.
    /// Enterprise-grade visual feedback for download progress.
    /// </summary>
    public class EnhancedProgressBar : System.Windows.Controls.Control
    {
        private Border? _trackBorder;
        private Border? _progressBorder;
        private TextBlock? _progressText;
        private Canvas? _segmentCanvas;

        public static readonly DependencyProperty ValueProperty =
            DependencyProperty.Register(nameof(Value), typeof(double), typeof(EnhancedProgressBar),
                new PropertyMetadata(0.0, OnValueChanged));

        public static readonly DependencyProperty MaximumProperty =
            DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(EnhancedProgressBar),
                new PropertyMetadata(100.0, OnValueChanged));

        public static readonly DependencyProperty ShowPercentageProperty =
            DependencyProperty.Register(nameof(ShowPercentage), typeof(bool), typeof(EnhancedProgressBar),
                new PropertyMetadata(true));

        public static readonly DependencyProperty SegmentCountProperty =
            DependencyProperty.Register(nameof(SegmentCount), typeof(int), typeof(EnhancedProgressBar),
                new PropertyMetadata(0, OnSegmentCountChanged));

        public static readonly DependencyProperty IsIndeterminateProperty =
            DependencyProperty.Register(nameof(IsIndeterminate), typeof(bool), typeof(EnhancedProgressBar),
                new PropertyMetadata(false, OnIsIndeterminateChanged));

        public static readonly DependencyProperty AccentColorProperty =
            DependencyProperty.Register(nameof(AccentColor), typeof(System.Windows.Media.Color), typeof(EnhancedProgressBar),
                new PropertyMetadata(System.Windows.Media.Color.FromRgb(0, 212, 170), OnAccentColorChanged));

        public double Value
        {
            get => (double)GetValue(ValueProperty);
            set => SetValue(ValueProperty, value);
        }

        public double Maximum
        {
            get => (double)GetValue(MaximumProperty);
            set => SetValue(MaximumProperty, value);
        }

        public bool ShowPercentage
        {
            get => (bool)GetValue(ShowPercentageProperty);
            set => SetValue(ShowPercentageProperty, value);
        }

        public int SegmentCount
        {
            get => (int)GetValue(SegmentCountProperty);
            set => SetValue(SegmentCountProperty, value);
        }

        public bool IsIndeterminate
        {
            get => (bool)GetValue(IsIndeterminateProperty);
            set => SetValue(IsIndeterminateProperty, value);
        }

        public System.Windows.Media.Color AccentColor
        {
            get => (System.Windows.Media.Color)GetValue(AccentColorProperty);
            set => SetValue(AccentColorProperty, value);
        }

        static EnhancedProgressBar()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(EnhancedProgressBar),
                new FrameworkPropertyMetadata(typeof(EnhancedProgressBar)));
        }

        public EnhancedProgressBar()
        {
            Height = 24;
            MinWidth = 100;
        }

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();

            _trackBorder = GetTemplateChild("PART_Track") as Border;
            _progressBorder = GetTemplateChild("PART_Progress") as Border;
            _progressText = GetTemplateChild("PART_Text") as TextBlock;
            _segmentCanvas = GetTemplateChild("PART_Segments") as Canvas;

            UpdateProgress();
            UpdateSegments();
        }

        private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is EnhancedProgressBar bar)
            {
                bar.UpdateProgress();
            }
        }

        private static void OnSegmentCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is EnhancedProgressBar bar)
            {
                bar.UpdateSegments();
            }
        }

        private static void OnIsIndeterminateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is EnhancedProgressBar bar)
            {
                bar.UpdateIndeterminateAnimation();
            }
        }

        private static void OnAccentColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is EnhancedProgressBar bar)
            {
                bar.UpdateProgressGradient();
            }
        }

        private void UpdateProgress()
        {
            if (_progressBorder == null || _trackBorder == null) return;

            var percentage = Maximum > 0 ? (Value / Maximum) : 0;
            percentage = Math.Max(0, Math.Min(1, percentage));

            // Animate the width
            var animation = new DoubleAnimation
            {
                To = percentage,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };

            var scaleTransform = _progressBorder.RenderTransform as ScaleTransform ?? new ScaleTransform(0, 1);
            _progressBorder.RenderTransform = scaleTransform;
            _progressBorder.RenderTransformOrigin = new System.Windows.Point(0, 0.5);

            scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);

            // Update text
            if (_progressText != null && ShowPercentage)
            {
                _progressText.Text = $"{percentage * 100:F1}%";
            }
        }

        private void UpdateProgressGradient()
        {
            if (_progressBorder == null) return;

            var color = AccentColor;
            var lighterColor = System.Windows.Media.Color.FromRgb(
                (byte)Math.Min(255, color.R + 40),
                (byte)Math.Min(255, color.G + 40),
                (byte)Math.Min(255, color.B + 40));

            var gradient = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(1, 0)
            };
            gradient.GradientStops.Add(new GradientStop(color, 0));
            gradient.GradientStops.Add(new GradientStop(lighterColor, 0.5));
            gradient.GradientStops.Add(new GradientStop(color, 1));

            _progressBorder.Background = gradient;
        }

        private void UpdateSegments()
        {
            if (_segmentCanvas == null) return;

            _segmentCanvas.Children.Clear();

            if (SegmentCount <= 1) return;

            // Add segment dividers
            var segmentWidth = 1.0 / SegmentCount;

            for (int i = 1; i < SegmentCount; i++)
            {
                var line = new Line
                {
                    Stroke = new SolidColorBrush(System.Windows.Media.Color.FromArgb(100, 0, 0, 0)),
                    StrokeThickness = 1,
                    Y1 = 0,
                    Y2 = ActualHeight
                };

                _segmentCanvas.Children.Add(line);

                // Position will be set in SizeChanged
                Canvas.SetLeft(line, ActualWidth * segmentWidth * i);
            }
        }

        private void UpdateIndeterminateAnimation()
        {
            if (_progressBorder == null) return;

            if (IsIndeterminate)
            {
                // Create pulsing animation
                var pulseAnimation = new DoubleAnimation
                {
                    From = 0.2,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(800),
                    AutoReverse = true,
                    RepeatBehavior = RepeatBehavior.Forever
                };

                _progressBorder.BeginAnimation(OpacityProperty, pulseAnimation);
            }
            else
            {
                _progressBorder.BeginAnimation(OpacityProperty, null);
                _progressBorder.Opacity = 1;
            }
        }
    }
}
