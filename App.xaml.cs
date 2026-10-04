using System.Windows;
using System.Threading.Tasks;

namespace Moonsplice
{
    public partial class App : Application
    {
        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            var settings = Models.AppSettings.Load();

            if (settings.ShowSplashScreen)
            {
                // Show splash screen
                var splash = new SplashWindow();
                splash.Show();

                Random rnd = new Random();

                // Generates a number between 1 and 10 (inclusive)
                int delay = rnd.Next(3500, 6800);



                // Do actual initialization work
                await Task.Run(() =>
                {
                    System.Threading.Thread.Sleep(delay);

                    
                });

                // Fade out splash
                splash.Left = 50000;
                splash.Visibility = Visibility.Hidden;
                await Task.Delay(300);

                var splashMainWindow = new MainWindow();
                MainWindow = splashMainWindow;
                splashMainWindow.Show();
                splash.Close();
            }
            else
            {
                var mainWindow = new MainWindow();
                MainWindow = mainWindow;
                mainWindow.Show();
            }
        }
    }
}
