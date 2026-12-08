using Avalonia.Controls;
using Avalonia.Interactivity;

namespace GvRv.Avalonia.Views;

/// <summary>Buttons, timeline and keys of this window (F1), like the WPF help but about what this version has.</summary>
public partial class HelpDialog : Window
{
    public HelpDialog()
    {
        InitializeComponent();
        ApplyTexts();
        Loc.Instance.LanguageChanged += OnLanguageChanged;
        Closed += (_, _) => Loc.Instance.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => ApplyTexts();

    private void ApplyTexts()
    {
        var loc = Loc.Instance;
        Title = loc["HelpTitle"];
        IntroText.Text = loc["HelpIntro"];
        BodyText.Text = loc["AvaloniaHelpBody"];
        CloseButton.Content = loc["HelpClose"];
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
