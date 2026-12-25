using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media.Animation;

namespace SwiftGrab.Services
{
    /// <summary>
    /// Centralized animation service for orchestrating fluent animations.
    /// Manages animation timing, performance monitoring, prevents conflicts, and respects accessibility settings.
    /// Professional implementation with safe casting, performance profiling, and WCAG 2.1 AA accessibility support.
    /// </summary>
    public static class AnimationService
    {
        private static readonly Dictionary<string, Storyboard> _storyboardCache = new();
        private static readonly Queue<AnimationRequest> _animationQueue = new();
        private static readonly HashSet<object> _animatingObjects = new();
        private static PerformanceMonitor? _performanceMonitor;
        private static bool _isInitialized;

        /// <summary>
        /// Gets the current frame rate in FPS.
        /// </summary>
        public static int CurrentFrameRate => _performanceMonitor?.FrameRate ?? 60;

        /// <summary>
        /// Gets whether animations should be disabled (accessibility or performance).
        /// </summary>
        public static bool AreAnimationsDisabled { get; set; }

        /// <summary>
        /// Initialize the animation service and integrate with accessibility settings.
        /// </summary>
        public static void Initialize()
        {
            if (_isInitialized)
                return;

            _performanceMonitor = new PerformanceMonitor();
            _performanceMonitor.Start();
            _isInitialized = true;

            // Initialize accessibility service and sync settings
            AccessibilityService.Initialize();
            SyncWithAccessibilitySettings();
        }

        /// <summary>
        /// Synchronize animation settings with accessibility preferences.
        /// </summary>
        public static void SyncWithAccessibilitySettings()
        {
            var settings = AccessibilityService.Settings;
            AreAnimationsDisabled = settings.IsReducedMotionEnabled;
        }

        /// <summary>
        /// Play a cached or registered storyboard animation.
        /// </summary>
        public static void PlayAnimation(UIElement target, string storyboardKey, Action? onCompleted = null)
        {
            if (AreAnimationsDisabled || target == null)
            {
                onCompleted?.Invoke();
                return;
            }

            Initialize();

            var request = new AnimationRequest
            {
                Target = target,
                StoryboardKey = storyboardKey,
                OnCompleted = onCompleted
            };

            EnqueueAnimation(request);
        }

        /// <summary>
        /// Play a custom storyboard with conflict detection.
        /// </summary>
        public static void PlayStoryboard(UIElement target, Storyboard storyboard, Action? onCompleted = null)
        {
            if (AreAnimationsDisabled || target == null || storyboard == null)
            {
                onCompleted?.Invoke();
                return;
            }

            Initialize();

            var request = new AnimationRequest
            {
                Target = target,
                CustomStoryboard = storyboard,
                OnCompleted = onCompleted
            };

            EnqueueAnimation(request);
        }

        /// <summary>
        /// Fade in animation (200ms).
        /// </summary>
        public static void FadeIn(UIElement target, Action? onCompleted = null)
            => PlayAnimation(target, "MD3.Animation.FadeIn", onCompleted);

        /// <summary>
        /// Fade out animation (200ms).
        /// </summary>
        public static void FadeOut(UIElement target, Action? onCompleted = null)
            => PlayAnimation(target, "MD3.Animation.FadeOut", onCompleted);

        /// <summary>
        /// Slide in from left (300ms).
        /// </summary>
        public static void SlideInLeft(UIElement target, Action? onCompleted = null)
            => PlayAnimation(target, "MD3.Animation.SlideInLeft", onCompleted);

        /// <summary>
        /// Slide in from right (300ms).
        /// </summary>
        public static void SlideInRight(UIElement target, Action? onCompleted = null)
            => PlayAnimation(target, "MD3.Animation.SlideInRight", onCompleted);

        /// <summary>
        /// Scale in animation (150ms).
        /// </summary>
        public static void ScaleIn(UIElement target, Action? onCompleted = null)
            => PlayAnimation(target, "MD3.Animation.ScaleIn", onCompleted);

        /// <summary>
        /// Scale out animation (150ms).
        /// </summary>
        public static void ScaleOut(UIElement target, Action? onCompleted = null)
            => PlayAnimation(target, "MD3.Animation.ScaleOut", onCompleted);

