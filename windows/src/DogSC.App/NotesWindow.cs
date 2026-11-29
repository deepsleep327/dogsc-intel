using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace DogSC.App;

/// <summary>
/// 备忘录提词器浮窗：无边框、置顶、随「录制时隐藏浮岛」偏好从录制画面中排除。
/// 提词控制：自动滚动（播放/暂停 + 三档速度）与字号调节；内容自动保存。
/// </summary>
public sealed class NotesWindow : Window
{
    private const int WindowWidth = 280;
    private const int WindowHeight = 380;

    private static readonly double[] ScrollSpeeds = { 40, 90, 160 };
    private static readonly string[] ScrollSpeedLabels = { "慢", "中", "快" };

    private readonly TextBox _editor;
    private readonly Button _scrollButton;
    private readonly Button _speedDownButton;
    private readonly Button _speedUpButton;
    private readonly TextBlock _speedLabel;
    private readonly Button _fontDownButton;
    private readonly TextBlock _fontLabel;
    private readonly Button _fontUpButton;
    private readonly TextBlock _saveState;

    private ScrollViewer? _editorScrollViewer;
    private readonly DispatcherTimer _scrollTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(800) };

    private bool _autoScrolling;
    private int _scrollSpeedIndex = 1;
    private double _fontSize = 13;

    private bool _dragging;
    private PointInt32 _dragCursor;
    private PointInt32 _dragWindow;

    public TextBox Editor => _editor;

    public NotesWindow()
    {
        IslandWindow.Configure(this);

        _scrollTimer.Tick += (_, _) => AutoScrollTick();
        _saveTimer.Tick += (_, _) => SaveNow();

        // 顶栏（拖动区 + 关闭）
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

        // 编辑区
        _editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            PlaceholderText = "在这里记要点、贴提词稿…",
            FontSize = _fontSize,
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x00, 0, 0, 0)),
        };
        Microsoft.UI.Xaml.Controls.ScrollViewer.SetVerticalScrollBarVisibility(
            _editor,
            ScrollBarVisibility.Auto);
        _editor.Loaded += (_, _) => _editorScrollViewer = FindScrollViewer(_editor);
        _editor.TextChanged += (_, _) =>
        {
            _saveTimer.Stop();
            _saveTimer.Start();
        };

        // 提词控制条：播放/暂停 · 速度 · 字号
        _scrollButton = ControlButton("\uE768", "开始自动滚动提词");
        _scrollButton.Click += (_, _) => ToggleAutoScroll();
        _speedDownButton = ControlButton("−", "减慢滚动速度");
        _speedDownButton.Click += (_, _) => ChangeSpeed(-1);
        _speedLabel = SpeedLabel();
        _speedUpButton = ControlButton("+", "加快滚动速度");
        _speedUpButton.Click += (_, _) => ChangeSpeed(1);
        _fontDownButton = ControlButton("A−", "减小字号");
        _fontDownButton.Click += (_, _) => ChangeFontSize(-1);
        _fontLabel = new TextBlock
        {
            Text = $"{_fontSize:0}",
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
            MinWidth = 22,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        _fontUpButton = ControlButton("A+", "增大字号");
        _fontUpButton.Click += (_, _) => ChangeFontSize(1);

        var controlBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            Spacing = 6,
        };
        controlBar.Children.Add(_scrollButton);
        controlBar.Children.Add(Separator());
        controlBar.Children.Add(_speedDownButton);
        controlBar.Children.Add(_speedLabel);
        controlBar.Children.Add(_speedUpButton);
        controlBar.Children.Add(Separator());
        controlBar.Children.Add(_fontDownButton);
        controlBar.Children.Add(_fontLabel);
        controlBar.Children.Add(_fontUpButton);

        // 底部状态
        _saveState = new TextBlock
        {
            Text = "内容自动保存在本机",
            FontSize = 10,
            Opacity = 0.4,
            Margin = new Thickness(12, 4, 12, 6),
        };

        var root = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFA, 0xFF, 0xFF, 0xFF)),
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(titleBar, 0);
        root.Children.Add(titleBar);
        Grid.SetRow(_editor, 1);
        root.Children.Add(_editor);
        Grid.SetRow(controlBar, 2);
        root.Children.Add(controlBar);
        Grid.SetRow(_saveState, 3);
        root.Children.Add(_saveState);

        Content = root;
        Title = "DogSC 备忘录";

        IslandWindow.SetIslandSize(this, WindowWidth, WindowHeight, 12, centerOnWorkArea: true);

        _fontSize = IslandWindow.LoadNotesFontSize();
        _editor.FontSize = _fontSize;
        _fontLabel.Text = $"{_fontSize:0}";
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

        Closed += (_, _) => _scrollTimer.Stop();
    }

    private static Button ControlButton(string text, string tooltip)
    {
        var button = new Button
        {
            Content = text,
            Style = (Style)Application.Current.Resources["EditorToolButton"],
            MinHeight = 28,
            MinWidth = 30,
            Padding = new Thickness(6, 2, 6, 2),
            FontSize = 11,
        };
        ToolTipService.SetToolTip(button, tooltip);
        return button;
    }

    private static TextBlock SpeedLabel() => new()
    {
        Text = "中",
        FontSize = 11,
        VerticalAlignment = VerticalAlignment.Center,
        MinWidth = 20,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private static Border Separator() => new()
    {
        Width = 1,
        Height = 18,
        Margin = new Thickness(2, 0, 2, 0),
        Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xE4, 0xE7, 0xEB)),
    };

    private void ToggleAutoScroll()
    {
        if (_autoScrolling)
        {
            _autoScrolling = false;
            _scrollTimer.Stop();
            _scrollButton.Content = "\uE768";
            ToolTipService.SetToolTip(_scrollButton, "开始自动滚动提词");
            return;
        }

        if (_editorScrollViewer is null)
        {
            _editorScrollViewer = FindScrollViewer(_editor);
            if (_editorScrollViewer is null)
            {
                return;
            }
        }

        _autoScrolling = true;
        _scrollButton.Content = "\uE769";
        ToolTipService.SetToolTip(_scrollButton, "暂停自动滚动");
        _scrollTimer.Start();
    }

    private void AutoScrollTick()
    {
        if (_editorScrollViewer is null)
        {
            return;
        }

        double delta = ScrollSpeeds[_scrollSpeedIndex] * _scrollTimer.Interval.TotalSeconds;
        double next = _editorScrollViewer.VerticalOffset + delta;
        double max = Math.Max(_editorScrollViewer.ScrollableHeight, 0);
        if (next >= max)
        {
            _editorScrollViewer.ChangeView(null, max, null, true);
            ToggleAutoScroll();
            return;
        }

        _editorScrollViewer.ChangeView(null, next, null, true);
    }

    private void ChangeSpeed(int direction)
    {
        _scrollSpeedIndex = Math.Clamp(_scrollSpeedIndex + direction, 0, ScrollSpeeds.Length - 1);
        _speedLabel.Text = ScrollSpeedLabels[_scrollSpeedIndex];
    }

    private void ChangeFontSize(int direction)
    {
        _fontSize = Math.Clamp(_fontSize + direction, 11, 26);
        _editor.FontSize = _fontSize;
        _fontLabel.Text = $"{_fontSize:0}";
        IslandWindow.SaveNotesFontSize(_fontSize);
    }

    private void SaveNow()
    {
        _saveTimer.Stop();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IslandWindow.NotesFile)!);
            File.WriteAllText(IslandWindow.NotesFile, _editor.Text);
            _saveState.Text = $"已自动保存 · {DateTime.Now:HH:mm:ss}";
        }
        catch
        {
            _saveState.Text = "自动保存失败（内容仍在窗口中）";
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer viewer)
        {
            return viewer;
        }

        int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            var found = FindScrollViewer(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, index));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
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

        PointInt32 cursor = IslandWindow.GetCursorPosition();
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
