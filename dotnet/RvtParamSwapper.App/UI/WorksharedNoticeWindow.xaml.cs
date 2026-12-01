using System.Windows;

namespace RvtParamSwapper.App.UI
{
    public partial class WorksharedNoticeWindow : Window
    {
        public WorksharedNoticeWindow(bool requireConfirmation = true)
        {
            InitializeComponent();
            if (!requireConfirmation)
            {
                BtnCancel.Visibility = Visibility.Collapsed;
                BtnContinue.Content = "Got It";
            }
        }

        private void BtnContinue_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
