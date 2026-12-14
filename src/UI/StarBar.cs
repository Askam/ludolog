using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;

namespace Ludolog.UI;

/// <summary>Cinq étoiles cliquables. Recliquer sur la note actuelle l'efface. Clavier : flèches gauche/droite.</summary>
public sealed class StarBar : FrameworkElement
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(int), typeof(StarBar),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.AffectsRender,
            (d, e) => AutomationProperties.SetName(d, (int)e.NewValue == 0 ? "Pas encore de note" : $"Note : {e.NewValue} sur 5")));
    public static readonly DependencyProperty StarSizeProperty = DependencyProperty.Register(nameof(StarSize), typeof(double), typeof(StarBar),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ReadOnlyProperty = DependencyProperty.Register(nameof(ReadOnly), typeof(bool), typeof(StarBar),
        new PropertyMetadata(false, (d, e) => { var s = (StarBar)d; s.Focusable = !(bool)e.NewValue; s.Cursor = (bool)e.NewValue ? null : Cursors.Hand; }));

    public int Value { get => (int)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double StarSize { get => (double)GetValue(StarSizeProperty); set => SetValue(StarSizeProperty, value); }
    public bool ReadOnly { get => (bool)GetValue(ReadOnlyProperty); set => SetValue(ReadOnlyProperty, value); }

    /// <summary>Déclenché seulement quand l'utilisateur change la note (null : note effacée).</summary>
    public event Action<StarBar, int?>? Rated;

    static readonly Brush Gold = Frozen(0xF2, 0xB8, 0x4B), Empty = Frozen(0x3D, 0x41, 0x50);
    static readonly Geometry Shape = MakeStar();
    int _hover;

    public StarBar() { Focusable = true; Cursor = Cursors.Hand; }

    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    static Geometry MakeStar()
    {
        var g = new StreamGeometry();
        using (var c = g.Open())
            for (int i = 0; i < 10; i++)
            {
                double a = -Math.PI / 2 + i * Math.PI / 5, r = i % 2 == 0 ? 0.5 : 0.225;
                var p = new Point(0.5 + r * Math.Cos(a), 0.53 + r * Math.Sin(a));
                if (i == 0) c.BeginFigure(p, true, true); else c.LineTo(p, false, false);
            }
        g.Freeze();
        return g;
    }

    double Step => StarSize * 1.15;
    protected override Size MeasureOverride(Size _) => new(Step * 5, StarSize);

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        int lit = _hover > 0 ? _hover : Value;
        for (int i = 0; i < 5; i++)
        {
            dc.PushTransform(new MatrixTransform(StarSize, 0, 0, StarSize, i * Step, 0));
            dc.DrawGeometry(i < lit ? Gold : Empty, null, Shape);
            dc.Pop();
        }
        if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(Gold, 1), new Rect(-2, -2, RenderSize.Width + 4, RenderSize.Height + 4));
    }

    int At(MouseEventArgs e) => Math.Clamp((int)(e.GetPosition(this).X / Step) + 1, 1, 5);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (ReadOnly || At(e) == _hover) return;
        _hover = At(e);
        InvalidateVisual();
    }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = 0; InvalidateVisual(); }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (ReadOnly) return;
        e.Handled = true;
        Set(At(e) == Value ? 0 : At(e));
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        int delta = e.Key switch { Key.Right => 1, Key.Left => -1, _ => 0 };
        if (ReadOnly || delta == 0) return;
        e.Handled = true;
        Set(Math.Clamp(Value + delta, 0, 5));
    }
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    void Set(int v)
    {
        if (v == Value) return;
        SetCurrentValue(ValueProperty, v);
        Rated?.Invoke(this, v == 0 ? null : v);
    }
}
