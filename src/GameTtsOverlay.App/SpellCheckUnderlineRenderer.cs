using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using GameTtsOverlay.Infrastructure.SpellCheck;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace GameTtsOverlay.App;

/// <summary>
/// Renders red wavy squiggly underlines beneath misspelled RU/EN words on a Canvas overlaid on a TextBox.
/// Strictly highlight-only: never modifies TextBox.Text or interferes with keyboard input.
/// </summary>
public sealed class SpellCheckUnderlineRenderer
{
    private static readonly Brush SquiggleBrush = CreateFrozenBrush();

    private readonly TextBox _textBox;
    private readonly Canvas _canvas;
    private readonly BilingualSpellCheckService _spellChecker;
    private bool _renderPending;

    public SpellCheckUnderlineRenderer(
        TextBox textBox,
        Canvas canvas,
        BilingualSpellCheckService spellChecker)
    {
        _textBox = textBox;
        _canvas = canvas;
        _spellChecker = spellChecker;

        _textBox.TextChanged += (_, _) => ScheduleRender();
        _textBox.SizeChanged += (_, _) => ScheduleRender();
        _textBox.Loaded += (_, _) => ScheduleRender();
        _textBox.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => ScheduleRender()));
    }

    public void Refresh() => ScheduleRender();

    private void ScheduleRender()
    {
        if (_renderPending) return;
        _renderPending = true;
        _textBox.Dispatcher.BeginInvoke(DispatcherPriority.Render, RenderNow);
    }

    private void RenderNow()
    {
        _renderPending = false;
        _canvas.Children.Clear();

        if (!_textBox.IsVisible || string.IsNullOrWhiteSpace(_textBox.Text))
        {
            return;
        }

        var text = _textBox.Text;
        var spans = _spellChecker.FindMisspelledSpans(text);
        if (spans.Count == 0)
        {
            return;
        }

        var canvasWidth = _canvas.ActualWidth;
        if (canvasWidth <= 2)
        {
            canvasWidth = _textBox.ActualWidth;
        }

        foreach (var span in spans)
        {
            if (span.Start < 0 || span.Start + span.Length > text.Length || span.Length <= 0)
            {
                continue;
            }

            Rect startRect;
            Rect endRect;
            try
            {
                startRect = _textBox.GetRectFromCharacterIndex(span.Start, trailingEdge: false);
                endRect = _textBox.GetRectFromCharacterIndex(span.Start + span.Length - 1, trailingEdge: true);
            }
            catch
            {
                continue;
            }

            if (startRect.IsEmpty || endRect.IsEmpty)
            {
                continue;
            }

            var pStart = _textBox.TranslatePoint(new Point(startRect.Left, startRect.Bottom), _canvas);
            var pEnd = _textBox.TranslatePoint(new Point(endRect.Right, endRect.Bottom), _canvas);

            var x1 = Math.Max(0, pStart.X);
            var x2 = Math.Min(canvasWidth, pEnd.X);
            if (x2 - x1 < 2.0)
            {
                continue;
            }

            var y = Math.Round(Math.Max(pStart.Y, pEnd.Y)) - 1.0;
            var path = BuildWavyPath(x1, x2, y);
            _canvas.Children.Add(path);
        }
    }

    private static System.Windows.Shapes.Path BuildWavyPath(double xStart, double xEnd, double baselineY)
    {
        const double step = 2.5;
        const double amplitude = 1.35;

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(xStart, baselineY), isFilled: false, isClosed: false);

            var x = xStart;
            var up = false;
            while (x < xEnd)
            {
                x = Math.Min(xEnd, x + step);
                var y = baselineY + (up ? -amplitude : amplitude);
                ctx.LineTo(new Point(x, y), isStroked: true, isSmoothJoin: false);
                up = !up;
            }
        }
        geo.Freeze();

        return new System.Windows.Shapes.Path
        {
            Data = geo,
            Stroke = SquiggleBrush,
            StrokeThickness = 1.35,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
    }

    private static Brush CreateFrozenBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(255, 68, 68));
        brush.Freeze();
        return brush;
    }
}
