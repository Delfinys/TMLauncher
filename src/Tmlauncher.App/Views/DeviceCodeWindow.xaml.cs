using System.Windows;
using System.Windows.Input;
using Tmlauncher.App.Services;

namespace Tmlauncher.App.Views;

public partial class DeviceCodeWindow : Window
{
    private readonly DeviceCodePrompt _prompt;

    public DeviceCodeWindow(DeviceCodePrompt prompt)
    {
        _prompt = prompt;
        InitializeComponent();
        DataContext = this;
    }

    public string UserCode => _prompt.UserCode;
    public string VerificationUrl => string.IsNullOrWhiteSpace(_prompt.VerificationUrl)
        ? "https://microsoft.com/link"
        : _prompt.VerificationUrl;
    public string Message => _prompt.Message;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(UserCode);
        }
        catch
        {
            // буфер обмена может быть занят другим процессом
        }
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(VerificationUrl)
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // ссылку всегда можно открыть вручную
        }
    }
}
