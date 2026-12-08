#if IOS || MACCATALYST
using System.Runtime.Versioning;
using CoreGraphics;
using Foundation;
using Microsoft.Maui.Controls.Handlers.Compatibility;
using Microsoft.Maui.Controls.Platform.Compatibility;
using Microsoft.Maui.Platform;
using UIKit;

namespace StoreExplorer.Handlers;

/// <summary>
/// Provides Apple's dynamic Liquid Glass navigation on iOS 26+ and MacCatalyst 26+:
/// - On MacCatalyst: overlays a floating native UIGlassEffect capsule on ShellRenderer's root view
///   while MAUI's docked UITabBar is hidden via Shell.SetTabBarIsVisible, so content flows edge-to-edge behind it.
/// - On iOS: preserves the native floating Liquid Glass UITabBar with scroll minimization.
/// </summary>
public sealed class LiquidGlassShellRenderer : ShellRenderer
{
    [SupportedOSPlatformGuard("ios26.0")]
    [SupportedOSPlatformGuard("maccatalyst26.0")]
    private static bool IsLiquidGlassOS =>
        OperatingSystem.IsIOSVersionAtLeast(26) || OperatingSystem.IsMacCatalystVersionAtLeast(26);

#if MACCATALYST
    private FloatingGlassTabBar? floatingBar;
    private IDisposable? scrollOffsetObserver;
    private UIScrollView? observedScrollView;
    private nfloat lastScrollY;
    private bool isFloatingBarHidden;
    private bool subscribedToShell;

    public override void ViewDidAppear(bool animated)
    {
        base.ViewDidAppear(animated);
        EnsureShellSubscription();
        EnsureFloatingBar();
        SyncFloatingBarState();
        AttachScrollObserver();
    }

    public override void ViewDidLayoutSubviews()
    {
        base.ViewDidLayoutSubviews();
        EnsureFloatingBar();
        LayoutFloatingBar();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DetachScrollObserver();

            if (subscribedToShell && Shell.Current is not null)
            {
                Shell.Current.Navigated -= OnShellNavigated;
                subscribedToShell = false;
            }

            floatingBar?.RemoveFromSuperview();
            floatingBar?.Dispose();
            floatingBar = null;
        }

