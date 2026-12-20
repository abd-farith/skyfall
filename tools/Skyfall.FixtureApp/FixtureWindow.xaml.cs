using System.Windows;

namespace Skyfall.FixtureApp;

/// <summary>A tiny app for testing Skyfall's Background and Drive modes without touching real apps.</summary>
public partial class FixtureWindow : Window
{
    public FixtureWindow() => InitializeComponent();

    private void OnSearch(object sender, RoutedEventArgs e) => ResultLabel.Text = $"Results for {SearchBox.Text}";

    private void OnSend(object sender, RoutedEventArgs e) => SentLabel.Text = $"Sent: {Message.Text}";
}
