using System.IO;
using System.Windows;

namespace ClaudePerfis;

public partial class NameWindow : Window
{
    private readonly ProfileStore profiles;
    internal Profile? Profile { get; private set; }

    internal NameWindow(ProfileStore profiles)
    {
        this.profiles = profiles;
        InitializeComponent();
        Loaded += (_, _) => ProfileName.Focus();
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        try
        {
            Profile = profiles.Create(ProfileName.Text);
            DialogResult = true;
        }
        catch (Exception error) when (error is IOException or ArgumentException)
        {
            Error.Text = error.Message;
            ProfileName.Focus();
        }
    }
}
