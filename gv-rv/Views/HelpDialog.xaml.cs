using System.Windows;

namespace GvRv.Views;

/// <summary>
/// Displays a localized reference of toolbar buttons, timeline controls, and keyboard shortcuts.
/// </summary>
public partial class HelpDialog : Window
{
    public HelpDialog()
    {
        InitializeComponent();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
