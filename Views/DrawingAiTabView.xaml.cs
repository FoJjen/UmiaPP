using System.Windows;
using System.Windows.Controls;
using UmiaPP.ViewModels;

namespace UmiaPP.Views;

public partial class DrawingAiTabView : UserControl
{
    public DrawingAiTabView() => InitializeComponent();

    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is DrawingAiTabViewModel viewModel)
            viewModel.NewApiKey = ApiKeyBox.Password;
    }

    private void GitHubTokenBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is DrawingAiTabViewModel viewModel)
            viewModel.NewGitHubToken = GitHubTokenBox.Password;
    }
}
