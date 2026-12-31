using System.Windows;
using System.Windows.Input;

namespace OrbitLauncher.Views
{
    /// <summary>
    /// Minimalist dark modal dialog for single-line input (rename app, create/rename group).
    /// </summary>
    public partial class PromptDialog : Window
    {
        public string ResultText { get; private set; }

        public PromptDialog(string title, string initialValue)
        {
            InitializeComponent();
            TitleText.Text = title ?? string.Empty;
            InputBox.Text = initialValue ?? string.Empty;
            Loaded += delegate
            {
                InputBox.Focus();
                InputBox.SelectAll();
            };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            Accept();
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        private void InputBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                Accept();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                DialogResult = false;
                Close();
            }
        }

        private void Accept()
        {
            string trimmed = InputBox.Text != null ? InputBox.Text.Trim() : string.Empty;
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                InputBox.Focus();
                return;
            }
            ResultText = trimmed;
            DialogResult = true;
            Close();
        }
    }
}
