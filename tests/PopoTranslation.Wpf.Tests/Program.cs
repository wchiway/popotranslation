using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        Application? application = null;
        try
        {
            StartupRegistrationChecks.Run();
            LifetimeChecks.Run();
            ShortcutChecks.Run();
            UiDispatcherChecks.Run();
            UpdateChecks.RunAsync().GetAwaiter().GetResult();

            application = CreateTestApplication();
            LocalizationChecks.Run();
            PageChecks.Run();
            ThemeChecks.Run();
            Console.WriteLine("WPF 生命周期、快捷键、派发、更新、页面与主题检查通过。");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            if (application is not null) application.Shutdown();
        }
    }

    private static Application CreateTestApplication()
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/popotranslation;component/Views/Styles/Light.xaml", UriKind.Relative)
        });
        application.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/popotranslation;component/Views/Styles/Controls.xaml", UriKind.Relative)
        });
        return application;
    }
}
