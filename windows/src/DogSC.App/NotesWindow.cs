using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DogSC.App;

/// <summary>
/// 备忘录浮窗：无边框、置顶、随「录制时隐藏浮岛」偏好一起从录制画面中排除，
/// 可当提词器用。与录制浮岛共用 IslandWindow 的窗口策略与拖动手势。
/// </summary>
public sealed class NotesWindow : Window
{
    private const int Width = 280;
    private const int Height = 340;

    private readonly TextBox _editor;
    private bool _dragging;
    private Windows.Graphics.PointInt32 _dragCursor;
    private Windows.Graphics.PointInt32 _dragWindow;

    public TextBox Editor => _editor;

    public NotesWindow()
    {
        IslandWindow.Configure(this);

        var titleBar = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xF1, 0xF2, 0xF4)),
            Padding = new Thickness(12, 6, 8, 6),
        };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.PointerPressed += TitleBarPointerPressed;
        titleBar.PointerMoved += TitleBarPointerMoved;
        titleBar.PointerReleased += TitleBarPointerReleased;
        titleBar.PointerCaptureLost += (_, _) => _dragging = false;

        var title = new TextBlock
        {
            Text = "备忘录 · 不会被录进画面",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.65,
        };
        Grid.SetColumn(title, 0);
        titleBar.Children.Add(title);

        var closeButton = new Button
        {
            Content = new FontIcon { FontSize = 12, Glyph = "\uE711" },
            Style = (Style)Application.Current.Resources["EditorQuietButton"],
            MinHeight = 28,
            Padding = new Thickness(8, 2, 8, 2),
        };
        closeButton.Click += (_, _) => Close();
        Grid.SetColumn(closeButton, 1);
        titleBar.Children.Add(closeButton);

        _editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "在这里记要点、贴提词稿…",
            FontSize = 13,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x00, 0, 0, 0)),
        };
        Microsoft.UI.Xaml.Controls.ScrollViewer.SetVerticalScrollBarVisibility(
            _editor,
            ScrollBarVisibility.Auto);
        Grid.SetRow(_editor, 1);

        var root = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF)),
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.Children.Add(titleBar);
        root.Children.Add(_editor);

        var footer = new TextBlock
        {
            Text = "内容自动保存在本机",
            FontSize = 10,
            Opacity = 0.4,
            Margin = new Thickness(12, 4, 12, 6),
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
        Title = "DogSC 备忘录";

        IslandWindow.SetIslandSize(this, Width, Height, 12, centerOnWorkArea: true);

        try
        {
            if (File.Exists(IslandWindow.NotesFile))
            {
                _editor.Text = File.ReadAllText(IslandWindow.NotesFile);
            }
        }
        catch
        {
            // 备忘录读取失败按空内容开始。
        }

        var saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        saveTimer.Tick += (_, _) =>
        {
            saveTimer.Stop();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(IslandWindow.NotesFile)!);
                File.WriteAllText(IslandWindow.NotesFile, _editor.Text);
            }
            catch
            {
                // 存档失败不打断输入。
            }
        };
        _editor.TextChanged += (_, _) =>
        {
            saveTimer.Stop();
            saveTimer.Start();
        };
        Closed += (_, _) => saveTimer.Stop();
    }

    private void TitleBarPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _dragging = true;
        _dragCursor = IslandWindow.GetCursorPosition();
        _dragWindow = AppWindow.Position;
        if (sender is UIElement element)
        {
            element.CapturePointer(e.Pointer);
        }

        e.Handled = true;
    }

    private void TitleBarPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        Windows.Graphics.PointInt32 cursor = IslandWindow.GetCursorPosition();
        IslandWindow.MoveTo(
            this,
            _dragWindow.X + (cursor.X - _dragCursor.X),
            _dragWindow.Y + (cursor.Y - _dragCursor.Y));
        e.Handled = true;
    }

    private void TitleBarPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        if (sender is UIElement element)
        {
            element.ReleasePointerCapture(e.Pointer);
        }

        IslandWindow.ClampToWorkArea(this);
        e.Handled = true;
    }
}
