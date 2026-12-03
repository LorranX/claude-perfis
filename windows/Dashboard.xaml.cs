using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace ClaudePerfis;

public partial class Dashboard : Window
{
    private readonly ProfileStore profiles;
    private bool opening;

    internal Dashboard(ProfileStore profiles)
    {
        this.profiles = profiles;
        InitializeComponent();
        RefreshProfiles(ProfileStore.Primary.Name);
        RefreshLinks(this, EventArgs.Empty);
    }

    private void RefreshProfiles(string selected)
    {
        var items = profiles.List();
        Profiles.ItemsSource = items;
        Profiles.SelectedItem = items.FirstOrDefault(profile => profile.Name == selected) ?? items[0];
    }

    private void ProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateProfileActions();
        Status.Text = string.Empty;
    }

    private void UpdateProfileActions()
    {
        OpenButton.IsEnabled = !opening && Profiles.SelectedItem is Profile;
    }

    private async void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (opening || Profiles.SelectedItem is not Profile profile)
            return;

        opening = true;
        UpdateProfileActions();
        Status.Text = $"Abrindo {profile.Name}…";
        try
        {
            await Task.Run(() => Desktop.Open(profile, null));
            Status.Text = $"Abertura solicitada para {profile.Name}.";
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or COMException)
        {
            Status.Text = error.Message;
        }
        finally
        {
            opening = false;
            UpdateProfileActions();
        }
    }

    private void CreateProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new NameWindow(profiles) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Profile is { } profile)
        {
            RefreshProfiles(profile.Name);
            Status.Text = $"Perfil {profile.Name} criado.";
        }
    }

    private void RefreshLinks(object? sender, EventArgs e)
    {
        var ownsLinks = Desktop.OwnsLinks();
        LinkStatus.Text = ownsLinks ? "Quando o navegador voltar, escolha o perfil em que iniciou o login."
            : "Antes de entrar em uma conta extra, selecione Claude Perfis para o tipo CLAUDE.";
        SettingsButton.Content = ownsLinks ? "Alterar no Windows" : "Configurar no Windows";
    }

    private void ConfigureLinks(object sender, RoutedEventArgs e)
    {
        try { Desktop.OpenLinkSettings(); }
        catch (Win32Exception error) { Status.Text = error.Message; }
    }
}
