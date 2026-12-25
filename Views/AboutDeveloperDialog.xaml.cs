using System.Windows;
using System.Windows.Input;
using MahApps.Metro.Controls;

namespace SwiftGrab.Views
{
    /// <summary>
    /// Interaction logic for AboutDeveloperDialog.xaml
    /// A beautiful animated "About Developer" dialog with 3D effects.
    /// </summary>
    public partial class AboutDeveloperDialog : MetroWindow
    {
        public AboutDeveloperDialog()
        {
            InitializeComponent();
        }

        /// <summary>
        /// Closes the dialog when the close button is clicked.
        /// </summary>
        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        /// <summary>
        /// Allows dragging the window by clicking anywhere on the background.
        /// </summary>
        private void Grid_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left)
            {
                DragMove();
            }
        }

        /// <summary>
        /// Sets the developer profile image from a file path.
        /// </summary>
        /// <param name="imagePath">The path to the developer's image.</param>
        public void SetProfileImage(string imagePath)
        {
            // You can implement this to dynamically set the profile image
            // Example:
            // ProfileImage.Source = new BitmapImage(new Uri(imagePath, UriKind.RelativeOrAbsolute));
            // ProfilePlaceholder.Visibility = Visibility.Collapsed;
        }

        /// <summary>
        /// Sets the software logo image from a file path.
        /// </summary>
        /// <param name="logoPath">The path to the software logo.</param>
        public void SetLogoImage(string logoPath)
        {
            // You can implement this to dynamically set the logo
        }
    }
}