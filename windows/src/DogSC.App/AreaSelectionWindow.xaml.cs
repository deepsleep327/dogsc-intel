using DogSC.Capture.Graphics;
using DogSC.Core.Project;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;
using Windows.Graphics;

namespace DogSC.App;

/// <summary>覆盖在目标显示器上的区域选择层，返回相对该显示器的归一化矩形。</summary>
public sealed partial class AreaSelectionWindow : Window
{
    private readonly TaskCompletionSource<NormalizedRect?> _completion = new();
    private Point? _origin;
    private bool _dragging;

    public AreaSelectionWindow(PixelRect displayBounds, string displayName)
    {
        InitializeComponent();
        Title = $"选择录制区域 · {displayName}";
        AppWindow.MoveAndResize(new RectInt32(
            displayBounds.X,
            displayBounds.Y,
            displayBounds.Width,
            displayBounds.Height));

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
        }

        try { AppWindow.IsShownInSwitchers = false; } catch { }
        Closed += (_, _) => _completion.TrySetResult(null);
    }

    public async Task<NormalizedRect?> PickAsync()
    {
        Activate();
        return await _completion.Task;
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _origin = Clamp(e.GetCurrentPoint(CanvasRoot).Position);
        _dragging = true;
        CanvasRoot.CapturePointer(e.Pointer);
        Selection.Visibility = Visibility.Visible;
        UpdateSelection(_origin.Value);
        e.Handled = true;
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || _origin is null)
        {
            return;
        }

        UpdateSelection(Clamp(e.GetCurrentPoint(CanvasRoot).Position));
        e.Handled = true;
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging || _origin is null)
        {
            return;
        }

        _dragging = false;
        Point end = Clamp(e.GetCurrentPoint(CanvasRoot).Position);
        double width = Math.Abs(end.X - _origin.Value.X) / Math.Max(CanvasRoot.ActualWidth, 1);
        double height = Math.Abs(end.Y - _origin.Value.Y) / Math.Max(CanvasRoot.ActualHeight, 1);
        if (width < 0.02 || height < 0.02)
        {
            Finish(null);
            return;
        }

        var selection = new NormalizedRect(
            Math.Min(_origin.Value.X, end.X) / Math.Max(CanvasRoot.ActualWidth, 1),
            Math.Min(_origin.Value.Y, end.Y) / Math.Max(CanvasRoot.ActualHeight, 1),
            width,
            height).Constrained();
        Finish(selection);
    }

    private void OnPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            Finish(null);
        }
    }

    private void CancelClick(object sender, RoutedEventArgs e) => Finish(null);

    private void OnEscapeInvoked(
        KeyboardAccelerator sender,
        KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Finish(null);
    }

    private void UpdateSelection(Point current)
    {
        if (_origin is null)
        {
            return;
        }

        double left = Math.Min(_origin.Value.X, current.X);
        double top = Math.Min(_origin.Value.Y, current.Y);
        Canvas.SetLeft(Selection, left);
        Canvas.SetTop(Selection, top);
        Selection.Width = Math.Abs(current.X - _origin.Value.X);
        Selection.Height = Math.Abs(current.Y - _origin.Value.Y);
    }

    private Point Clamp(Point point) => new(
        Math.Clamp(point.X, 0, Math.Max(CanvasRoot.ActualWidth, 1)),
        Math.Clamp(point.Y, 0, Math.Max(CanvasRoot.ActualHeight, 1)));

    private void Finish(NormalizedRect? selection)
    {
        if (_completion.TrySetResult(selection))
        {
            Close();
        }
    }
}
