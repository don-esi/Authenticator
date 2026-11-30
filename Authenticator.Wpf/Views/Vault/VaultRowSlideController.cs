using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Authenticator;

/// <summary>Swipe-to-reveal row actions for the vault list (Edit / Delete / Fill / Login).</summary>
internal sealed class VaultRowSlideController
{
    public const double ActionWidth = 184;
    private const double OpenThreshold = 0.45;

    private readonly FrameworkElement _relativeTo;
    private readonly Action<VaultRow> _onRowClick;

    private Border? _front;
    private TranslateTransform? _transform;
    private double _actionWidth = ActionWidth;
    private Point _start;
    private double _originX;
    private bool _moved;

    public VaultRowSlideController(FrameworkElement relativeTo, Action<VaultRow> onRowClick)
    {
        _relativeTo = relativeTo;
        _onRowClick = onRowClick;
    }

    public void OnLoaded(Border border)
    {
        border.RenderTransform = new TranslateTransform();
        border.Tag = ActionWidth;
        SetActionsVisible(border, visible: false);
    }

    public void OnMouseLeftButtonDown(Border front, MouseButtonEventArgs e)
    {
        var transform = EnsureMutableTransform(front);
        if (!ReferenceEquals(_front, front))
            CloseOpen();

        _front = front;
        _transform = transform;
        _actionWidth = front.Tag is double w ? w : ActionWidth;
        _start = e.GetPosition(_relativeTo);
        _originX = transform.X;
        _moved = false;
        front.CaptureMouse();
        e.Handled = true;
    }

    public void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_front is null || _transform is null || e.LeftButton != MouseButtonState.Pressed)
            return;
        if (!ReferenceEquals(sender, _front))
            return;

        var current = e.GetPosition(_relativeTo);
        var dx = current.X - _start.X;
        if (Math.Abs(dx) > 4)
        {
            _moved = true;
            SetActionsVisible(_front, visible: true);
        }

        _transform.X = Math.Clamp(_originX + dx, -_actionWidth, 0);
        e.Handled = true;
    }

    public void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_front is null || _transform is null)
            return;
        if (!ReferenceEquals(sender, _front))
            return;

        var front = _front;
        var transform = _transform;
        var moved = _moved;
        var width = _actionWidth;

        front.ReleaseMouseCapture();
        e.Handled = true;

        if (!moved)
        {
            CloseOpen();
            if (front.DataContext is VaultRow row)
                _onRowClick(row);
            return;
        }

        var open = transform.X <= -width * OpenThreshold;
        transform.X = open ? -width : 0;
        if (!open)
        {
            SetActionsVisible(front, visible: false);
            _front = null;
            _transform = null;
        }
    }

    public void OnLostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_front is null || _transform is null)
            return;
        if (!ReferenceEquals(sender, _front))
            return;

        var open = _transform.X <= -_actionWidth * OpenThreshold;
        _transform.X = open ? -_actionWidth : 0;
        if (!open)
        {
            SetActionsVisible(_front, visible: false);
            _front = null;
            _transform = null;
        }
    }

    public void CloseOpen()
    {
        if (_front is not null)
            SetActionsVisible(_front, visible: false);
        if (_transform is { IsFrozen: false })
            _transform.X = 0;
        _front = null;
        _transform = null;
        _moved = false;
    }

    private static TranslateTransform EnsureMutableTransform(Border front)
    {
        if (front.RenderTransform is TranslateTransform { IsFrozen: false } existing)
            return existing;
        var transform = new TranslateTransform();
        front.RenderTransform = transform;
        return transform;
    }

    private static void SetActionsVisible(Border front, bool visible)
    {
        if (FindSlideActions(front) is not { } actions)
            return;
        actions.Opacity = visible ? 1 : 0;
        actions.IsHitTestVisible = visible;
    }

    private static FrameworkElement? FindSlideActions(Border front)
    {
        if (VisualTreeHelper.GetParent(front) is not Panel host)
            return null;

        FrameworkElement? fallback = null;
        foreach (UIElement child in host.Children)
        {
            if (ReferenceEquals(child, front) || child is not FrameworkElement fe)
                continue;
            if (fe.Tag is "SlideActions")
                return fe;
            fallback ??= fe;
        }

        return fallback;
    }
}
