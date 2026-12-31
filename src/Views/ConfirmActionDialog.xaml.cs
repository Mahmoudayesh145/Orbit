using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace OrbitLauncher.Views
{
    /// <summary>
    /// Minimalist themed modal confirmation dialog for system power actions (Restart / Shut Down).
    /// </summary>
    public partial class ConfirmActionDialog : Window
    {
        public ConfirmActionDialog(string title, string message, string confirmLabel, bool isShutdownStyle)
        {
            InitializeComponent();
            TitleText.Text = title ?? string.Empty;
            MessageText.Text = message ?? string.Empty;
            ConfirmButton.Content = confirmLabel ?? "Confirm";

            if (isShutdownStyle)
            {
                AccentBadge.Background = new SolidColorBrush(Color.FromArgb(38, 242, 116, 116));
                AccentBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(115, 242, 116, 116));
                BadgeIconPath.Stroke = new SolidColorBrush(Color.FromRgb(246, 134, 134));
                BadgeIconPath.Data = Geometry.Parse("M 8,1.5 L 8,7.2 M 4.2,3.8 A 5.6,5.6 0 1 0 11.8,3.8");

                ConfirmButton.Foreground = new SolidColorBrush(Color.FromRgb(20, 12, 14));
                ConfirmButton.Background = new LinearGradientBrush(
                    Color.FromRgb(250, 145, 145),
                    Color.FromRgb(225, 86, 86),
                    45);
            }
            else
            {
                AccentBadge.Background = new SolidColorBrush(Color.FromArgb(38, 137, 207, 240));
                AccentBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(115, 137, 207, 240));
                BadgeIconPath.Stroke = new SolidColorBrush(Color.FromRgb(137, 207, 240));
                BadgeIconPath.Data = Geometry.Parse("M 13,5 A 5.6,5.6 0 1 0 14,9.2 M 10.6,2.2 L 13.6,5.2 L 10.0,6.2");

                ConfirmButton.Foreground = new SolidColorBrush(Color.FromRgb(15, 20, 26));
                ConfirmButton.Background = new LinearGradientBrush(
                    Color.FromRgb(189, 230, 252),
                    Color.FromRgb(102, 179, 220),
                    45);
            }

            Loaded += delegate
            {
                CancelButton.Focus();
            };
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
            Close();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
                Close();
            }
        }
    }
}