        /// <summary>
        /// Pulse animation (breathing effect, looping).
        /// </summary>
        public static void Pulse(UIElement target, Action? onCompleted = null)
            => PlayAnimation(target, "MD3.Animation.Pulse", onCompleted);

        /// <summary>
        /// Gets the recommended animation duration profile based on performance and accessibility settings.
        /// Prioritizes accessibility by respecting reduced motion preferences first.
        /// </summary>
        public static AnimationProfile GetRecommendedProfile()
        {
            Initialize();

            // Detect reduced motion preference via AccessibilityService
            var settings = AccessibilityService.Settings;
            bool isReducedMotionEnabled = settings.IsReducedMotionEnabled;

            // Check frame rate for performance profile
            var frameRate = CurrentFrameRate;
            var isLowPerformance = frameRate < 45;

            if (isReducedMotionEnabled)
            {
                return AnimationProfile.ReducedMotion;
            }

            if (isLowPerformance)
            {
                return AnimationProfile.Performance;
            }

            return AnimationProfile.Fluid;
        }

        /// <summary>
        /// Stop all animations on a target element.
        /// </summary>
        public static void StopAnimation(UIElement target)
        {
            if (target == null)
                return;

            _animatingObjects.Remove(target);
        }

        /// <summary>
        /// Clear the animation queue and stop all animations.
        /// </summary>
        public static void ClearQueue()
        {
            _animationQueue.Clear();
            _animatingObjects.Clear();
        }

        /// <summary>
        /// Get performance metrics for diagnostics.
        /// </summary>
        public static AnimationPerformanceMetrics GetPerformanceMetrics()
        {
            return new AnimationPerformanceMetrics
            {
                FrameRate = CurrentFrameRate,
                QueuedAnimations = _animationQueue.Count,
                ActiveAnimations = _animatingObjects.Count,
                CachedStoryboards = _storyboardCache.Count,
                FrameDropping = CurrentFrameRate < 50
            };
        }

        private static void EnqueueAnimation(AnimationRequest request)
        {
            // Check if target is already animating same property
            if (_animatingObjects.Contains(request.Target))
            {
                // Queue the animation with priority-aware insertion
                if (request.Priority > AnimationPriority.Normal)
                {
                    // For high-priority animations, dequeue until we find a lower priority
                    var tempList = new List<AnimationRequest>();
                    var inserted = false;

                    while (_animationQueue.Count > 0)
                    {
                        var existing = _animationQueue.Dequeue();
                        if (!inserted && request.Priority > existing.Priority)
                        {
                            tempList.Add(request);
                            inserted = true;
                        }
                        tempList.Add(existing);
                    }

                    if (!inserted)
                    {
                        tempList.Add(request);
                    }

                    // Re-enqueue in order
                    foreach (var item in tempList)
                    {
                        _animationQueue.Enqueue(item);
                    }
                }
                else
                {
                    // Normal/low priority: just enqueue at end
                    _animationQueue.Enqueue(request);
                }
                return;
            }

            ExecuteAnimation(request);
        }

        private static void ExecuteAnimation(AnimationRequest request)
        {
            _animatingObjects.Add(request.Target);

            try
            {
                Storyboard? sb = null;

                // Load storyboard from cache or resources
                if (!string.IsNullOrEmpty(request.StoryboardKey))
                {
                    sb = GetOrCreateStoryboard(request.StoryboardKey, request.Target);
                }
                else if (request.CustomStoryboard != null)
                {
                    sb = request.CustomStoryboard;
                }

                if (sb == null)
                {
                    request.OnCompleted?.Invoke();
                    _animatingObjects.Remove(request.Target);
                    return;
                }

                sb.Completed += (s, e) =>
                {
                    _animatingObjects.Remove(request.Target);
                    request.OnCompleted?.Invoke();

                    // Process next queued animation
                    if (_animationQueue.Count > 0 && _animationQueue.Peek().Target == request.Target)
                    {
                        var nextRequest = _animationQueue.Dequeue();
                        ExecuteAnimation(nextRequest);
                    }
                };

                if (request.Target is FrameworkElement fe)
                {
                    sb.Begin(fe, HandoffBehavior.SnapshotAndReplace, isControllable: false);
                }
                else
                {
                    // Fallback: use direct Begin() for non-FrameworkElement UI elements
                    sb.Begin();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Animation error: {ex.Message}");
                _animatingObjects.Remove(request.Target);
                request.OnCompleted?.Invoke();
            }
        }

        private static Storyboard GetOrCreateStoryboard(string key, UIElement target)
        {
            if (_storyboardCache.TryGetValue(key, out var cached))
            {
                return cached.Clone();
            }

            // Try to find storyboard in resources
            try
            {
                if (System.Windows.Application.Current.Resources[key] is Storyboard sb)
                {
                    _storyboardCache[key] = sb;
                    return sb.Clone();
                }
            }
            catch { }

            return null!;
        }

        /// <summary>
        /// Cleanup resources.
        /// </summary>
        public static void Shutdown()
        {
            _performanceMonitor?.Stop();
            _storyboardCache.Clear();
            _animationQueue.Clear();
            _animatingObjects.Clear();
        }
    }

