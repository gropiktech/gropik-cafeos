using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Gropik.Launcher;

static class Ui
{
    public static readonly Brush Bg = Frozen(10, 13, 18), Panel = Frozen(22, 27, 34), Text = Frozen(230, 237, 243), Muted = Frozen(154, 167, 181),
        Green = Frozen(61, 220, 151), Amber = Frozen(245, 178, 66), Red = Frozen(255, 107, 107);
    static Brush Frozen(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }
    public static readonly FontFamily Font = new("Segoe UI");
    public static TextBlock Label(string t, double size, Brush color, FontWeight? w = null) =>
        new() { Text = t, FontSize = size, Foreground = color, FontFamily = Font, FontWeight = w ?? FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    public static string Clock(long sec) { sec = Math.Max(0, sec); return $"{sec / 3600}:{sec % 3600 / 60:00}:{sec % 60:00}"; }

    /// <summary>Stops a window from taking keyboard focus away from the customer's game or browser.</summary>
    public static void NoActivate(Window w)
    {
        w.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(w).Handle;
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, Native.GetWindowLong(h, Native.GWL_EXSTYLE) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        };
    }
}

/// <summary>
/// Full-screen cover across every monitor. Cannot be closed by the user.
/// Staff press Ctrl+Shift+M to open a small sign-in (username, PIN, reason) that starts maintenance mode through the agent and server.
/// </summary>
sealed class LockWindow : Window
{
    readonly TextBlock _pc = Ui.Label("", 44, Ui.Text, FontWeights.Bold), _sub = Ui.Label("", 18, Ui.Muted);
    readonly Border _staff;
    readonly TextBox _user = Field(), _reason = Field();
    readonly PasswordBox _pin = new() { FontSize = 16, Padding = new Thickness(8), Width = 300, Background = Ui.Bg, Foreground = Ui.Text, BorderBrush = Ui.Muted, MaxLength = 32 };
    readonly TextBlock _status = Ui.Label("", 13, Ui.Red);
    readonly Button _go = new() { Content = "Start maintenance", Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 12, 0, 0) };
    readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(60) };

    static TextBox Field() => new() { FontSize = 16, Padding = new Thickness(8), Width = 300, Background = Ui.Bg, Foreground = Ui.Text, CaretBrush = Ui.Text, BorderBrush = Ui.Muted, MaxLength = 200 };
    static StackPanel Row(string label, Control c) { var p = new StackPanel { Margin = new Thickness(0, 8, 0, 0) }; p.Children.Add(Ui.Label(label, 12, Ui.Muted)); p.Children.Add(c); return p; }

    public LockWindow()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual; Background = Ui.Bg;

        var form = new StackPanel { Margin = new Thickness(24) };
        form.Children.Add(Ui.Label("Staff: maintenance mode", 16, Ui.Text, FontWeights.SemiBold));
        form.Children.Add(Row("Username", _user)); form.Children.Add(Row("PIN", _pin)); form.Children.Add(Row("Reason (required)", _reason));
        form.Children.Add(_go); form.Children.Add(new Border { Height = 6 }); form.Children.Add(_status);
        form.Children.Add(Ui.Label("Esc to cancel", 11, Ui.Muted));
        _staff = new Border { Child = form, Background = Ui.Panel, BorderBrush = Ui.Muted, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 28, 0, 0), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Center };

        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(Ui.Label("GROPIK CAFÉOS", 14, Ui.Muted));
        s.Children.Add(new Border { Height = 18 });
        s.Children.Add(_pc);
        s.Children.Add(Ui.Label("Locked", 22, Ui.Green, FontWeights.SemiBold));
        s.Children.Add(new Border { Height = 12 });
        s.Children.Add(_sub);
        s.Children.Add(_staff);
        Content = s;

        Closing += (_, e) => e.Cancel = true;
        PreviewKeyDown += (_, e) =>
        {
            if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.M) { ToggleStaff(); e.Handled = true; }
            else if (e.Key == Key.Escape && _staff.Visibility == Visibility.Visible) { HideStaff(); e.Handled = true; }
            else if (e.Key == Key.Enter && _staff.Visibility == Visibility.Visible) { _ = Submit(); e.Handled = true; }
        };
        _go.Click += async (_, _) => await Submit();
        _autoHide.Tick += (_, _) => HideStaff();   // never leave the sign-in open for the next customer
        IsVisibleChanged += (_, _) => { if (!IsVisible) HideStaff(); };
        Cover();
    }

    public void Set(string pc, string sub) { _pc.Text = pc; _sub.Text = sub; }

    void ToggleStaff()
    {
        if (_staff.Visibility == Visibility.Visible) { HideStaff(); return; }
        _status.Text = ""; _staff.Visibility = Visibility.Visible; _autoHide.Stop(); _autoHide.Start(); _user.Focus();
    }

    void HideStaff()
    {
        _autoHide.Stop(); _staff.Visibility = Visibility.Collapsed;
        _pin.Clear(); _user.Clear(); _reason.Clear(); _status.Text = "";
    }

    async Task Submit()
    {
        if (!_go.IsEnabled) return;
        if (_user.Text.Trim().Length == 0 || _pin.Password.Length == 0 || _reason.Text.Trim().Length < 3) { _status.Text = "Enter username, PIN and a reason."; return; }
        _status.Foreground = Ui.Muted; _status.Text = "Checking…"; _go.IsEnabled = false;
        var r = await AgentClient.RequestMaintenanceAsync(_user.Text.Trim(), _pin.Password, _reason.Text.Trim());
        _pin.Clear(); _go.IsEnabled = true;
        if (r.Ok) { HideStaff(); return; }          // the agent unlocks within about a second
        _status.Foreground = Ui.Red; _status.Text = r.Error ?? "Could not start maintenance.";
    }

    /// <summary>Re-fits to all monitors and pulls itself back on top. Called twice a second while locked.</summary>
    public void Cover()
    {
        Left = SystemParameters.VirtualScreenLeft; Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth; Height = SystemParameters.VirtualScreenHeight;
        Topmost = true;
        if (IsVisible && !IsActive) Activate();
    }
}

