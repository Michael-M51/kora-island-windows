using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Animation;

namespace KoraIsland.App.Views;

/// <summary>
/// One-shot eased changes to a number property, where starting a new one takes over from the last. The animation holds
/// its end value until it completes and only then stores it: storing it first would show the end state for a frame,
/// because a new animation has no effect until its clock's first tick.
/// </summary>
internal static class Tween
{
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, int>> Runs = new();

    /// <summary>
    /// Eases <paramref name="property"/> from <paramref name="from"/> (default: where it is now) to <paramref name="to"/>.
    /// <paramref name="done"/> runs on arrival, not if another tween took the property over.
    /// </summary>
    public static void To(DependencyObject target, DependencyProperty property, double to, int ms, double? from = null,
        int delayMs = 0, IEasingFunction? ease = null, Action? done = null)
    {
        var runs = Runs.GetOrCreateValue(target);
        int id = runs.TryGetValue(property, out var last) ? last + 1 : 1;
        runs[property] = id;
        var animatable = (IAnimatable)target;
        double start = from ?? (double)target.GetValue(property);
        if ((ms <= 0 && delayMs <= 0) || Math.Abs(start - to) < 0.005)
        {
            animatable.BeginAnimation(property, null); target.SetValue(property, to); done?.Invoke(); return;
        }
        target.SetValue(property, start); // what shows during a delay
        var animation = new DoubleAnimation(start, to, TimeSpan.FromMilliseconds(Math.Max(1, ms)))
        {
            BeginTime = TimeSpan.FromMilliseconds(delayMs), EasingFunction = ease ?? new SineEase { EasingMode = EasingMode.EaseInOut },
            FillBehavior = FillBehavior.HoldEnd
        };
        animation.Completed += (_, _) =>
        {
            if (runs[property] != id) return;
            target.SetValue(property, to); animatable.BeginAnimation(property, null); done?.Invoke();
        };
        animatable.BeginAnimation(property, animation);
    }
}
