using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SwiftGrab.Controls
{
    /// <summary>
    /// A real-time speed graph control that visualizes download speed over time.
    /// Enterprise-grade visualization for professional download monitoring.
    /// </summary>
    public class SpeedGraph : Canvas
    {
        private readonly List<double> _speedHistory = new();
        private const int MaxDataPoints = 60; // 60 seconds of history

        private readonly Polyline _speedLine;
        private readonly Polygon _speedArea;
        private readonly TextBlock _currentSpeedText;
        private readonly TextBlock _maxSpeedText;
        private readonly TextBlock _avgSpeedText;

        public static readonly DependencyProperty SpeedProperty =
            DependencyProperty.Register(nameof(Speed), typeof(double), typeof(SpeedGraph),
                new PropertyMetadata(0.0, OnSpeedChanged));

        public static readonly DependencyProperty AccentColorProperty =
            DependencyProperty.Register(nameof(AccentColor), typeof(System.Windows.Media.Color), typeof(SpeedGraph),
                new PropertyMetadata(System.Windows.Media.Color.FromRgb(0, 212, 170), OnAccentColorChanged));

        public double Speed
        {
            get => (double)GetValue(SpeedProperty);
            set => SetValue(SpeedProperty, value);
        }

        public System.Windows.Media.Color AccentColor
        {
            get => (System.Windows.Media.Color)GetValue(AccentColorProperty);
            set => SetValue(AccentColorProperty, value);
        }

        public SpeedGraph()
        {
            ClipToBounds = true;
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 21, 32));

            // Create gradient for the area
            var gradientBrush = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 0),
                EndPoint = new System.Windows.Point(0, 1)
            };
            gradientBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(80, 0, 212, 170), 0));
            gradientBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(10, 0, 212, 170), 1));

            // Speed area (filled polygon under the line)
            _speedArea = new Polygon
            {
                Fill = gradientBrush,
                Stroke = null
            };
            Children.Add(_speedArea);

            // Speed line
            _speedLine = new Polyline
            {
                Stroke = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0, 212, 170)),
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round
            };
            Children.Add(_speedLine);

            // Current speed text
            _currentSpeedText = new TextBlock
            {
                Foreground = new SolidColorBrush(Colors.White),
                FontSize = 16,
                FontWeight = FontWeights.Bold
            };
            Children.Add(_currentSpeedText);
            SetLeft(_currentSpeedText, 10);
            SetTop(_currentSpeedText, 10);

            // Max speed text
            _maxSpeedText = new TextBlock
            {
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(170, 170, 204)),
                FontSize = 11
            };
            Children.Add(_maxSpeedText);
            SetLeft(_maxSpeedText, 10);
            SetTop(_maxSpeedText, 32);

            // Average speed text
            _avgSpeedText = new TextBlock
            {
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(170, 170, 204)),
                FontSize = 11
            };
            Children.Add(_avgSpeedText);
            SetLeft(_avgSpeedText, 10);
            SetTop(_avgSpeedText, 48);

            SizeChanged += OnSizeChanged;
        }

        private static void OnSpeedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SpeedGraph graph)
            {
                graph.AddDataPoint((double)e.NewValue);
            }
        }

        private static void OnAccentColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SpeedGraph graph)
            {
                var color = (System.Windows.Media.Color)e.NewValue;
                graph._speedLine.Stroke = new SolidColorBrush(color);

                var gradientBrush = new LinearGradientBrush
                {
                    StartPoint = new System.Windows.Point(0, 0),
                    EndPoint = new System.Windows.Point(0, 1)
                };
                gradientBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(80, color.R, color.G, color.B), 0));
                gradientBrush.GradientStops.Add(new GradientStop(System.Windows.Media.Color.FromArgb(10, color.R, color.G, color.B), 1));
                graph._speedArea.Fill = gradientBrush;
            }
        }

        private void AddDataPoint(double speed)
        {
            _speedHistory.Add(speed);

            // Keep only the last N data points
            while (_speedHistory.Count > MaxDataPoints)
            {
                _speedHistory.RemoveAt(0);
            }

            UpdateGraph();
            UpdateLabels();
        }

        private void OnSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateGraph();
        }

        private void UpdateGraph()
        {
            if (_speedHistory.Count < 2 || ActualWidth <= 0 || ActualHeight <= 0)
            {
                _speedLine.Points.Clear();
                _speedArea.Points.Clear();
                return;
            }

            var maxSpeed = _speedHistory.Max();
            if (maxSpeed <= 0) maxSpeed = 1;

            // Add 20% headroom
            maxSpeed *= 1.2;

            var points = new PointCollection();
            var areaPoints = new PointCollection();

            var width = ActualWidth;
            var height = ActualHeight;
            var padding = 5.0;

            var graphHeight = height - padding * 2;
            var graphWidth = width - padding * 2;

            var xStep = graphWidth / (MaxDataPoints - 1);
            var xOffset = (MaxDataPoints - _speedHistory.Count) * xStep;

            // Start area at bottom left
            areaPoints.Add(new System.Windows.Point(padding + xOffset, height - padding));

            for (int i = 0; i < _speedHistory.Count; i++)
            {
                var x = padding + xOffset + i * xStep;
                var y = height - padding - (_speedHistory[i] / maxSpeed) * graphHeight;

                points.Add(new System.Windows.Point(x, y));
                areaPoints.Add(new System.Windows.Point(x, y));
            }

            // Close area at bottom right
            areaPoints.Add(new System.Windows.Point(padding + xOffset + (_speedHistory.Count - 1) * xStep, height - padding));

            _speedLine.Points = points;
            _speedArea.Points = areaPoints;
        }

        private void UpdateLabels()
        {
            if (_speedHistory.Count == 0)
            {
                _currentSpeedText.Text = "0 B/s";
                _maxSpeedText.Text = "Max: 0 B/s";
                _avgSpeedText.Text = "Avg: 0 B/s";
                return;
            }

            var current = _speedHistory.Last();
            var max = _speedHistory.Max();
            var avg = _speedHistory.Average();

            _currentSpeedText.Text = FormatSpeed(current);
            _maxSpeedText.Text = $"Max: {FormatSpeed(max)}";
            _avgSpeedText.Text = $"Avg: {FormatSpeed(avg)}";
        }

        private static string FormatSpeed(double bytesPerSecond)
        {
            return bytesPerSecond switch
            {
                < 1024 => $"{bytesPerSecond:F0} B/s",
                < 1024 * 1024 => $"{bytesPerSecond / 1024:F1} KB/s",
                < 1024 * 1024 * 1024 => $"{bytesPerSecond / (1024 * 1024):F2} MB/s",
                _ => $"{bytesPerSecond / (1024 * 1024 * 1024):F2} GB/s"
            };
        }

        /// <summary>
        /// Clears all speed history data.
        /// </summary>
        public void Clear()
        {
            _speedHistory.Clear();
            UpdateGraph();
            UpdateLabels();
        }
    }
}
