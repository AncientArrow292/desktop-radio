using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using GtaRadio.Playback;

namespace GtaRadio.Mac;

internal sealed class SpotifySetupWindow : Window
{
    public SpotifySetupWindow()
    {
        Title = "Connect Spotify";
        Width = 465;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        CanResize = false;
        var clientId = new TextBox { Text = SpotifyApiPlayback.SavedClientId, Watermark = "Spotify app Client ID" };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var connect = new Button { Content = "Continue to Spotify" };
        connect.Click += async (_, _) =>
        {
            var id = clientId.Text?.Trim() ?? "";
            if (!Regex.IsMatch(id, @"\A[0-9a-fA-F]{32}\z"))
            {
                status.Text = "Enter the 32-character Spotify Client ID.";
                return;
            }

            connect.IsEnabled = false;
            status.Text = "Complete sign-in in your browser.";
            try
            {
                await SpotifyApiPlayback.ConnectClientAsync(id);
                status.Text = "Spotify connected. You can close this window.";
            }
            catch (Exception ex)
            {
                status.Text = ex is InvalidOperationException ? ex.Message : "Spotify sign-in could not finish.";
            }
            finally
            {
                connect.IsEnabled = true;
            }
        };

        Content = new StackPanel
        {
            Margin = new Thickness(18), Spacing = 8,
            Children =
            {
                new TextBlock { Text = "Add this redirect URI to your Spotify app at developer.spotify.com/dashboard.", TextWrapping = TextWrapping.Wrap },
                new TextBox { Text = SpotifyApiPlayback.RedirectUri, IsReadOnly = true },
                clientId, connect, status,
            },
        };
    }
}
