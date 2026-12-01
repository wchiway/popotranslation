using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using popotranslation.Views;

internal static class ThemeChecks
{
    public static void Run()
    {
        var resources = new ResourceDictionary();
        var systemIsDark = false;
        var highContrast = false;
        using var theme = new ThemeResources(
            Dispatcher.CurrentDispatcher,
            resources,
            systemIsDark: () => systemIsDark,
            observeSystemEvents: false,
            isHighContrast: () => highContrast);
        CheckThemeSource(resources, "Light.xaml", "System 浅色 provider 应选择浅色资源");

        systemIsDark = true;
        theme.RefreshSystemTheme();
        CheckThemeSource(resources, "Dark.xaml", "System 深色 provider 应选择深色资源");

        theme.SetTheme("Light");
        CheckThemeSource(resources, "Light.xaml", "显式浅色主题应覆盖深色系统 provider");

        theme.SetTheme("Dark");
        systemIsDark = false;
        CheckThemeSource(resources, "Dark.xaml", "显式深色主题应覆盖浅色系统 provider");

        highContrast = true;
        theme.RefreshSystemTheme();
        CheckThemeSource(resources, "HighContrast.xaml", "高对比度 provider 应优先选择高对比度资源");

        highContrast = false;
        theme.RefreshSystemTheme();
        CheckThemeSource(resources, "Dark.xaml", "退出高对比度后应恢复显式深色主题");

        theme.Dispose();
        highContrast = true;
        theme.RefreshSystemTheme();
        CheckThemeSource(resources, "Dark.xaml", "Dispose 后系统主题变化不得再更新资源");
        CheckDisabledControlThemes();
    }

    private static void CheckDisabledControlThemes()
    {
        var host = new StackPanel();
        host.Resources.MergedDictionaries.Add(LoadPalette("Light"));
        var fixtures = new (Control Control, string Chrome, double NormalOpacity)[]
        {
            (new TextBox { Text = "fixture" }, "Chrome", 0.55),
            (new PasswordBox(), "Chrome", 0.55),
            (new ComboBoxItem { Content = "fixture", IsSelected = true }, "ItemChrome", 0.55),
            (new ComboBox { Items = { "fixture" }, SelectedIndex = 0 }, "Chrome", 0.55),
            (new Button { Content = "fixture", Style = (Style)Application.Current.FindResource("PrimaryButton") }, "Chrome", 0.5),
            (new CheckBox { Content = "fixture", IsChecked = true }, "Box", 0.55),
            (new TabItem { Header = "fixture", IsSelected = true, Style = (Style)Application.Current.FindResource("NavigationItem") }, "ItemChrome", 0.55)
        };
        foreach (var fixture in fixtures)
        {
            fixture.Control.IsEnabled = false;
            host.Children.Add(fixture.Control);
        }

        foreach (var palette in new[] { "Light", "Dark", "HighContrast", "Light" })
        {
            host.Resources.MergedDictionaries[0] = LoadPalette(palette);
            host.Measure(new Size(480, 800));
            host.Arrange(new Rect(0, 0, 480, 800));
            host.UpdateLayout();
            foreach (var fixture in fixtures)
            {
                var chrome = (Border)fixture.Control.Template.FindName(fixture.Chrome, fixture.Control);
                var opacity = fixture.Control is CheckBox ? fixture.Control.Opacity : chrome.Opacity;
                Check(opacity == (palette == "HighContrast" ? 1 : fixture.NormalOpacity),
                    $"{palette}: {fixture.Control.GetType().Name} 禁用透明度未随主题更新");
                if (palette != "HighContrast") continue;
                Check(fixture.Control.Foreground is SolidColorBrush text && text.Color == SystemColors.GrayTextColor,
                    $"{fixture.Control.GetType().Name} 应使用系统禁用文字色");
                Check(chrome.Background is SolidColorBrush surface && surface.Color == SystemColors.ControlColor,
                    $"{fixture.Control.GetType().Name} 应使用系统控件背景色");
                CheckOpaqueVisuals(fixture.Control);
            }
        }
    }

    private static ResourceDictionary LoadPalette(string palette) => new()
    {
        Source = new Uri($"/popotranslation;component/Views/Styles/{palette}.xaml", UriKind.Relative)
    };

    private static void CheckOpaqueVisuals(DependencyObject node)
    {
        if (node is UIElement element)
            Check(element.Opacity == 1, $"高对比度下 {node.GetType().Name} 不得混合系统配色");
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(node); index++)
            CheckOpaqueVisuals(VisualTreeHelper.GetChild(node, index));
    }

    private static void CheckThemeSource(ResourceDictionary resources, string expectedFile, string message)
    {
        Check(resources.MergedDictionaries.Count == 1, "ThemeResources 应只替换自己的测试资源集合");
        var source = resources.MergedDictionaries[0].Source?.OriginalString;
        Check(source == $"/popotranslation;component/Views/Styles/{expectedFile}", message);
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
