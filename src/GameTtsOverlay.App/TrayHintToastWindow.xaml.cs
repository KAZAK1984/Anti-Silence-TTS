using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GameTtsOverlay.App;

public partial class TrayHintToastWindow : Window
{
    private readonly DispatcherTimer _closeTimer;
    private DoubleAnimation? _activeFadeAnimation;
    private bool _fadingOut;
    private bool _clickedToClose;

    public TrayHintToastWindow(string? title = null, string? body = null)
    {
        InitializeComponent();

        if (!string.IsNullOrWhiteSpace(title))
        {
            TitleTextBlock.Text = title;
        }
        if (!string.IsNullOrWhiteSpace(body))
        {
            BodyTextBlock.Text = body;
        }

        _closeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(3.5)
        };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            if (!_clickedToClose && RootBorder.IsMouseOver)
            {
                return;
            }

            FadeOutAndClose();
        };

        Loaded += (_, _) =>
        {
            PositionNearTray();
            if (!RootBorder.IsMouseOver)
            {
                _closeTimer.Start();
            }
        };
    }

    private void PositionNearTray()
    {
        var workArea = SystemParameters.WorkArea;
        Left = Math.Round(workArea.Right - ActualWidth - 10);
        Top = Math.Round(workArea.Bottom - ActualHeight - 10);
    }

    private void RootBorder_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_clickedToClose) return;

        _closeTimer.Stop();
        CancelFadeOut();
    }

    private void RootBorder_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (_clickedToClose) return;

        CancelFadeOut();
        _closeTimer.Stop();
        _closeTimer.Interval = TimeSpan.FromMilliseconds(500);
        _closeTimer.Start();
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _clickedToClose = true;
        _closeTimer.Stop();
        FadeOutAndClose();
    }

    private void CancelFadeOut()
    {
        if (!_fadingOut) return;
        _fadingOut = false;
        _activeFadeAnimation = null;
        BeginAnimation(OpacityProperty, null);
        Opacity = 1.0;
    }

    private void FadeOutAndClose()
    {
        if (_fadingOut) return;
        _fadingOut = true;

        var anim = new DoubleAnimation(Opacity, 0.0, TimeSpan.FromMilliseconds(250))
        {
            FillBehavior = FillBehavior.Stop
        };
        _activeFadeAnimation = anim;

        anim.Completed += (_, _) =>
        {
            // Ignore Completed events fired when CancelFadeOut stops the animation.
            if (!_fadingOut || !ReferenceEquals(_activeFadeAnimation, anim))
            {
                return;
            }

            Opacity = 0;
            Close();
        };
        BeginAnimation(OpacityProperty, anim);
    }
}
