namespace StoreExplorer;

using StoreExplorer.Views;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        ConfigureNavigation();

        Routing.RegisterRoute(nameof(LoginPage), typeof(LoginPage));
        Routing.RegisterRoute(nameof(SignUpPage), typeof(SignUpPage));
        Routing.RegisterRoute(nameof(ForgotPasswordPage), typeof(ForgotPasswordPage));
    }

    private void ConfigureNavigation()
    {
        var destinations = new (string Title, string Icon, string Route, Type PageType)[]
        {
            ("Explore", "tab_explore.png", "MainPage", typeof(MainPage)),
            ("Favorites", "tab_favorites.png", "FavoritesPage", typeof(FavoritesPage)),
            ("Profile", "tab_profile.png", "ProfilePage", typeof(ProfilePage)),
            ("Settings", "tab_settings.png", "SettingsPage", typeof(SettingsPage))
        };

        var useBottomTabBar = DeviceInfo.Idiom == DeviceIdiom.Phone
            || DeviceInfo.Idiom == DeviceIdiom.Tablet
            || OperatingSystem.IsAndroid()
            || OperatingSystem.IsIOS()
            || OperatingSystem.IsMacCatalyst();

        if (useBottomTabBar)
        {
            FlyoutBehavior = FlyoutBehavior.Disabled;

            var tabBar = new TabBar();
            if (OperatingSystem.IsMacCatalyst())
            {
                // Hide the docked UIKit UITabBar on MacCatalyst so pages extend full-height
                // underneath our floating Liquid Glass capsule overlay.
                Shell.SetTabBarIsVisible(tabBar, false);
            }

            foreach (var (title, icon, route, pageType) in destinations)
            {
                var content = new ShellContent
                {
                    Title = title,
                    Icon = icon,
                    Route = route,
                    ContentTemplate = new DataTemplate(pageType)
                };

                if (OperatingSystem.IsMacCatalyst())
                {
                    Shell.SetTabBarIsVisible(content, false);
                }

                tabBar.Items.Add(content);
            }

            Items.Add(tabBar);
        }
        else
        {
            FlyoutBehavior = FlyoutBehavior.Locked;
            FlyoutWidth = 220;

            foreach (var (title, icon, route, pageType) in destinations)
            {
                var flyoutItem = new FlyoutItem
                {
                    Title = title,
                    Icon = icon,
                    Route = $"{route}Section"
                };

                flyoutItem.Items.Add(new ShellContent
                {
                    Title = title,
                    Route = route,
                    ContentTemplate = new DataTemplate(pageType)
                });

                Items.Add(flyoutItem);
            }
        }
    }
}
