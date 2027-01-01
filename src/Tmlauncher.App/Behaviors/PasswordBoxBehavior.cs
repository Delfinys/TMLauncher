using System.Windows;
using System.Windows.Controls;

namespace Tmlauncher.App.Behaviors;

/// <summary>
/// Двусторонняя привязка PasswordBox.Password (у WPF нет встроенной).
/// </summary>
public static class PasswordBoxBehavior
{
    public static readonly DependencyProperty BoundPasswordProperty =
        DependencyProperty.RegisterAttached(
            "BoundPassword",
            typeof(string),
            typeof(PasswordBoxBehavior),
            new FrameworkPropertyMetadata(
                null,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnBoundPasswordChanged));

    private static readonly DependencyProperty IsUpdatingProperty =
        DependencyProperty.RegisterAttached(
            "IsUpdating",
            typeof(bool),
            typeof(PasswordBoxBehavior),
            new PropertyMetadata(false));

    private static readonly DependencyProperty IsAttachedProperty =
        DependencyProperty.RegisterAttached(
            "IsAttached",
            typeof(bool),
            typeof(PasswordBoxBehavior),
            new PropertyMetadata(false));

    public static string GetBoundPassword(DependencyObject d) => d.GetValue(BoundPasswordProperty) as string ?? "";

    public static void SetBoundPassword(DependencyObject d, string value) => d.SetValue(BoundPasswordProperty, value);

    private static void OnBoundPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox box)
            return;

        if (!(bool)box.GetValue(IsAttachedProperty))
        {
            box.PasswordChanged += OnPasswordChanged;
            box.SetValue(IsAttachedProperty, true);
        }

        if ((bool)box.GetValue(IsUpdatingProperty))
            return;

        var value = e.NewValue as string ?? "";
        if (box.Password != value)
            box.Password = value;
    }

    private static void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        var box = (PasswordBox)sender;
        box.SetValue(IsUpdatingProperty, true);
        SetBoundPassword(box, box.Password);
        box.SetValue(IsUpdatingProperty, false);
    }
}
