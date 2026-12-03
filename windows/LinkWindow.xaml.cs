using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace ClaudePerfis;

public partial class LinkWindow : Window
{
    private readonly string link;
    private bool opening;

    internal LinkWindow(ProfileStore profiles, string link)
    {
        this.link = link;
        InitializeComponent();
        Profiles.ItemsSource = profiles.List();
        Loaded += (_, _) => Profiles.Focus();
    }

    private void ProfileChanged(object sender, SelectionChangedEventArgs e) =>
        OpenButton.IsEnabled = !opening && Profiles.SelectedItem is Profile;

    private async void OpenLink(object sender, RoutedEventArgs e)
    {
        if (opening || Profiles.SelectedItem is not Profile profile)
            return;

        opening = true;
        Profiles.IsEnabled = false;
        CancelButton.IsEnabled = false;
        OpenButton.IsEnabled = false;
        try
        {
            await Task.Run(() => Desktop.Open(profile, link));
            Close();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or COMException)
        {
            Error.Text = error.Message;
            opening = false;
            Profiles.IsEnabled = true;
            CancelButton.IsEnabled = true;
            OpenButton.IsEnabled = true;
        }
    }

    private void Cancel(object sender, RoutedEventArgs e) => Close();
}