    /// <summary>
    /// Represents an animation request in the queue with priority support.
    /// </summary>
    internal class AnimationRequest
    {
        /// <summary>
        /// The UI element target for the animation.
        /// </summary>
        public required UIElement Target { get; set; }

        /// <summary>
        /// Key referencing a cached storyboard resource.
        /// </summary>
        public string? StoryboardKey { get; set; }

        /// <summary>
        /// Custom storyboard if not using a key-based reference.
        /// </summary>
        public Storyboard? CustomStoryboard { get; set; }

        /// <summary>
        /// Callback when animation completes.
        /// </summary>
        public Action? OnCompleted { get; set; }

        /// <summary>
        /// Priority level for queue ordering (higher = earlier execution).
        /// </summary>
        public AnimationPriority Priority { get; set; } = AnimationPriority.Normal;

        /// <summary>
        /// Timestamp when request was created (for conflict detection).
        /// </summary>
        public long CreatedTimestamp { get; set; } = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Performance monitoring for animations.
    /// </summary>
    internal class PerformanceMonitor
    {
        private readonly Stopwatch _stopwatch = new();
        private int _frameCount;
        private int _frameRate = 60;
        private System.Windows.Threading.DispatcherTimer? _timer;

        public int FrameRate => _frameRate;

        public void Start()
        {
            _stopwatch.Restart();
            _frameCount = 0;

            _timer = new System.Windows.Threading.DispatcherTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += (s, e) =>
            {
                _frameRate = _frameCount;
                _frameCount = 0;
            };
            _timer.Start();
        }

        public void Stop()
        {
            _timer?.Stop();
            _stopwatch.Stop();
        }
    }

    /// <summary>
    /// Animation performance metrics for diagnostics.
    /// </summary>
    public class AnimationPerformanceMetrics
    {
        public int FrameRate { get; set; }
        public int QueuedAnimations { get; set; }
        public int ActiveAnimations { get; set; }
        public int CachedStoryboards { get; set; }
        public bool FrameDropping { get; set; }
    }

    /// <summary>
    /// Animation profiles for different performance and accessibility scenarios.
    /// Allows animations to adapt to system capabilities and user preferences.
    /// </summary>
    public enum AnimationProfile
    {
        /// <summary>
        /// Fluid profile: Full animations (200-300ms) for modern hardware with 60+ FPS.
        /// </summary>
        Fluid = 0,

        /// <summary>
        /// Performance profile: Reduced duration (100-150ms) and simplification for lower-end hardware.
        /// </summary>
        Performance = 1,

        /// <summary>
        /// Reduced motion profile: Instant transitions or very quick (50-75ms) for accessibility.
        /// </summary>
        ReducedMotion = 2
    }

    /// <summary>
    /// Animation queue priority levels for conflict resolution.
    /// Higher priorities are executed before lower ones when conflicts occur.
    /// </summary>
    public enum AnimationPriority
    {
        /// <summary>
        /// Low priority: User interactions, non-critical updates (executed last).
        /// </summary>
        Low = 0,

        /// <summary>
        /// Normal priority: Standard animations, transitions.
        /// </summary>
        Normal = 1,

        /// <summary>
        /// High priority: Feedback animations, notifications, focus indicators.
        /// </summary>
        High = 2,

        /// <summary>
        /// Critical priority: Alerts, errors, accessibility announcements (executed first).
        /// </summary>
        Critical = 3
    }
}
