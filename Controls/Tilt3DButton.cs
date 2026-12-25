using System;
using System.Windows;
using System.Windows.Controls;

namespace SwiftGrab.Controls
{
    /// <summary>
    /// A button control with hover effects. The 3D tilt effect has been simplified
    /// to a 2D scale/glow effect for better compatibility.
    /// </summary>
    public sealed class Tilt3DButton : ContentControl
    {
        public static readonly DependencyProperty MaxTiltProperty =
            DependencyProperty.Register(nameof(MaxTilt), typeof(double), typeof(Tilt3DButton), new PropertyMetadata(12d));

        public static readonly DependencyProperty PerspectiveProperty =
            DependencyProperty.Register(nameof(Perspective), typeof(double), typeof(Tilt3DButton), new PropertyMetadata(650d));

        public static readonly DependencyProperty TransitionDurationProperty =
            DependencyProperty.Register(nameof(TransitionDuration), typeof(Duration), typeof(Tilt3DButton), new PropertyMetadata(new Duration(TimeSpan.FromMilliseconds(120))));

        public double MaxTilt
        {
            get => (double)GetValue(MaxTiltProperty);
            set => SetValue(MaxTiltProperty, value);
        }

        public double Perspective
        {
            get => (double)GetValue(PerspectiveProperty);
            set => SetValue(PerspectiveProperty, value);
        }

        public Duration TransitionDuration
        {
            get => (Duration)GetValue(TransitionDurationProperty);
            set => SetValue(TransitionDurationProperty, value);
        }

        static Tilt3DButton()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(Tilt3DButton), new FrameworkPropertyMetadata(typeof(Tilt3DButton)));
        }
    }
}
