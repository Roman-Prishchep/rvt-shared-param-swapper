using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace RvtParamSwapper.App
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            ShowFatalMessage("Unexpected UI Error", e.Exception);
        }

        private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
            {
                ShowFatalMessage("Unhandled Application Error", ex);
            }
        }

        private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            e.SetObserved();
        }

        private static void ShowFatalMessage(string title, Exception ex)
        {
            try
            {
                MessageBox.Show(
                    $"An unexpected error occurred:\n\n{ex.Message}\n\n({ex.GetType().Name})",
                    title,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch
            {
                // Ignore secondary dialog error during shutdown
            }
        }
    }
}