        base.Dispose(disposing);
    }

    private void EnsureShellSubscription()
    {
        if (subscribedToShell || Shell.Current is null)
        {
            return;
        }

        Shell.Current.Navigated += OnShellNavigated;
        subscribedToShell = true;
    }

    private void EnsureFloatingBar()
    {
        if (View is null || floatingBar is not null)
        {
            return;
        }

        var items = BuildTabDescriptors();
        if (items.Count == 0)
        {
            return;
        }

        floatingBar = new FloatingGlassTabBar(items, OnFloatingTabSelected);
        View.AddSubview(floatingBar);
        LayoutFloatingBar();
        SyncFloatingBarState();
    }

    private static List<FloatingTabDescriptor> BuildTabDescriptors()
    {
        var result = new List<FloatingTabDescriptor>();
        var currentItem = Shell.Current?.CurrentItem;
        if (currentItem?.Items is null)
        {
            return result;
        }

        foreach (var section in currentItem.Items)
        {
            var content = section.CurrentItem ?? section.Items.FirstOrDefault();
            var title = content?.Title ?? section.Title ?? string.Empty;
            var route = content?.Route ?? section.Route ?? string.Empty;
            var iconName = content?.Icon is FileImageSource contentIcon
                ? contentIcon.File
                : section.Icon is FileImageSource sectionIcon
                    ? sectionIcon.File
                    : null;

            result.Add(new FloatingTabDescriptor(title, route, iconName));
        }

        return result;
    }

    private async void OnFloatingTabSelected(int index, string route)
    {
        if (string.IsNullOrWhiteSpace(route) || Shell.Current is null)
        {
            return;
        }

        try
        {
            floatingBar?.SetSelectedIndex(index, animated: true);
            await Shell.Current.GoToAsync($"//{route}");
        }
        catch
        {
            // Ignore if navigation is already transitioning.
        }
    }

    private void OnShellNavigated(object? sender, ShellNavigatedEventArgs e)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            EnsureFloatingBar();
            SyncFloatingBarState();
            floatingBar?.SetCompact(false, animated: true);
            LayoutFloatingBar();
            AttachScrollObserver();
        });
    }

    private void SyncFloatingBarState()
    {
        if (floatingBar is null || Shell.Current is null)
        {
            return;
        }

        var currentItem = Shell.Current.CurrentItem;
        if (currentItem?.Items is not null && currentItem.CurrentItem is not null)
        {
            for (var i = 0; i < currentItem.Items.Count; i++)
            {
                if (ReferenceEquals(currentItem.Items[i], currentItem.CurrentItem))
                {
                    floatingBar.SetSelectedIndex(i, animated: true);
                    break;
                }
            }
        }

        var navStackCount = Shell.Current.Navigation?.NavigationStack?.Count ?? 1;
        var shouldShow = navStackCount <= 1;

        if (isFloatingBarHidden == !shouldShow)
        {
            return;
        }

        isFloatingBarHidden = !shouldShow;
        floatingBar.UserInteractionEnabled = shouldShow;

        UIView.AnimateNotify(0.25, 0, UIViewAnimationOptions.CurveEaseInOut, () =>
        {
            floatingBar.Alpha = shouldShow ? 1f : 0f;
            floatingBar.Transform = shouldShow
                ? CGAffineTransform.MakeIdentity()
                : CGAffineTransform.MakeTranslation(0, 28);
        }, _ => { });
    }

    private void LayoutFloatingBar()
    {
        if (View is null || floatingBar is null)
        {
            return;
        }

        var bounds = View.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var targetSize = floatingBar.GetPreferredSize(bounds.Width);
        var bottomMargin = floatingBar.IsCompact ? (nfloat)14 : (nfloat)18;
        var x = (bounds.Width - targetSize.Width) / 2;
        var y = bounds.Height - targetSize.Height - bottomMargin;
        var targetFrame = new CGRect(x, y, targetSize.Width, targetSize.Height);

        if (floatingBar.Frame != targetFrame)
        {
            floatingBar.Frame = targetFrame;
        }

        if (View.Subviews.Length > 0 && !ReferenceEquals(View.Subviews[^1], floatingBar))
        {
            View.BringSubviewToFront(floatingBar);
        }
    }

    private void AttachScrollObserver()
    {
        var scrollView = FindVisibleScrollView(View);
        if (ReferenceEquals(scrollView, observedScrollView))
        {
            if (scrollView is not null)
            {
                EnsureBottomScrollInset(scrollView);
            }

            return;
        }

        DetachScrollObserver();

        if (scrollView is null)
        {
            return;
        }

        observedScrollView = scrollView;
        lastScrollY = scrollView.ContentOffset.Y;
        EnsureBottomScrollInset(scrollView);

        scrollOffsetObserver = scrollView.AddObserver(
            "contentOffset",
            NSKeyValueObservingOptions.New,
            _ => OnObservedScrollChanged());
    }

    private void DetachScrollObserver()
    {
        scrollOffsetObserver?.Dispose();
        scrollOffsetObserver = null;
        observedScrollView = null;
    }

    private static void EnsureBottomScrollInset(UIScrollView scrollView)
    {
        const double minBottomInset = 92.0;
        var currentInset = scrollView.ContentInset;
        if (currentInset.Bottom < minBottomInset)
        {
            scrollView.ContentInset = new UIEdgeInsets(
                currentInset.Top,
                currentInset.Left,
                (nfloat)minBottomInset,
                currentInset.Right);
        }
    }

    private void OnObservedScrollChanged()
    {
        if (observedScrollView is null || floatingBar is null || isFloatingBarHidden)
        {
            return;
        }

        var currentY = observedScrollView.ContentOffset.Y;
        var delta = currentY - lastScrollY;

        if (Math.Abs(delta) < 6)
        {
            return;
        }

        lastScrollY = currentY;

        var nearTop = currentY <= 16;
        var shouldCompact = !nearTop && delta > 0;

        if (floatingBar.IsCompact != shouldCompact)
        {
            floatingBar.SetCompact(shouldCompact, animated: true);
            UIView.AnimateNotify(0.34, 0, 0.78f, 0.35f, UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState, () =>
            {
                LayoutFloatingBar();
                floatingBar.LayoutIfNeeded();
            }, _ => { });
        }
    }

    private UIScrollView? FindVisibleScrollView(UIView? root)
    {
        if (root is null || ReferenceEquals(root, floatingBar) || root.Hidden || root.Alpha <= 0.01f)
        {
            return null;
        }

        if (root is UIScrollView scrollView && scrollView.Window is not null && scrollView.Bounds.Height > 0)
        {
            return scrollView;
        }

        foreach (var subview in root.Subviews)
        {
            var match = FindVisibleScrollView(subview);
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    private sealed record FloatingTabDescriptor(string Title, string Route, string? IconFileName);

    private sealed class FloatingGlassTabBar : UIView
    {
        private readonly Action<int, string> onSelected;
        private readonly UIVisualEffectView glassView;
        private readonly UIView selectionPill;
        private readonly List<FloatingTabButton> buttons = new();

        private int selectedIndex;
        private bool isCompact;

        public FloatingGlassTabBar(List<FloatingTabDescriptor> tabs, Action<int, string> onSelected)
        {
            this.onSelected = onSelected;

            BackgroundColor = UIColor.Clear;
            ClipsToBounds = false;

            Layer.ShadowColor = UIColor.Black.CGColor;
            Layer.ShadowOpacity = 0.18f;
            Layer.ShadowRadius = 18f;
            Layer.ShadowOffset = new CGSize(0, 8);

            glassView = new UIVisualEffectView(CreateGlassEffect())
            {
                ClipsToBounds = true
            };
            glassView.Layer.BorderWidth = 0.75f;
            AddSubview(glassView);

            selectionPill = new UIView
            {
                UserInteractionEnabled = false
            };
            glassView.ContentView.AddSubview(selectionPill);

            for (var i = 0; i < tabs.Count; i++)
            {
                var capturedIndex = i;
                var descriptor = tabs[i];
                var button = new FloatingTabButton(descriptor.Title, descriptor.IconFileName);
                button.TouchUpInside += (_, _) => this.onSelected(capturedIndex, descriptor.Route);
                buttons.Add(button);
                glassView.ContentView.AddSubview(button);
            }

            UpdateThemeColors();
            SetSelectedIndex(0, animated: false);

            if (Application.Current is not null)
            {
                Application.Current.RequestedThemeChanged += OnAppThemeChanged;
            }
        }

        public bool IsCompact => isCompact;

        protected override void Dispose(bool disposing)
        {
            if (disposing && Application.Current is not null)
            {
                Application.Current.RequestedThemeChanged -= OnAppThemeChanged;
            }

            base.Dispose(disposing);
        }

        private void OnAppThemeChanged(object? sender, AppThemeChangedEventArgs e)
        {
            MainThread.BeginInvokeOnMainThread(UpdateThemeColors);
        }

        public CGSize GetPreferredSize(nfloat availableWidth)
        {
            var maxWidth = Math.Max(220, availableWidth - 32);
            var desiredWidth = isCompact
                ? Math.Min(maxWidth, buttons.Count * 58 + 16)
                : Math.Min(maxWidth, buttons.Count * 88 + 20);
            var height = isCompact ? 48 : 62;
            return new CGSize((nfloat)desiredWidth, (nfloat)height);
        }

        public void SetSelectedIndex(int index, bool animated)
        {
            if (index < 0 || index >= buttons.Count)
            {
                return;
            }

            selectedIndex = index;
            UpdateButtonStates();

            if (!animated)
            {
                LayoutSelectionPill();
                return;
            }

            UIView.AnimateNotify(0.32, 0, 0.76f, 0.4f, UIViewAnimationOptions.AllowUserInteraction | UIViewAnimationOptions.BeginFromCurrentState, () =>
            {
                LayoutSelectionPill();
            }, _ => { });
        }

        public void SetCompact(bool compact, bool animated)
        {
            if (isCompact == compact)
            {
                return;
            }

            isCompact = compact;
            foreach (var button in buttons)
            {
                button.SetCompact(compact, animated);
            }

            SetNeedsLayout();
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();

            var bounds = Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            var cornerRadius = bounds.Height / 2;
            glassView.Frame = bounds;
            glassView.Layer.CornerRadius = cornerRadius;
            Layer.ShadowPath = UIBezierPath.FromRoundedRect(bounds, cornerRadius).CGPath;

            var horizontalInset = isCompact ? (nfloat)8 : (nfloat)10;
            var verticalInset = (nfloat)5;
            var innerWidth = bounds.Width - (horizontalInset * 2);
            var innerHeight = bounds.Height - (verticalInset * 2);
            var itemWidth = buttons.Count > 0 ? innerWidth / buttons.Count : 0;

            for (var i = 0; i < buttons.Count; i++)
            {
                buttons[i].Frame = new CGRect(
                    horizontalInset + (i * itemWidth),
                    verticalInset,
                    itemWidth,
                    innerHeight);
            }

            LayoutSelectionPill();
        }

        private void LayoutSelectionPill()
        {
            if (selectedIndex < 0 || selectedIndex >= buttons.Count)
            {
                return;
            }

            var targetFrame = buttons[selectedIndex].Frame;
            selectionPill.Frame = targetFrame;
            selectionPill.Layer.CornerRadius = targetFrame.Height / 2;
        }

        private bool IsDarkMode()
        {
            var requested = Application.Current?.RequestedTheme ?? AppTheme.Unspecified;
            return requested == AppTheme.Dark
                || (requested == AppTheme.Unspecified && TraitCollection.UserInterfaceStyle == UIUserInterfaceStyle.Dark);
        }

        private void UpdateButtonStates()
        {
            var isDark = IsDarkMode();
            var activeColor = isDark
                ? UIColor.FromRGB(0xAC, 0x99, 0xEA)
                : UIColor.FromRGB(0x51, 0x2B, 0xD4);
            var inactiveColor = isDark
                ? UIColor.FromWhiteAlpha(0.85f, 0.85f)
                : UIColor.FromWhiteAlpha(0.25f, 0.85f);

            for (var i = 0; i < buttons.Count; i++)
            {
                buttons[i].ApplyAppearance(i == selectedIndex, activeColor, inactiveColor);
            }
        }

        private void UpdateThemeColors()
        {
            var isDark = IsDarkMode();

            glassView.Layer.BorderColor = (isDark
                ? UIColor.FromWhiteAlpha(1.0f, 0.22f)
                : UIColor.FromWhiteAlpha(1.0f, 0.65f)).CGColor;

            selectionPill.BackgroundColor = isDark
                ? UIColor.FromWhiteAlpha(1.0f, 0.14f)
                : UIColor.FromRGB(0x51, 0x2B, 0xD4).ColorWithAlpha(0.12f);

            Layer.ShadowOpacity = isDark ? 0.40f : 0.16f;
            UpdateButtonStates();
        }

        private static UIVisualEffect CreateGlassEffect()
        {
            if (IsLiquidGlassOS)
            {
                try
                {
                    var glass = UIGlassEffect.Create(UIGlassEffectStyle.Regular);
                    glass.Interactive = true;
                    return glass;
                }
                catch
                {
                    // Fall back cleanly if UIGlassEffect is unavailable at runtime.
                }
            }

            return UIBlurEffect.FromStyle(UIBlurEffectStyle.SystemChromeMaterial);
        }
    }

    private sealed class FloatingTabButton : UIControl
    {
        private readonly UIImageView iconView;
        private readonly UILabel titleLabel;
        private bool isCompact;

        public FloatingTabButton(string title, string? iconFileName)
        {
            BackgroundColor = UIColor.Clear;

            UIImage? image = null;
            if (!string.IsNullOrWhiteSpace(iconFileName))
            {
                image = UIImage.FromBundle(iconFileName)?.ImageWithRenderingMode(UIImageRenderingMode.AlwaysTemplate);
            }

            iconView = new UIImageView(image)
            {
                ContentMode = UIViewContentMode.ScaleAspectFit,
                UserInteractionEnabled = false
            };

            titleLabel = new UILabel
            {
                Text = title,
                TextAlignment = UITextAlignment.Center,
                UserInteractionEnabled = false
            };
            if (UIFont.SystemFontOfSize(11, UIFontWeight.Semibold) is { } initialFont)
            {
                titleLabel.Font = initialFont;
            }

            AddSubview(iconView);
            AddSubview(titleLabel);
        }

        public void ApplyAppearance(bool selected, UIColor activeColor, UIColor inactiveColor)
        {
            var tint = selected ? activeColor : inactiveColor;
            iconView.TintColor = tint;
            titleLabel.TextColor = tint;
            if (UIFont.SystemFontOfSize(11, selected ? UIFontWeight.Bold : UIFontWeight.Medium) is { } font)
            {
                titleLabel.Font = font;
            }
        }

        public void SetCompact(bool compact, bool animated)
        {
            isCompact = compact;
            if (animated)
            {
                UIView.Animate(0.22, () =>
                {
                    titleLabel.Alpha = compact ? 0f : 1f;
                });
            }
            else
            {
                titleLabel.Alpha = compact ? 0f : 1f;
            }

            SetNeedsLayout();
        }

        public override void LayoutSubviews()
        {
            base.LayoutSubviews();

            var bounds = Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return;
            }

            if (isCompact)
            {
                var iconSize = (nfloat)20;
                iconView.Frame = new CGRect(
                    (bounds.Width - iconSize) / 2,
                    (bounds.Height - iconSize) / 2,
                    iconSize,
                    iconSize);
                titleLabel.Frame = CGRect.Empty;
            }
            else
            {
                var iconSize = (nfloat)20;
                var labelHeight = (nfloat)14;
                var spacing = (nfloat)3;
                var totalHeight = iconSize + spacing + labelHeight;
                var startY = (bounds.Height - totalHeight) / 2;

                iconView.Frame = new CGRect(
                    (bounds.Width - iconSize) / 2,
                    startY,
                    iconSize,
                    iconSize);

                titleLabel.Frame = new CGRect(
                    4,
                    startY + iconSize + spacing,
                    bounds.Width - 8,
                    labelHeight);
            }
        }
    }
#endif

    protected override IShellTabBarAppearanceTracker CreateTabBarAppearanceTracker() =>
        new LiquidGlassTabBarAppearanceTracker();

    protected override IShellNavBarAppearanceTracker CreateNavBarAppearanceTracker() =>
        new LiquidGlassNavBarAppearanceTracker();

    private sealed class LiquidGlassTabBarAppearanceTracker : IShellTabBarAppearanceTracker
    {
        private readonly ShellTabBarAppearanceTracker fallback = new();

        public void SetAppearance(UITabBarController controller, ShellAppearance appearance)
        {
            if (!IsLiquidGlassOS)
            {
                fallback.SetAppearance(controller, appearance);
                ApplyLegacyTranslucentTabBar(controller, appearance);
                return;
            }

            ApplyLiquidGlassTabBar(controller, appearance);
        }

        public void ResetAppearance(UITabBarController controller)
        {
            if (!IsLiquidGlassOS)
            {
                fallback.ResetAppearance(controller);
                ApplyLegacyTranslucentTabBar(controller, appearance: null);
                return;
            }

            ApplyLiquidGlassTabBar(controller, appearance: null);
        }

        public void UpdateLayout(UITabBarController controller)
        {
            if (!IsLiquidGlassOS)
            {
                fallback.UpdateLayout(controller);
            }

            ApplyDynamicTabBarBehavior(controller);
        }

        public void Dispose() => fallback.Dispose();

        private static void ApplyLiquidGlassTabBar(UITabBarController controller, ShellAppearance? appearance)
        {
            var tabBar = controller.TabBar;
            tabBar.Translucent = true;
            tabBar.Opaque = false;
            tabBar.BackgroundColor = UIColor.Clear;
            tabBar.BarTintColor = null;

            var selectedColor = appearance?.TabBarForegroundColor?.ToPlatform()
                ?? appearance?.TabBarTitleColor?.ToPlatform();
            var unselectedColor = appearance?.TabBarUnselectedColor?.ToPlatform();

            if (selectedColor is not null)
            {
                tabBar.TintColor = selectedColor;
            }

            if (unselectedColor is not null)
            {
                tabBar.UnselectedItemTintColor = unselectedColor;
            }

            ApplyDynamicTabBarBehavior(controller);
        }

        private static void ApplyLegacyTranslucentTabBar(UITabBarController controller, ShellAppearance? appearance)
        {
            var tabBar = controller.TabBar;
            tabBar.Translucent = true;
            tabBar.Opaque = false;
            tabBar.BackgroundColor = UIColor.Clear;
            tabBar.BarTintColor = null;

            var tabAppearance = new UITabBarAppearance();
            tabAppearance.ConfigureWithDefaultBackground();

            var selectedColor = appearance?.TabBarForegroundColor?.ToPlatform()
                ?? appearance?.TabBarTitleColor?.ToPlatform();
            var unselectedColor = appearance?.TabBarUnselectedColor?.ToPlatform();

            ApplyItemColors(tabAppearance.StackedLayoutAppearance, selectedColor, unselectedColor);
            ApplyItemColors(tabAppearance.InlineLayoutAppearance, selectedColor, unselectedColor);
            ApplyItemColors(tabAppearance.CompactInlineLayoutAppearance, selectedColor, unselectedColor);

            tabBar.StandardAppearance = tabAppearance;
            tabBar.ScrollEdgeAppearance = tabAppearance;

            ApplyDynamicTabBarBehavior(controller);
        }

        private static void ApplyDynamicTabBarBehavior(UITabBarController controller)
        {
            controller.EdgesForExtendedLayout = UIRectEdge.All;
            controller.ExtendedLayoutIncludesOpaqueBars = true;

            if (OperatingSystem.IsIOSVersionAtLeast(18) || OperatingSystem.IsMacCatalystVersionAtLeast(18))
            {
                controller.Mode = UITabBarControllerMode.TabBar;
            }

            if (IsLiquidGlassOS)
            {
                controller.TabBarMinimizeBehavior = UITabBarMinimizeBehavior.OnScrollDown;
            }
        }

        private static void ApplyItemColors(
            UITabBarItemAppearance itemAppearance,
            UIColor? selectedColor,
            UIColor? unselectedColor)
        {
            if (selectedColor is not null)
            {
                itemAppearance.Selected.IconColor = selectedColor;
                itemAppearance.Selected.TitleTextAttributes = new UIStringAttributes
                {
                    ForegroundColor = selectedColor
                };
            }

            if (unselectedColor is not null)
            {
                itemAppearance.Normal.IconColor = unselectedColor;
                itemAppearance.Normal.TitleTextAttributes = new UIStringAttributes
                {
                    ForegroundColor = unselectedColor
                };
            }
        }
    }

    private sealed class LiquidGlassNavBarAppearanceTracker : IShellNavBarAppearanceTracker
    {
        private readonly IShellNavBarAppearanceTracker fallback = new ShellNavBarAppearanceTracker();

        public void SetAppearance(UINavigationController controller, ShellAppearance appearance)
        {
            if (!IsLiquidGlassOS)
            {
                fallback.SetAppearance(controller, appearance);
                ApplyLegacyGlassNavBar(controller, appearance);
                return;
            }

            ApplyLiquidGlassNavBar(controller, appearance);
        }

        public void ResetAppearance(UINavigationController controller)
        {
            if (!IsLiquidGlassOS)
            {
                fallback.ResetAppearance(controller);
                ApplyLegacyGlassNavBar(controller, appearance: null);
                return;
            }

            ApplyLiquidGlassNavBar(controller, appearance: null);
        }

        public void SetHasShadow(UINavigationController controller, bool hasShadow)
        {
            if (!IsLiquidGlassOS)
            {
                fallback.SetHasShadow(controller, hasShadow);
            }
        }

        public void UpdateLayout(UINavigationController controller)
        {
            if (!IsLiquidGlassOS)
            {
                fallback.UpdateLayout(controller);
            }

            controller.EdgesForExtendedLayout = UIRectEdge.All;
            controller.ExtendedLayoutIncludesOpaqueBars = true;
        }

        public void Dispose() => fallback.Dispose();

        private static void ApplyLiquidGlassNavBar(UINavigationController controller, ShellAppearance? appearance)
        {
            controller.EdgesForExtendedLayout = UIRectEdge.All;
            controller.ExtendedLayoutIncludesOpaqueBars = true;

            var navBar = controller.NavigationBar;
            navBar.Translucent = true;
            navBar.Opaque = false;
            navBar.BackgroundColor = UIColor.Clear;
            navBar.BarTintColor = null;

            var tintColor = appearance?.ForegroundColor?.ToPlatform()
                ?? appearance?.TitleColor?.ToPlatform();

            if (tintColor is not null)
            {
                navBar.TintColor = tintColor;
            }
        }

        private static void ApplyLegacyGlassNavBar(UINavigationController controller, ShellAppearance? appearance)
        {
            controller.EdgesForExtendedLayout = UIRectEdge.All;
            controller.ExtendedLayoutIncludesOpaqueBars = true;

            var navBar = controller.NavigationBar;
            navBar.Translucent = true;
            navBar.Opaque = false;
            navBar.BackgroundColor = UIColor.Clear;
            navBar.BarTintColor = null;

            var navAppearance = new UINavigationBarAppearance();
            navAppearance.ConfigureWithDefaultBackground();

            var titleColor = appearance?.TitleColor?.ToPlatform()
                ?? appearance?.ForegroundColor?.ToPlatform();

            if (titleColor is not null)
            {
                navAppearance.TitleTextAttributes = new UIStringAttributes { ForegroundColor = titleColor };
                navAppearance.LargeTitleTextAttributes = new UIStringAttributes { ForegroundColor = titleColor };
            }

            navBar.StandardAppearance = navAppearance;
            navBar.ScrollEdgeAppearance = navAppearance;
            navBar.CompactAppearance = navAppearance;
        }
    }
}
#endif
