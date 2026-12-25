using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FModel.Views.Resources.Controls.Viewers;

/// <summary>An image that fits its area: the wheel zooms around the pointer, dragging moves, double-click fits again.</summary>
public class ZoomableImage : Border
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(ZoomableImage), new PropertyMetadata(null, OnSourceChanged));

    public ImageSource Source
    {
        get => (ImageSource) GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    private readonly Image _image = new() { Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
    private readonly MatrixTransform _transform = new();
    private Point? _last;

    public ZoomableImage()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _image.RenderTransform = _transform;
        Child = _image;
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var view = (ZoomableImage) d;
        view._image.Source = (ImageSource) e.NewValue;
        view._transform.Matrix = Matrix.Identity;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true;
        var matrix = _transform.Matrix;
        var scale = Math.Clamp(matrix.M11 * Math.Pow(1.2, e.Delta / 120.0), 1, 40) / matrix.M11;
        if (scale == 1) return;
        var at = _image.TranslatePoint(default, this); // the transform works in the image's own space
        var pointer = e.GetPosition(this) - (at - new Point(matrix.OffsetX, matrix.OffsetY));
        matrix.ScaleAt(scale, scale, pointer.X, pointer.Y);
        _transform.Matrix = matrix.M11 <= 1.001 ? Matrix.Identity : matrix;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        e.Handled = true;
        if (e.ClickCount == 2) _transform.Matrix = Matrix.Identity;
        else if (CaptureMouse()) _last = e.GetPosition(this);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_last is not { } last) return;
        var now = e.GetPosition(this);
        var matrix = _transform.Matrix;
        matrix.Translate(now.X - last.X, now.Y - last.Y);
        _transform.Matrix = matrix;
        _last = now;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _last = null;
    }
}
