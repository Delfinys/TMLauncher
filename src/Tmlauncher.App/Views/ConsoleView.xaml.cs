using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using Tmlauncher.App.ViewModels;

namespace Tmlauncher.App.Views;

public partial class ConsoleView : UserControl
{
    private ConsoleViewModel? _viewModel;

    public ConsoleView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        Detach();

        _viewModel = e.NewValue as ConsoleViewModel;
        if (_viewModel is null)
            return;

        ((INotifyCollectionChanged)_viewModel.Lines).CollectionChanged += OnLinesChanged;
        ScrollToEnd();
    }

    private void OnLinesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_viewModel?.AutoScroll != true)
            return;

        if (Dispatcher.CheckAccess())
            ScrollToEnd();
        else
            Dispatcher.BeginInvoke(ScrollToEnd);
    }

    private void ScrollToEnd()
    {
        if (LogList.Items.Count == 0)
            return;

        LogList.ScrollIntoView(LogList.Items[^1]);
    }

    private void Detach()
    {
        if (_viewModel is not null)
            ((INotifyCollectionChanged)_viewModel.Lines).CollectionChanged -= OnLinesChanged;
        _viewModel = null;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Detach();
}
