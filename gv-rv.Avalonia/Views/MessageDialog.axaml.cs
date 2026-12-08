using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GvRv.Avalonia.Views;

/// <summary>Message with one button, or a question with an action and Cancel (the WPF version uses MessageBox).</summary>
public partial class MessageDialog : Window
{
    public MessageDialog()
        : this(string.Empty, string.Empty, string.Empty, null)
    {
    }

    /// <param name="cancelText">Null for a message with the primary button only.</param>
    public MessageDialog(string title, string message, string primaryText, string? cancelText)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        PrimaryButton.Content = primaryText;
        CancelButton.Content = cancelText;
        CancelButton.IsVisible = cancelText is not null;
        // A message alone closes with Escape too.
        PrimaryButton.IsCancel = cancelText is null;
    }

    /// <summary>Shows the question; true when the action was chosen.</summary>
    public static Task<bool> AskAsync(Window owner, string title, string message, string actionText, string cancelText) =>
        new MessageDialog(title, message, actionText, cancelText).ShowDialog<bool>(owner);

    public static Task ShowAsync(Window owner, string title, string message, string closeText) =>
        new MessageDialog(title, message, closeText, null).ShowDialog<bool>(owner);

    private void OnPrimaryClick(object? sender, RoutedEventArgs e) => Close(true);

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);
}