/// <summary>Small always-on-top timer in the bottom-right corner. Never takes focus.</summary>
sealed class OverlayWindow : Window
{
    readonly TextBlock _label = Ui.Label("", 11, Ui.Muted), _time = Ui.Label("", 26, Ui.Green, FontWeights.Bold);
    readonly Border _box;

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = false;
        AllowsTransparency = true; Background = Brushes.Transparent; SizeToContent = SizeToContent.WidthAndHeight; Focusable = false;
        var s = new StackPanel { Margin = new Thickness(18, 10, 18, 12) };
        s.Children.Add(_label); s.Children.Add(_time);
        _box = new Border { Background = Ui.Panel, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), BorderBrush = Ui.Green, Child = s, MinWidth = 150 };
        Content = _box;
        Ui.NoActivate(this);
        Closing += (_, e) => e.Cancel = true;
        Loaded += (_, _) => Place();
        SizeChanged += (_, _) => Place();
    }

    void Place() { var wa = SystemParameters.WorkArea; Left = wa.Right - ActualWidth - 16; Top = wa.Bottom - ActualHeight - 16; }

    public void Set(string label, string time, Brush color) { _label.Text = label; _time.Text = time; _time.Foreground = color; _box.BorderBrush = color; }
}

/// <summary>Staff message. Closes itself after 30 seconds or when OK is pressed.</summary>
sealed class ToastWindow : Window
{
    public ToastWindow(string text)
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight; MaxWidth = 460; Background = Ui.Panel;
        var ok = new Button { Content = "OK", Width = 80, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
        ok.Click += (_, _) => Close();
        var s = new StackPanel { Margin = new Thickness(22) };
        s.Children.Add(Ui.Label("Message from staff", 12, Ui.Muted)); s.Children.Add(Ui.Label(text, 18, Ui.Text)); s.Children.Add(ok);
        Content = new Border { BorderThickness = new Thickness(1), BorderBrush = Ui.Green, CornerRadius = new CornerRadius(12), Child = s };
        Ui.NoActivate(this);
        Loaded += (_, _) => { Left = (SystemParameters.PrimaryScreenWidth - ActualWidth) / 2; Top = 40; };
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        t.Tick += (_, _) => { t.Stop(); Close(); };
        t.Start();
    }
}

/// <summary>Red strip at the top of the screen while staff are viewing or controlling this PC. Never takes focus.</summary>
sealed class BannerWindow : Window
{
    readonly TextBlock _text = Ui.Label("", 14, Brushes.White, FontWeights.SemiBold);

    public BannerWindow()
    {
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true; ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight; Focusable = false;
        Background = new SolidColorBrush(Color.FromRgb(200, 50, 50));
        _text.Margin = new Thickness(18, 6, 18, 6);
        Content = _text;
        Ui.NoActivate(this);
        Closing += (_, e) => e.Cancel = true;
        Loaded += (_, _) => Place(); SizeChanged += (_, _) => Place();
    }

    void Place() { Left = (SystemParameters.PrimaryScreenWidth - ActualWidth) / 2; Top = 0; }
    public void Set(string text) => _text.Text = text;
}
