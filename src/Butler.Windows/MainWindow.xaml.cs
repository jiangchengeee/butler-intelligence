using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Butler.Windows.Models;
using Butler.Windows.ViewModels;

namespace Butler.Windows;

public partial class MainWindow : Window
{
    private bool _allowClose;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        viewModel.ChatMessages.CollectionChanged += OnChatCollectionChanged;
        Loaded += (_, _) => PositionBottomRight();
        Closing += OnClosing;
    }

    public void ForceClose()
    {
        _allowClose = true;
        Close();
    }

    private void PositionBottomRight()
    {
        var work = SystemParameters.WorkArea;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Math.Max(work.Left + 12, work.Right - ActualWidth - 18);
        Top = Math.Max(work.Top + 12, work.Bottom - ActualHeight - 18);
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose)
            return;

        e.Cancel = true;
        Hide();
    }

    private void OnChatCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            ChatScroll.ScrollToEnd();
    }

    private void OnDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState != MouseButtonState.Pressed)
            return;

        try
        {
            DragMove();
        }
        catch
        {
            // 拖动过程中鼠标松开会抛异常，忽略即可。
        }
    }

    private void OnTogglePin(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsTopmost = !vm.IsTopmost;
    }

    private void OnToggleSettings(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsSettingsOpen = !vm.IsSettingsOpen;
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    private async void OnSend(object sender, RoutedEventArgs e) => await SendAsync();

    private async Task SendAsync()
    {
        if (DataContext is not MainViewModel vm)
            return;

        await vm.SendAsync();
        InputBox.Focus();
    }

    private void OnInputKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;

        e.Handled = true;
        _ = SendAsync();
    }

    private async void OnSwitchState(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.SwitchSelectedStateAsync();
    }

    private async void OnExecuteSuggestion(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.ExecuteSuggestionAsync();
    }

    private void OnDismissSuggestion(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.DismissSuggestion();
    }

    private async void OnPickState(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;

        if ((sender as System.Windows.Controls.Button)?.Tag is string stateId)
            await vm.PickStateAsync(stateId);
    }

    private void OnPermissionReadOnly(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.SetPermission(AiPermissionMode.ReadOnly);
    }

    private void OnPermissionSemiAuto(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.SetPermission(AiPermissionMode.SemiAuto);
    }

    private void OnPermissionFullAuto(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.SetPermission(AiPermissionMode.FullAuto);
    }

    private void OnCancelPicker(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.IsStatePickerOpen = false;
    }

    private async void OnVpnFastest(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            await vm.TestVpnAsync();
    }

    private void OnOpenLog(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.OpenLogFolder();
    }
}
